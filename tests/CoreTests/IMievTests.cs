using System.Collections.Concurrent;
using System.Text;
using MiiBmsReader.Core;

/// <summary>Tests für den i-MiEV / C-Zero / iOn (passives Mithören). Aufruf aus Program.cs.</summary>
static class IMievTests
{
    public static async Task RunAsync(Action<string, bool, string> check)
    {
        void Check(string name, bool ok, string detail = "") => check(name, ok, detail);
        static bool Near(double? a, double b, double eps = 1e-6) => a is double x && Math.Abs(x - b) < eps;

        // ---- Zeilen und Formeln
        Check("i-MiEV: Zeile ohne Leerzeichen", IMievDecoder.TryParseMonitorLine("3730000781E0CE40000", out var id, out var d)
              && id == 0x373 && d.Length == 8);
        Check("i-MiEV: Zeile mit Leerzeichen", IMievDecoder.TryParseMonitorLine("6E1 01 41 42 43 01 7C 01 7D", out id, out d)
              && id == 0x6E1 && d[0] == 1);
        Check("i-MiEV: BUFFER FULL ist keine Botschaft", !IMievDecoder.TryParseMonitorLine("BUFFER FULL", out _, out _));
        Check("i-MiEV: Zellformel 380 → 4,000 V", Near(IMievDecoder.CellVoltage(0x01, 0x7C), 4.0));
        Check("i-MiEV: Temperatur 64 → 14 °C", Near(IMievDecoder.Temp(64), 14.0));
        Check("i-MiEV: Entladen positiv", Near(IMievDecoder.PackCurrent(0x78, 0x30), 20.0)); // 30768 = 32768 − 2000
        Check("i-MiEV: Spannung", Near(IMievDecoder.PackVoltage(0x0C, 0xE4), 330.0));
        Check("i-MiEV: SoC 170 → 80 %", Near(IMievDecoder.Soc(170), 80.0));
        Check("i-MiEV: SoC ≤ 10 ungültig", IMievDecoder.Soc(10) is null);

        // ---- Modul-Layout
        Check("i-MiEV: 88 Zellen in 12 Modulen", IMievCan.CellsPerModule.Sum() == 88 && IMievCan.CellsPerModule.Length == 12);
        Check("i-MiEV: 66 Fühler", IMievCan.TempsPerModule.Sum() == 66);
        Check("i-MiEV: Zelle 44 ist Modul 7", IMievCan.ModuleOfCell(44) == 6 && IMievCan.FirstCellOfModule(6) == 44);
        Check("i-MiEV: Zelle 43 ist Modul 6", IMievCan.ModuleOfCell(43) == 5);

        // ---- Zuordnung CMU → Zelle/Fühler (wie OVMS)
        var s = new BmsSnapshot();
        s.UseLayout(IMievCan.CellCount, IMievCan.TempSensorCount);
        Check("i-MiEV: Layout 88/66", s.CellVoltages.Length == 88 && s.CellTemps.Length == 66);
        IMievDecoder.Apply(0x6E1, [0x07, 0x00, 70, 71, 0x01, 0x7C, 0x01, 0x7D], s); // Modul 7, pid 0
        Check("i-MiEV: Modul 7 pid 0 → Zelle 45/46", Near(s.CellVoltages[44], 4.0) && Near(s.CellVoltages[45], 4.005),
              $"{s.CellVoltages[44]} {s.CellVoltages[45]}");
        Check("i-MiEV: Modul 7 pid 0 → Fühler 34/35", Near(s.CellTemps[33], 20) && Near(s.CellTemps[34], 21));
        IMievDecoder.Apply(0x6E1, [0x16, 0x00, 70, 71, 0x01, 0x7C, 0x01, 0x7D], s); // Statusbit im oberen Halbbyte → Modul 6
        Check("i-MiEV: oberes Halbbyte ignoriert", Near(s.CellVoltages[40], 4.0));
        Check("i-MiEV: kleines Modul pid 2 verworfen", !IMievDecoder.Apply(0x6E3, [0x06, 60, 60, 60, 0x01, 0x7C, 0x01, 0x7C], s));
        IMievDecoder.Apply(0x6E2, [0x0C, 66, 67, 68, 0x01, 0x7C, 0x01, 0x7C], s); // Modul 12, pid 1: nur 1 Fühler
        Check("i-MiEV: Modul 12 pid 1 → letzter Fühler 66", Near(s.CellTemps[65], 16) && Near(s.CellVoltages[87], 4.0));
        Check("i-MiEV: Rohwert 0 = kein Messwert", !s.CellVoltages[0].HasValue
              && IMievDecoder.Apply(0x6E1, [0x01, 0, 60, 60, 0, 0, 0, 0], s) && !s.CellVoltages[0].HasValue);

        // ---- Ende-zu-Ende: Mithören über StreamTransport mit simuliertem Auto
        var car = new FakeIMievElm();
        await using (var elm = new Elm327Client(new StreamTransport(car.ToHost, car.FromHost)))
        {
            await elm.InitializeAsync();
            IMievReader.PackWindow = TimeSpan.FromMilliseconds(150);
            IMievReader.CmuWindow = TimeSpan.FromMilliseconds(300);
            var snap = new BmsSnapshot();
            var r = await new IMievReader(elm).ReadAsync(snap, cells: true);
            Check("i-MiEV E2E: Strom", Near(snap.PackCurrent, 20.0), snap.PackCurrent?.ToString() ?? "null");
            Check("i-MiEV E2E: Spannung", Near(snap.PackVoltage, 330.0));
            Check("i-MiEV E2E: SoC BMU / Anzeige", Near(snap.SocAbsolute, 80.0) && Near(snap.SocDisplay, 75.0));
            Check("i-MiEV E2E: alle 88 Zellen", r.CellsKnown == 88, r.ToString());
            Check("i-MiEV E2E: alle 66 Fühler", r.TempsKnown == 66, r.ToString());
            Check("i-MiEV E2E: Min/Max abgeleitet", Near(snap.CellVoltageMin, 2.1 + 370 * 0.005) && Near(snap.CellVoltageMax, 2.1 + 379 * 0.005));
            Check("i-MiEV E2E: Filter gesetzt", car.Commands.Contains("ATCF6E0") && car.Commands.Contains("ATCM7F8"));
            Check("i-MiEV E2E: nichts ans Auto gesendet", car.BusRequests == 0);
            Check("i-MiEV E2E: Formatierung zurückgestellt", car.Commands[^1] == "ATCAF1" && car.Commands.Contains("ATCRA"));

            // Adapter läuft über (BUFFER FULL) → kein Hängen, kein wiederholtes ATMA
            car.BufferFull = true;
            int atma = car.Commands.Count(c => c == "ATMA");
            var snap2 = new BmsSnapshot();
            var r2 = await new IMievReader(elm).ReadAsync(snap2, cells: false);
            Check("i-MiEV E2E: BUFFER FULL ausgewertet", r2.PackFrames > 0 && Near(snap2.PackVoltage, 330.0));
            Check("i-MiEV E2E: ATMA nicht wiederholt", car.Commands.Count(c => c == "ATMA") == atma + 1);
            var rv = await elm.SendRawAsync("ATRV");
            Check("i-MiEV E2E: danach normal weiter", rv.Contains("12.6"), rv);

            // Sperre: im i-MiEV-Modus geht keine Anfrage aufs Auto, AT-Befehle und Mithören schon
            Elm327Client.BusRequestsBlocked = true;
            try
            {
                bool threw = false;
                try { await elm.ReadDidAsync(new EcuAddress(0x7E5, 0x7ED), 0x028C); }
                catch (ObdException) { threw = true; }
                Check("i-MiEV Sperre: UDS-Anfrage abgelehnt", threw && car.BusRequests == 0);
                Check("i-MiEV Sperre: AT-Befehl geht", (await elm.SendRawAsync("ATRV")).Contains("12.6"));
                var r4 = await new IMievReader(elm).ReadAsync(new BmsSnapshot(), cells: false);
                Check("i-MiEV Sperre: Mithören geht", r4.PackFrames > 0);
            }
            finally { Elm327Client.BusRequestsBlocked = false; }

            // Ohne Zündung: keine Botschaften
            car.BufferFull = false;
            car.Silent = true;
            var r3 = await new IMievReader(elm).ReadAsync(new BmsSnapshot(), cells: true);
            Check("i-MiEV E2E: stilles Auto → keine Daten", !r3.AnyData);
        }
    }
}

/// <summary>Simuliert einen ELM327 an einem i-MiEV: AT-Befehle, AT MA mit CF/CM-Filter.</summary>
sealed class FakeIMievElm
{
    private readonly BlockingCollection<byte[]> _toHost = new();
    public Stream ToHost { get; }
    public Stream FromHost { get; }
    private readonly StringBuilder _cmd = new();
    private bool _monitoring;
    private int _filter = 0, _mask = 0;
    public List<string> Commands { get; } = [];
    public int BusRequests { get; private set; }
    public bool BufferFull { get; set; }
    public bool Silent { get; set; }

    public FakeIMievElm()
    {
        ToHost = new ReadStream(_toHost);
        FromHost = new WriteStream(OnBytes);
    }

    private void Send(string s) => _toHost.Add(Encoding.ASCII.GetBytes(s));

    private void OnBytes(byte[] data)
    {
        foreach (var b in data)
        {
            if (_monitoring)
            {
                _monitoring = false; // jedes Zeichen beendet AT MA; das Zeichen selbst wird verworfen
                Send("\r>");
                continue;
            }
            if (b == '\r') { Handle(_cmd.ToString().Trim()); _cmd.Clear(); }
            else _cmd.Append((char)b);
        }
    }

    private IEnumerable<string> Frames()
    {
        yield return "373" + "0000" + "7830" + "0CE4" + "0000";       // −20 A (OVMS) = 20 A Entladen, 330 V
        yield return "374" + "AA" + "A0" + "000000000000";             // BMU 80 %, Anzeige 75 %
        yield return "412" + "0000123400000000";                       // fällt durch den Filter
        for (int cmu = 1; cmu <= 12; cmu++)
            for (int pid = 0; pid < 4; pid++)
            {
                if (cmu is 6 or 12 && pid >= 2) continue;
                int v1 = 370 + (cmu * 2 + pid) % 10, v2 = 370 + (cmu * 3 + pid) % 10;
                if (cmu == 1 && pid == 0) { v1 = 370; v2 = 379; }
                yield return $"{0x6E1 + pid:X3}{cmu:X2}{70:X2}{71:X2}{72:X2}{v1:X4}{v2:X4}";
            }
    }

    private void Handle(string c)
    {
        var u = c.Replace(" ", "").ToUpperInvariant();
        if (u.Length == 0) return;
        Commands.Add(u);
        if (u == "ATZ") { Send("\r\rELM327 v1.5\r\r>"); return; }
        if (u == "ATRV") { Send("12.6V\r\r>"); return; }
        if (u.StartsWith("ATCF")) { _filter = Convert.ToInt32(u[4..], 16); Send("OK\r\r>"); return; }
        if (u.StartsWith("ATCM")) { _mask = Convert.ToInt32(u[4..], 16); Send("OK\r\r>"); return; }
        if (u == "ATCRA") { _filter = 0; _mask = 0; Send("OK\r\r>"); return; }
        if (u == "ATMA")
        {
            if (Silent) { _monitoring = true; return; }
            var sb = new StringBuilder();
            foreach (var f in Frames())
                if ((Convert.ToInt32(f[..3], 16) & _mask) == (_filter & _mask)) sb.Append(f).Append('\r');
            if (BufferFull) { Send(sb + "BUFFER FULL\r\r>"); return; }
            _monitoring = true;
            Send(sb.ToString());
            return;
        }
        if (u.StartsWith("AT")) { Send("OK\r\r>"); return; }
        BusRequests++; // alles andere wäre eine Anfrage ans Auto
        Send("NO DATA\r\r>");
    }

    private sealed class ReadStream(BlockingCollection<byte[]> q) : Stream
    {
        private byte[] _cur = [];
        private int _pos;
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_pos >= _cur.Length)
            {
                try { _cur = q.Take(); } catch (InvalidOperationException) { return 0; }
                _pos = 0;
            }
            int n = Math.Min(count, _cur.Length - _pos);
            Array.Copy(_cur, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        protected override void Dispose(bool disposing) { q.CompleteAdding(); base.Dispose(disposing); }
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
        public override void Write(byte[] b, int o, int c) => throw new NotSupportedException();
    }

    private sealed class WriteStream(Action<byte[]> onWrite) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => onWrite(buffer[offset..(offset + count)]);
        public override bool CanRead => false; public override bool CanSeek => false; public override bool CanWrite => true;
        public override long Length => 0; public override long Position { get => 0; set { } }
        public override void Flush() { }
        public override int Read(byte[] b, int o, int c) => throw new NotSupportedException();
        public override long Seek(long o, SeekOrigin s) => 0; public override void SetLength(long v) { }
    }
}

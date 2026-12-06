using System.Globalization;
using static MiiBmsReader.Core.Loc;

namespace MiiBmsReader.Core;

/// <summary>
/// Setzt die Rohausgabe des ELM327 (mit ATH1, also inkl. CAN-ID und PCI-Byte)
/// zu vollständigen ISO-TP-Nutzdaten zusammen.
///
/// Beispiel Einzelframe:   7ED 05 62 02 8C D2 AA AA      → 62 02 8C D2
/// Beispiel Mehrfachframe: 7ED 10 5A 62 74 CB 2E E0 ..   (First Frame, Länge 0x05A)
///                         7ED 21 .. .. .. .. .. .. ..   (Consecutive Frames)
/// </summary>
public static class IsoTpParser
{
    public static List<byte[]> Parse(string raw, int rxId)
    {
        var result = new List<byte[]>();
        string expectedHeader = rxId.ToString("X3");
        List<byte>? buffer = null;
        int expectedLength = 0;

        foreach (var rawLine in raw.Split('\r', '\n'))
        {
            var line = rawLine.Replace(" ", "").Trim().ToUpperInvariant();
            if (line.Length < 5 || !IsHex(line)) continue;      // "SEARCHING...", "OK", leere Zeilen
            if (!line.StartsWith(expectedHeader)) continue;     // Antworten anderer Steuergeräte

            var hex = line[3..];
            if (hex.Length % 2 != 0) continue;
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++)
                bytes[i] = byte.Parse(hex.AsSpan(i * 2, 2), NumberStyles.HexNumber);

            int frameType = bytes[0] >> 4;
            switch (frameType)
            {
                case 0: // Single Frame
                    int len = bytes[0] & 0x0F;
                    if (len > 0 && len <= bytes.Length - 1)
                        result.Add(bytes[1..(1 + len)]);
                    break;

                case 1: // First Frame
                    if (bytes.Length < 2) break;
                    expectedLength = ((bytes[0] & 0x0F) << 8) | bytes[1];
                    buffer = new List<byte>(expectedLength);
                    buffer.AddRange(bytes[2..]);
                    break;

                case 2: // Consecutive Frame
                    if (buffer is null) break;
                    buffer.AddRange(bytes[1..]);
                    break;
            }

            if (buffer is not null && buffer.Count >= expectedLength)
            {
                result.Add(buffer.Take(expectedLength).ToArray());
                buffer = null;
            }
        }

        if (buffer is not null)
            throw new ObdException(Tf("Unvollständige Mehrfach-Antwort ({0}/{1} Bytes).", buffer.Count, expectedLength));

        return result;
    }

    private static bool IsHex(string s)
    {
        foreach (var c in s)
            if (!Uri.IsHexDigit(c)) return false;
        return true;
    }
}

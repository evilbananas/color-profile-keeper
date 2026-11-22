using System.Text;
using Microsoft.Win32;

namespace ColorProfileKeeper;

/// <summary>Identity read from a monitor's EDID: what the monitor itself reports, independent of port or display number.</summary>
internal sealed record EdidIdentity(string Manufacturer, ushort ProductCode, string? Serial, string? Name)
{
    /// <summary>e.g. "AUS-27AB-S8LMAS016136". Without a usable serial it is only "AUS-27AB", which is not unique.</summary>
    public string Key => Serial is null ? $"{Manufacturer}-{ProductCode:X4}" : $"{Manufacturer}-{ProductCode:X4}-{Serial}";
    public bool HasSerial => Serial is not null;
}

internal static class Edid
{
    /// <summary>
    /// Reads the EDID Windows cached for the monitor behind a DisplayConfig device path.
    /// \\?\DISPLAY#AUS27AB#5&amp;123&amp;0&amp;UID4352#{guid}  →  HKLM\SYSTEM\CurrentControlSet\Enum\DISPLAY\AUS27AB\5&amp;123&amp;0&amp;UID4352\Device Parameters\EDID
    /// </summary>
    public static EdidIdentity? ForDevicePath(string devicePath)
    {
        var parts = devicePath.TrimStart('\\', '?').Split('#');
        if (parts.Length < 3) return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\{parts[0]}\{parts[1]}\{parts[2]}\Device Parameters");
            return key?.GetValue("EDID") is byte[] edid ? Parse(edid) : null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public static EdidIdentity? Parse(byte[] e)
    {
        if (e.Length < 128 || e[0] != 0x00 || e[1] != 0xFF || e[7] != 0x00) return null;

        // Bytes 8-9: three 5-bit letters, big-endian.
        int m = (e[8] << 8) | e[9];
        string mfg = new([(char)('A' - 1 + ((m >> 10) & 0x1F)), (char)('A' - 1 + ((m >> 5) & 0x1F)), (char)('A' - 1 + (m & 0x1F))]);
        ushort product = (ushort)(e[10] | (e[11] << 8));
        uint numericSerial = (uint)(e[12] | (e[13] << 8) | (e[14] << 16) | (e[15] << 24));

        string? serialText = null, name = null;
        for (int off = 54; off <= 108; off += 18)
        {
            if (e[off] != 0 || e[off + 1] != 0) continue; // timing descriptor, not text
            string text = DescriptorText(e, off + 5);
            switch (e[off + 3])
            {
                case 0xFF: serialText = text; break;
                case 0xFC: name = text; break;
            }
        }

        // Prefer the text serial. Many TVs put a placeholder in the numeric one (0, 0x01010101), so ignore those.
        string? serial = !string.IsNullOrWhiteSpace(serialText) ? serialText
            : numericSerial is 0 or 0x01010101 or 0xFFFFFFFF ? null
            : numericSerial.ToString();

        return new EdidIdentity(mfg, product, serial, name);
    }

    private static string DescriptorText(byte[] e, int start)
    {
        var sb = new StringBuilder(13);
        for (int i = start; i < start + 13; i++)
        {
            if (e[i] == 0x0A) break;
            if (e[i] >= 0x20 && e[i] < 0x7F) sb.Append((char)e[i]);
        }
        return sb.ToString().Trim();
    }
}

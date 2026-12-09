namespace MultiKeyDashboard.Modules.Network;

/// <summary>
/// A deliberately small table of common MAC vendor prefixes (IEEE OUIs) for home networks.
/// Unknown prefixes show no vendor; randomised (locally administered) addresses are labelled as such.
/// </summary>
internal static class OuiVendors
{
    private static readonly Dictionary<string, string> Table = Build();

    public static string Lookup(string mac)
    {
        if (string.IsNullOrEmpty(mac) || mac.Length < 8) return "";
        string prefix = mac[..8].ToUpperInvariant().Replace('-', ':');
        if (Table.TryGetValue(prefix, out var vendor)) return vendor;
        // Second hex digit 2, 6, A or E: locally administered (phones and PCs randomise their Wi-Fi MAC).
        if (byte.TryParse(prefix[..2], System.Globalization.NumberStyles.HexNumber, null, out byte first) && (first & 0x02) != 0)
            return "Private address";
        return "";
    }

    private static Dictionary<string, string> Build()
    {
        var table = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string vendor, params string[] prefixes)
        {
            foreach (string p in prefixes) table[p] = vendor;
        }

        Add("Apple", "00:03:93", "00:0A:95", "00:17:F2", "00:1B:63", "00:1E:C2", "00:25:00", "28:CF:E9", "3C:07:54",
            "40:6C:8F", "70:56:81", "7C:D1:C3", "88:66:A5", "A4:5E:60", "AC:BC:32", "D0:23:DB", "F0:18:98", "F4:5C:89");
        Add("Samsung", "00:12:47", "00:15:99", "00:16:32", "5C:0A:5B", "8C:77:12", "94:35:0A", "BC:72:B1", "CC:07:AB", "F4:7B:5E");
        Add("Google", "F4:F5:D8", "F4:F5:E8", "3C:5A:B4", "54:60:09", "1C:F2:9A", "00:1A:11", "D8:6C:63");
        Add("Amazon", "44:65:0D", "68:54:FD", "FC:65:DE", "74:C2:46", "84:D6:D0", "0C:47:C9", "F0:27:2D", "40:B4:CD");
        Add("Raspberry Pi", "B8:27:EB", "DC:A6:32", "E4:5F:01", "D8:3A:DD", "28:CD:C1", "2C:CF:67");
        Add("Espressif (IoT)", "24:0A:C4", "30:AE:A4", "84:F3:EB", "A4:CF:12", "24:6F:28", "BC:DD:C2", "CC:50:E3",
            "EC:FA:BC", "3C:71:BF", "8C:AA:B5", "68:C6:3A", "5C:CF:7F", "60:01:94", "18:FE:34");
        Add("TP-Link", "50:C7:BF", "14:CC:20", "98:DA:C4", "C0:4A:00", "EC:08:6B", "F4:F2:6D", "60:E3:27", "A0:F3:C1", "30:B5:C2", "54:A7:03");
        Add("Netgear", "00:14:6C", "00:1B:2F", "00:1E:2A", "00:22:3F", "00:24:B2", "20:4E:7F", "28:C6:8E", "A0:21:B7", "C0:3F:0E", "9C:3D:CF");
        Add("ASUS", "00:1A:92", "00:1D:60", "00:22:15", "04:D4:C4", "08:60:6E", "10:BF:48", "14:DA:E9", "2C:56:DC", "30:5A:3A",
            "50:46:5D", "AC:22:0B", "BC:EE:7B", "F8:32:E4", "04:92:26");
        Add("Ubiquiti", "00:15:6D", "00:27:22", "04:18:D6", "24:A4:3C", "44:D9:E7", "68:72:51", "78:8A:20", "80:2A:A8",
            "B4:FB:E4", "DC:9F:DB", "F0:9F:C2", "FC:EC:DA", "74:83:C2", "E0:63:DA");
        Add("MikroTik", "00:0C:42", "4C:5E:0C", "64:D1:54", "6C:3B:6B", "D4:CA:6D", "E4:8D:8C", "48:8F:5A", "B8:69:F4", "CC:2D:E0", "18:FD:74", "2C:C8:1B", "DC:2C:6E");
        Add("AVM (FRITZ!Box)", "00:04:0E", "24:65:11", "3C:A6:2F", "C8:0E:14", "7C:FF:4D", "38:10:D5", "E0:28:6D", "44:4E:6D");
        Add("Intel", "00:02:B3", "00:1B:21", "00:1E:67", "3C:A9:F4", "68:05:CA", "A0:36:9F", "B4:96:91", "F8:16:54");
        Add("Realtek", "00:E0:4C");
        Add("Microsoft", "00:15:5D", "00:50:F2", "28:18:78", "7C:1E:52", "98:5F:D3");
        Add("VMware", "00:0C:29", "00:50:56", "00:05:69");
        Add("VirtualBox", "08:00:27");
        Add("Dell", "00:14:22", "00:1E:4F", "18:03:73", "18:66:DA", "34:17:EB", "54:BF:64", "B8:CA:3A", "F8:BC:12", "D4:BE:D9", "90:B1:1C", "14:FE:B5", "B0:83:FE");
        Add("HP", "00:1E:0B", "3C:D9:2B", "9C:8E:99", "A0:D3:C1", "B4:B5:2F", "70:5A:0F", "EC:B1:D7");
        Add("Sonos", "00:0E:58", "5C:AA:FD", "78:28:CA", "94:9F:3E", "B8:E9:37", "48:A6:B8", "34:7E:5C", "54:2A:1B");
        Add("Nintendo", "00:09:BF", "00:17:AB", "00:19:1D", "00:1F:32", "00:22:4C", "00:24:1E", "34:AF:2C", "40:F4:07",
            "58:BD:A3", "7C:BB:8A", "98:B6:E9", "9C:E6:35", "A4:C0:E1", "E0:E7:51", "D8:6B:F7");
        Add("Sony", "00:04:1F", "00:13:15", "00:15:C1", "00:19:C5", "00:1D:0D", "00:24:8D", "28:0D:FC", "70:9E:29", "F8:46:1C", "BC:60:A7");
        Add("Xiaomi", "28:6C:07", "34:CE:00", "64:09:80", "78:11:DC", "7C:49:EB", "F8:A4:5F", "50:EC:50", "64:90:C1");
        Add("Huawei", "00:E0:FC", "00:18:82", "00:25:9E", "20:F3:A3", "48:46:FB", "80:B6:86", "70:72:3C", "AC:E2:15", "E8:CD:2D");
        Add("Philips Hue", "00:17:88", "EC:B5:FA");
        Add("Roku", "B0:A7:37", "DC:3A:5E", "CC:6D:A0", "AC:3A:7A", "B8:3E:59", "D8:31:34", "08:05:81");
        Add("Synology", "00:11:32", "90:09:D0");
        Add("NVIDIA", "00:04:4B", "48:B0:2D");
        Add("Brother", "00:80:77", "00:1B:A9", "30:05:5C");
        Add("Canon", "00:00:85", "00:1E:8F", "18:0C:AC");
        Add("Epson", "00:26:AB", "64:EB:8C", "44:D2:44", "AC:18:26");
        Add("Hikvision", "44:19:B6", "4C:BD:8F", "C0:56:E3", "BC:AD:28", "28:57:BE");
        Add("Cisco", "00:00:0C", "00:1B:54", "00:1E:13", "00:23:04");
        Add("Wyze", "2C:AA:8E", "7C:78:B2", "D0:3F:27");
        return table;
    }
}

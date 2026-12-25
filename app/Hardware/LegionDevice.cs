using System.Management;

namespace LegionHelper.Hardware;

public enum LegionDeviceKind { Unknown, GoS, Go2 }

/// <summary>
/// Which Legion handheld we are running on. The Go S (83L3/8ARP1, 1A86:E310/E311) and the
/// Legion Go 2 (83N0/8ASP2, 17EF:61EB..61EE) share the WMI Gaming Zone interface but have
/// completely different controller HID protocols, so every hardware reader must pick its
/// parameters from here.
/// </summary>
public static class LegionDevice
{
    public const ushort GoSVid = 0x1A86;
    public static readonly ushort[] GoSPids = [0xE310, 0xE311];

    public const ushort Go2Vid = 0x17EF;
    // 61EB XInput receiver, 61EC/61ED/61EE appear when halves detach, dock or switch to DInput.
    // 6182..6185 are the original Legion Go tablet PIDs (same 0x05 command protocol).
    public static readonly ushort[] Go2Pids = [0x61EB, 0x61EC, 0x61ED, 0x61EE, 0x6182, 0x6183, 0x6184, 0x6185];

    public const ushort VendorUsagePage = 0xFFA0;
    public const ushort VendorUsage = 0x0001;
    public const ushort LampArrayUsagePage = 0x59;
    public const ushort LampArrayUsage = 0x01;

    public static LegionDeviceKind Kind { get; } = Detect();
    public static bool IsGo2 => Kind == LegionDeviceKind.Go2;
    public static bool IsGoS => Kind == LegionDeviceKind.GoS;
    public static string Name => Kind switch
    {
        LegionDeviceKind.Go2 => "Legion Go 2",
        LegionDeviceKind.GoS => "Legion Go S",
        _ => "Legion Go",
    };

    public static ushort Vid => IsGo2 ? Go2Vid : GoSVid;
    public static ushort[] Pids => IsGo2 ? Go2Pids : GoSPids;

    /// <summary>Vendor command output report length (report id included).</summary>
    public static int CommandReportLength => IsGo2 ? 64 : 65;
    public static byte CommandReportId => IsGo2 ? (byte)0x05 : (byte)0x00;
    public static byte InputReportId => IsGo2 ? (byte)0x04 : (byte)0x00;

    /// <summary>State/stream report length (Go 2: the same 64-byte mi_02 stream; Go S: 33-byte mi_06 stream).</summary>
    public static int StateReportLength => IsGo2 ? 64 : 33;

    /// <summary>Number of LampArray lamps (Go 2 reports 18 in feature report 1; Go S has 6).</summary>
    public static int LampCount { get; } = DetectLampCount();

    static LegionDeviceKind Detect()
    {
        // Prefer the SMBIOS model/version; fall back to hid enumeration if WMI is unavailable.
        try
        {
            using var s = new ManagementObjectSearcher(@"root\CIMV2", "SELECT Version, Name, Vendor FROM Win32_ComputerSystemProduct");
            foreach (ManagementObject mo in s.Get())
            {
                string text = $"{mo["Vendor"]} {mo["Version"]} {mo["Name"]}".ToUpperInvariant();
                if (text.Contains("83N0") || text.Contains("8ASP2") || text.Contains("8AHP2") || text.Contains("LEGION GO 2")) return LegionDeviceKind.Go2;
                if (text.Contains("83L3") || text.Contains("8ARP1") || text.Contains("LEGION GO S")) return LegionDeviceKind.GoS;
            }
        }
        catch { }

        try
        {
            foreach (var d in HidEnum.Devices())
            {
                if (d.Is(Go2Vid, Go2Pids)) return LegionDeviceKind.Go2;
                if (d.Is(GoSVid, GoSPids)) return LegionDeviceKind.GoS;
            }
        }
        catch { }
        return LegionDeviceKind.Unknown;
    }

    static int DetectLampCount()
    {
        if (!IsGo2) return 6;
        try
        {
            foreach (var d in HidEnum.Devices().Where(d => d.Is(Go2Vid, Go2Pids) && d.UsagePage == LampArrayUsagePage))
            {
                // Feature report 1 = LampArrayAttributesReport; bytes 1-2 = LampCount (LE).
                var r = HidEnum.GetFeatureReport(d.Path, 1, Math.Max(d.FeatureReportLength, 51));
                if (r is { Length: >= 3 } && r[0] == 1)
                {
                    int count = r[1] | (r[2] << 8);
                    if (count is > 0 and <= 64) return count;
                }
            }
        }
        catch { }
        return 18; // measured on 83N0/8ASP2: 18 lamps (9 per stick ring)
    }

    /// <summary>First matching vendor command interface path, or null.</summary>
    public static string? FindVendorPath()
    {
        foreach (var d in HidEnum.Devices().Where(d => d.Is(Vid, Pids)))
        {
            if (d.UsagePage == VendorUsagePage && d.Usage == VendorUsage) return d.Path;
            // hid.dll fails to parse caps on some Go 2 composite interfaces; the mi_02
            // path with a 64-byte output report is the vendor command/state interface.
            if (IsGo2 && d.Path.Contains("&mi_02", StringComparison.OrdinalIgnoreCase)) return d.Path;
        }
        return null;
    }
}

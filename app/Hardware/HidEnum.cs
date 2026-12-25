using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LegionHelper.Hardware;

/// <summary>
/// A HID device interface discovered through SetupDi, with its HID attributes and caps.
/// Shared by the vendor-command, state-stream and LampArray readers so every one of them
/// opens exactly the interface it means to (important on the Go 2, which exposes several
/// interfaces with the same VID/PID: mi_01 keyboard/mouse/touchpad, mi_02 vendor 0xFFA0,
/// mi_03 LampArray 0x59, mi_00 XInput).
/// </summary>
public sealed record HidDeviceInfo(
    string Path, ushort Vid, ushort Pid, ushort UsagePage, ushort Usage,
    int InputReportLength, int OutputReportLength, int FeatureReportLength)
{
    public bool Is(ushort vid, params ushort[] pids) => Vid == vid && (pids.Length == 0 || Array.IndexOf(pids, Pid) >= 0);
    public override string ToString() => $"VID_{Vid:X4}&PID_{Pid:X4} page=0x{UsagePage:X4} usage=0x{Usage:X4} in={InputReportLength} out={OutputReportLength} feat={FeatureReportLength}";
}

public static class HidEnum
{
    // Caps layout of HIDP_CAPS: ushort Usage, UsagePage, InputReportByteLength,
    // OutputReportByteLength, FeatureReportByteLength, 17 reserved ushorts; HidP_GetCaps
    // writes 64 ushorts in practice, so keep a generously sized buffer.
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll")] static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attr a);
    [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
    [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, ushort[] caps);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern IntPtr SetupDiGetClassDevsW(ref Guid g, IntPtr e, IntPtr w, int f);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref IfData data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr s, ref IfData d, IntPtr detail, int size, out int req, IntPtr di);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern SafeFileHandle CreateFileW(string n, uint a, uint s, IntPtr sa, uint c, uint f, IntPtr t);

    [StructLayout(LayoutKind.Sequential)] struct Attr { public int Size; public ushort Vid, Pid, Ver; }
    [StructLayout(LayoutKind.Sequential)] struct IfData { public int cbSize; public Guid g; public int flags; public IntPtr res; }

    /// <summary>Enumerates present HID interfaces. Caps may be all-zero when hid.dll refuses to parse a
    /// composite interface (a known Go 2 quirk); callers can still use the VID/PID and report lengths
    /// they know from the report descriptor.</summary>
    public static List<HidDeviceInfo> Devices()
    {
        var list = new List<HidDeviceInfo>();
        HidD_GetHidGuid(out var g);
        IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12 /*DIGCF_PRESENT|DEVICEINTERFACE*/);
        if (set == IntPtr.Zero || set == new IntPtr(-1)) { Log.Write($"HidEnum: SetupDiGetClassDevsW failed (err {Marshal.GetLastWin32Error()})"); return list; }
        try
        {
            for (int i = 0; ; i++)
            {
                var d = new IfData { cbSize = Marshal.SizeOf<IfData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) break;
                // First call only asks for the required buffer size and always returns FALSE
                // (ERROR_INSUFFICIENT_BUFFER); the return value must be ignored.
                SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(buf, 8); // cbSize for the 64-bit detail struct
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, req, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(buf + 4)!;
                    using var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h.IsInvalid) continue;
                    var a = new Attr { Size = Marshal.SizeOf<Attr>() };
                    if (!HidD_GetAttributes(h, ref a)) continue;
                    ushort page = 0, usage = 0;
                    int inLen = 0, outLen = 0, featLen = 0;
                    if (HidD_GetPreparsedData(h, out var pp))
                    {
                        var caps = new ushort[64];
                        if (HidP_GetCaps(pp, caps) == 0x00110000 /*HIDP_STATUS_SUCCESS*/)
                        {
                            usage = caps[0]; page = caps[1];
                            inLen = caps[2]; outLen = caps[3]; featLen = caps[4];
                        }
                        HidD_FreePreparsedData(pp);
                    }
                    list.Add(new HidDeviceInfo(path, a.Vid, a.Pid, page, usage, inLen, outLen, featLen));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return list;
    }

    public static byte[]? GetFeatureReport(string path, byte reportId, int length)
    {
        using var h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buf = new byte[length];
        buf[0] = reportId;
        if (!HidD_GetFeature(h, buf, length)) return null;
        return buf;
    }

    [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] buf, int len);
}

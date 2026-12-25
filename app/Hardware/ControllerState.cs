using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LegionHelper.Hardware;

/// <summary>
/// Reads the controller's vendor state stream to see buttons that never reach Windows as input.
///
///  * Legion Go S (1A86:E310/E311): mi_06, page 0xFFA0, 33-byte input reports, ~100 Hz;
///    Legion L = byte 1 bit 0, Legion R = byte 1 bit 1.
///  * Legion Go 2 (17EF:61EB..61EE, 83N0/8ASP2): mi_02, page 0xFFA0, 64-byte input
///    reports with id 0x04. Header 04 00 A1 = attached/initialized, 04 3C 74 = detached.
///    Legion L = 0x80 and Legion R = 0x40 in the button byte (16 for A1, 18 for 74).
///    Button byte + 2 carries the back paddles (Y1 0x80, Y2 0x40, Y3 0x20,
///    M1 0x10, M2 0x08, M3 0x04); the front buttons Desktop/Page are at byte 19 (A1)
///    or buttonBase+3 (74) with 0x40 / 0x20.
///
/// On the Go 2 the same handle is used to write Legion Space's coexistence registers and
/// the 3 s keep-alive, so the stream, XInput and Legion Space all stay active together.
/// Read-only with respect to input; completely safe for games and other apps.
/// </summary>
public sealed class ControllerState : IDisposable
{
    public enum LegionButton { L, R }

    /// <summary>Raised on a background thread when a Legion button is pressed (rising edge).</summary>
    public event Action<LegionButton>? Pressed;

    /// <summary>Raw paddle/aux bits from the last Go 2 report (Y1 0x80, Y2 0x40, ...).</summary>
    public volatile byte PaddleBits;

    /// <summary>Raw front-button bits from the last Go 2 report (Desktop 0x40, Page 0x20).</summary>
    public volatile byte FrontBits;

    /// <summary>True while a valid Go 2 / Go S state report is arriving.</summary>
    public volatile bool Connected;

    readonly bool _go2 = LegionDevice.IsGo2;
    volatile bool _run = true;
    FileStream? _stream;

    public ControllerState()
    {
        new Thread(Loop) { IsBackground = true, Name = "ControllerState" }.Start();
    }

    void Loop()
    {
        byte prevLegion = 0;
        while (_run)
        {
            try
            {
                var path = _go2 ? LegionDevice.FindVendorPath() : Native.Find(0x1A86, 0xFFA0, 33);
                if (path is null) { Connected = false; Thread.Sleep(2000); continue; }
                var h = HidEnum.CreateFileW(path, 0xC0000000 /*GENERIC_READ|WRITE*/, 3, IntPtr.Zero, 3, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero);
                if (h.IsInvalid) { Connected = false; Thread.Sleep(2000); continue; }
                using var fs = _stream = new FileStream(h, FileAccess.ReadWrite, LegionDevice.StateReportLength, true);
                if (_go2) Go2Vendor.SendCoexistence(fs);
                long nextKeepAlive = Environment.TickCount64 + 3000;
                var buf = new byte[LegionDevice.StateReportLength];
                while (_run)
                {
                    int n = fs.Read(buf, 0, buf.Length);
                    if (n < 2) continue;
                    if (_go2 && Environment.TickCount64 >= nextKeepAlive)
                    {
                        Go2Vendor.KeepAlive(fs);
                        nextKeepAlive = Environment.TickCount64 + 3000;
                    }
                    if (_go2)
                    {
                        if (n < 20 || buf[0] != 0x04) continue;
                        bool initialized = buf[1] == 0x00 && buf[2] == 0xA1;
                        bool detached = buf[1] == 0x3C && buf[2] == 0x74;
                        if (!initialized && !detached) continue;   // b0:01 status or other response
                        Connected = true;
                        int btnBase = initialized ? 16 : 18;
                        byte legion = buf[btnBase];
                        PaddleBits = btnBase + 2 < n ? buf[btnBase + 2] : (byte)0;
                        FrontBits = buf[initialized ? 19 : btnBase + 3];
                        byte down = (byte)(legion & ~prevLegion);
                        prevLegion = legion;
                        if ((down & 0x80) != 0) Pressed?.Invoke(LegionButton.L);
                        if ((down & 0x40) != 0) Pressed?.Invoke(LegionButton.R);
                    }
                    else
                    {
                        Connected = true;
                        byte now = buf[1], down = (byte)(now & ~prevLegion);
                        prevLegion = now;
                        if ((down & 0x01) != 0) Pressed?.Invoke(LegionButton.L);
                        if ((down & 0x02) != 0) Pressed?.Invoke(LegionButton.R);
                    }
                }
            }
            catch (Exception) when (_run)
            {
                // device re-enumerated (RGB mode switch, sleep, half detach): reopen after a moment
                Connected = false;
                prevLegion = 0;
                Thread.Sleep(1500);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _run = false;
        try { _stream?.Dispose(); } catch { }
    }

    static class Native
    {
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

        /// <summary>HID interface of the vendor with the given usage page and input report length (Go S).</summary>
        public static string? Find(ushort vid, ushort page, int inLen)
        {
            HidD_GetHidGuid(out var g);
            IntPtr set = SetupDiGetClassDevsW(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
            try
            {
                for (int i = 0; ; i++)
                {
                    var d = new IfData { cbSize = Marshal.SizeOf<IfData>() };
                    if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref d)) return null;
                    SetupDiGetDeviceInterfaceDetailW(set, ref d, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, 8);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref d, buf, req, out _, IntPtr.Zero)) continue;
                        string path = Marshal.PtrToStringUni(buf + 4)!;
                        using var h = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                        if (h.IsInvalid) continue;
                        var a = new Attr { Size = Marshal.SizeOf<Attr>() };
                        if (!HidD_GetAttributes(h, ref a) || a.Vid != vid || !HidD_GetPreparsedData(h, out var p)) continue;
                        var caps = new ushort[64]; HidP_GetCaps(p, caps); HidD_FreePreparsedData(p);
                        if (caps[1] == page && caps[2] == inLen) return path;
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
    }
}

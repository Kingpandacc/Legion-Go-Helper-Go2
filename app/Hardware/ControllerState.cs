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
    public enum FrontButton { Desktop, Page }

    /// <summary>Raised on a background thread when a Legion button is pressed (rising edge).</summary>
    public event Action<LegionButton>? Pressed;

    /// <summary>Go 2 front buttons (Desktop 0x40 / Page 0x20 in FrontBits), rising edge, bg thread.</summary>
    public event Action<FrontButton>? FrontPressed;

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

    // Go S mi_06 state interface; the Go 2 reuses the mi_02 vendor interface.
    string? FindStatePath() => _go2
        ? LegionDevice.FindVendorPath()
        : HidEnum.Devices().FirstOrDefault(d =>
            d.Is(LegionDevice.GoSVid, LegionDevice.GoSPids) &&
            d.UsagePage == LegionDevice.VendorUsagePage &&
            d.InputReportLength == LegionDevice.StateReportLength)?.Path;

    void Loop()
    {
        byte prevLegion = 0;
        byte prevFront = 0;
        while (_run)
        {
            try
            {
                var path = FindStatePath();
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
                        byte frontDown = (byte)(FrontBits & ~prevFront);
                        prevFront = FrontBits;
                        if ((frontDown & 0x40) != 0) FrontPressed?.Invoke(FrontButton.Desktop);
                        if ((frontDown & 0x20) != 0) FrontPressed?.Invoke(FrontButton.Page);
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
                prevFront = 0;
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
}

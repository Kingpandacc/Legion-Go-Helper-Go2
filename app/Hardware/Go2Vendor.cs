namespace LegionHelper.Hardware;

/// <summary>
/// Go 2 (17EF:61EB..61EE) vendor commands used to make the controller's HID state stream,
/// XInput gamepad and Legion Space coexist. All commands are 64-byte output reports with
/// report id 0x05; firmware ignores the trailing zeros.
///
/// Legion Space writes these registers when it starts and keeps the stream alive every 5 s.
/// We write the same "XInput ON + vendor stream ON" registers (never the 0x02 vendor-exclusive
/// value) and keep alive every 3 s, so both Legion Space and Legion Helper see the Legion L/R
/// buttons and the back paddles, and the physical gamepad keeps working in games.
/// </summary>
public static class Go2Vendor
{
    public const int ReportLength = 64;
    public const byte ReportId = 0x05;

    public static byte[] Build(params byte[] data)
    {
        var r = new byte[ReportLength];
        r[0] = ReportId;
        for (int i = 0; i < data.Length && i + 1 < ReportLength; i++) r[i + 1] = data[i];
        return r;
    }

    public static bool Write(FileStream stream, params byte[] data)
    {
        try { stream.Write(Build(data), 0, ReportLength); stream.Flush(); return true; }
        catch (Exception ex) { Log.Write("Go2 vendor write failed: " + ex.Message); return false; }
    }

    /// <summary>Init + coexistence registers, once per (re)connect.</summary>
    public static void SendCoexistence(FileStream stream)
    {
        Write(stream, 0x00, 0x01, 0x04);                         // init / keep-alive
        Thread.Sleep(40);
        Write(stream, 0x00, 0x04, 0x11, 0x00, 0x02);           // report format = 04:00:A1 (initialized)
        Thread.Sleep(40);
        // 04/0F = XInput output register: 01 = XInput ON alongside vendor stream (global, L, R).
        Write(stream, 0x00, 0x04, 0x0F, 0x00, 0x01);
        Write(stream, 0x00, 0x04, 0x0F, 0x03, 0x01);
        Write(stream, 0x00, 0x04, 0x0F, 0x04, 0x01);
        Thread.Sleep(40);
        // 04/10 = gyro HID reporting per half; 06/6A = high-quality IMU power + mode.
        Write(stream, 0x00, 0x04, 0x10, 0x03, 0x01);
        Write(stream, 0x00, 0x04, 0x10, 0x04, 0x01);
        Write(stream, 0x06, 0x6A, 0x02, 0x03, 0x01, 0x01);
        Write(stream, 0x06, 0x6A, 0x02, 0x04, 0x01, 0x01);
        Write(stream, 0x06, 0x6A, 0x07, 0x03, 0x02, 0x01);
        Write(stream, 0x06, 0x6A, 0x07, 0x04, 0x02, 0x01);
        Log.Write("Go2: Legion Space coexistence registers written (XInput + vendor stream on)");
    }

    public static void KeepAlive(FileStream stream) => Write(stream, 0x00, 0x01, 0x04);
}

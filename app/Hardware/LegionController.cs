using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LegionHelper.Hardware;

/// <summary>
/// Vendor command interface of the built-in Legion controller.
///
/// Two wire protocols are supported and selected by <see cref="LegionDevice"/>:
///  * Legion Go S (1A86:E310/E311): 65-byte reports, [0x00, cmd, sub, data...],
///    getters use odd command numbers, setters getter+1, replies echo [cmd, sub, status].
///  * Legion Go 2 (17EF:61EB..61EE, 83N0/8ASP2): 64-byte reports on mi_02,
///    output report id 0x05 + command bytes, input report id 0x04 + status/stream bytes.
///    Commands below are the ones Legion Space / Lenovo's firmware actually issue on the Go 2
///    (05 00 B0 01 00 status, 05 06 70 02 ... lighting, 05 00 12 0A ... remap, ...).
///
/// The typed API is deliberately identical on both devices so every UI stays device-agnostic.
/// </summary>
public sealed class LegionController : IDisposable
{
    const int CommandDelayMs = 50;

    readonly FileStream _stream;
    readonly object _lock = new();
    readonly System.Collections.Concurrent.BlockingCollection<byte[]> _inbox = new(64);
    readonly CancellationTokenSource _cts = new();
    readonly int _reportLen;
    readonly bool _go2;
    byte[]? _status;                                  // last 04 00 B0 01 00 status frame (Go 2)
    readonly Dictionary<byte, KeyMapping> _mapCache = new();
    readonly Dictionary<string, object> _valueCache = new();

    LegionController(FileStream s, int reportLen, bool go2)
    {
        _stream = s; _reportLen = reportLen; _go2 = go2;
        new Thread(ReadLoop) { IsBackground = true, Name = "LegionController reader" }.Start();
    }

    void ReadLoop()
    {
        var buf = new byte[_reportLen];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = _stream.ReadAsync(buf, 0, _reportLen, _cts.Token).GetAwaiter().GetResult();
                if (n <= 0) break;
                var r = buf[..n];
                // Keep the last status frame available for getters (Go 2).
                if (_go2 && r.Length >= 5 && r[0] == 0x04 && r[1] == 0x00 && r[2] == 0xB0 && r[3] == 0x01)
                    { lock (_lock) { _status = r; _statusAt = Environment.TickCount64; } }
                _inbox.TryAdd(r); // drops if nobody is consuming
            }
        }
        catch { /* device removed or disposed */ }
    }

    /// <summary>Opens the vendor command interface of the detected device, or returns null.</summary>
    public static LegionController? Open()
    {
        var path = LegionDevice.FindVendorPath();
        if (path is null) return null;
        var h = HidEnum.CreateFileW(path, 0xC0000000 /*GENERIC_READ|WRITE*/, 3, IntPtr.Zero, 3, 0x40000000 /*OVERLAPPED*/, IntPtr.Zero);
        if (h.IsInvalid) return null;
        return new LegionController(new FileStream(h, FileAccess.ReadWrite, LegionDevice.CommandReportLength, true),
            LegionDevice.CommandReportLength, LegionDevice.IsGo2);
    }

    public void Dispose() { _cts.Cancel(); _stream.Dispose(); }

    // ---- Raw transport ------------------------------------------------------------------------

    /// <summary>Sends a command and waits for the reply echoing [cmd, sub]. Go 2 returns the first 04-report payload.</summary>
    public byte[]? Query(byte cmd, byte sub, ReadOnlySpan<byte> data = default, int timeoutMs = 500)
    {
        lock (_lock)
        {
            while (_inbox.TryTake(out _)) { }
            if (_go2)
            {
                var payload = new List<byte> { 0x00, cmd, sub };
                foreach (var b in data) payload.Add(b);
                Go2Write([.. payload]);
                return WaitForReport(timeoutMs, r => r.Length >= 3 && r[0] == 0x04)?[3..];
            }
            Write(cmd, sub, data);
            var deadline = Environment.TickCount64 + timeoutMs;
            while (true)
            {
                int left = (int)(deadline - Environment.TickCount64);
                if (left <= 0 || !_inbox.TryTake(out var r, left)) return null;
                if (r.Length >= 3 && r[1] == cmd && r[2] == sub) return r[3..];
            }
        }
    }

    byte[]? WaitForReport(int timeoutMs, Func<byte[], bool>? match = null)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            int left = (int)(deadline - Environment.TickCount64);
            if (left <= 0 || !_inbox.TryTake(out var r, left)) return null;
            if (match is null || match(r)) return r;
        }
    }

    /// <summary>Raw query for diagnostics: returns every report received within the timeout.</summary>
    public List<byte[]> QueryRaw(ReadOnlySpan<byte> payload, int timeoutMs = 500)
    {
        lock (_lock)
        {
            while (_inbox.TryTake(out _)) { }
            var report = new byte[_reportLen];
            if (_go2)
            {
                report[0] = 0x05;
                payload[..Math.Min(payload.Length, _reportLen - 1)].CopyTo(report.AsSpan(1));
            }
            else payload[..Math.Min(payload.Length, _reportLen - 1)].CopyTo(report.AsSpan(1));
            _stream.Write(report, 0, _reportLen);
            _stream.Flush();
            var list = new List<byte[]>();
            var deadline = Environment.TickCount64 + timeoutMs;
            while (_inbox.TryTake(out var r, (int)Math.Max(0, deadline - Environment.TickCount64))) list.Add(r);
            return list;
        }
    }

    /// <summary>Fire-and-forget write.</summary>
    public void Send(byte cmd, byte sub, ReadOnlySpan<byte> data = default)
    {
        lock (_lock)
        {
            if (_go2)
            {
                var payload = new List<byte> { 0x00, cmd, sub };
                foreach (var b in data) payload.Add(b);
                Go2Write([.. payload]);
            }
            else Write(cmd, sub, data);
        }
    }

    void Write(byte cmd, byte sub, ReadOnlySpan<byte> data)
    {
        var report = new byte[_reportLen];
        report[1] = cmd;
        report[2] = sub;
        data[..Math.Min(data.Length, _reportLen - 3)].CopyTo(report.AsSpan(3));
        _stream.Write(report, 0, _reportLen);
        _stream.Flush();
    }

    /// <summary>Writes a Go 2 "05"-prefixed 64-byte command. data starts AFTER the report id.</summary>
    bool Go2Write(params byte[] data)
    {
        var report = new byte[64];
        report[0] = 0x05;
        for (int i = 0; i < data.Length && i + 1 < 64; i++) report[i + 1] = data[i];
        try
        {
            _stream.Write(report, 0, 64);
            _stream.Flush();
            return true;
        }
        catch (Exception ex) { Log.Write("Go2 HID write failed: " + ex.Message); return false; }
    }

    /// <summary>Sends a Go 2 command to both halves where needed, with the firmware's 50 ms spacing.</summary>
    bool Go2Command(params byte[] data)
    {
        lock (_lock)
        {
            bool ok = Go2Write(data);
            Thread.Sleep(CommandDelayMs);
            return ok;
        }
    }

    // ---- Typed API ---------------------------------------------------------------------------

    public static class Feature
    {
        public const byte GamepadMode = 0x01, AutoSleep = 0x04, ImuBypass = 0x05, RgbEnable = 0x06,
                          ImuEnable = 0x07, TouchpadEnable = 0x08, PollRate = 0x10;
    }

    /// <summary>Set commands reply [cmd, sub, status]; status 0 = OK (Go S).</summary>
    bool Set(byte cmd, byte sub, ReadOnlySpan<byte> data) => Query(cmd, sub, data) is { Length: > 0 } r && r[0] == 0;
    byte? Get1(byte cmd, byte sub) => Query(cmd, sub) is { Length: > 0 } r ? r[0] : null;

    public byte? GetFeature(byte f)
    {
        if (!_go2) return Get1(0x03, f);
        RefreshStatus();
        var s = _status;
        return f switch
        {
            Feature.RgbEnable => s is { Length: > 6 } ? (byte)(s[6] == 0x01 ? 1 : 0) : Cached<byte?>("rgb", 1),
            // b0:01 [18] is 1 = touchpad on, 2 = off (not a 0/1 flag).
            Feature.TouchpadEnable => s is { Length: > 18 } ? (byte)(s[18] == 0x01 ? 1 : 0) : Cached<byte?>("touchpad", 1),
            Feature.ImuEnable => Cached<byte?>("imu", 1),
            Feature.PollRate => Cached<byte?>("poll", 0),
            Feature.GamepadMode => Cached<byte?>("gamepad", 1),
            Feature.AutoSleep => Cached<byte?>("sleep", 15),
            Feature.ImuBypass => Cached<byte?>("imubypass", 1),
            _ => null,
        };
    }

    public bool SetFeature(byte f, byte value)
    {
        if (!_go2) return Set(0x04, f, [value]);
        Cache(f.ToString(), value);
        bool ok = f switch
        {
            Feature.RgbEnable => Go2Command(0x06, 0x70, 0x02, 0x03, value, 0x01) && Go2Command(0x06, 0x70, 0x02, 0x04, value, 0x01),
            Feature.TouchpadEnable => Go2Command(0x06, 0x6B, 0x02, 0x04, value, 0x01),
            Feature.ImuEnable => Go2Command(0x06, 0x6A, 0x02, 0x03, value, 0x01) && Go2Command(0x06, 0x6A, 0x02, 0x04, value, 0x01),
            Feature.GamepadMode => Go2Command(0x00, 0x04, 0x0E, 0x03, (byte)(value == 0 ? 1 : 2)),
            Feature.AutoSleep => Go2Command(0x00, 0x04, 0x09, 0x03, value) && Go2Command(0x00, 0x04, 0x09, 0x04, value),
            // Polling rate and IMU bypass have no Go 2 firmware command in the Legion Space protocol.
            Feature.PollRate or Feature.ImuBypass => false,
            _ => false,
        };
        if (!ok) Log.Write($"Go2 SetFeature 0x{f:X2} unsupported or failed");
        return ok;
    }

    /// <summary>Rumble strength: 0 off, 1 weak, 2 medium, 3 strong.</summary>
    public byte? GetVibration()
    {
        if (!_go2) return Get1(0x07, 0x01);
        RefreshStatus();
        // b0:01 [15] is 2=Weak, 3=Medium, 4=Strong; the setter takes 0=Off..3=Strong.
        return _status is { Length: > 15 } s ? (byte)Math.Clamp(s[15] - 1, 0, 3) : Cached<byte?>("vibration", 2);
    }

    public bool SetVibration(byte level)
    {
        if (!_go2) return Set(0x08, 0x01, [level]);
        level = Math.Min(level, (byte)3);   // Go 2 VibrationLevel: 0=Off, 1=Weak, 2=Medium, 3=Strong
        Cache("vibration", level);
        // Per-half intensity plus the touchpad-haptics level (Go 2 encodes 1=off..4=high).
        return Go2Command(0x06, 0x67, 0x02, 0x03, level, 0x01)
            && Go2Command(0x06, 0x67, 0x02, 0x04, level, 0x01)
            && Go2Command(0x00, 0x06, 0x06, 0x00, (byte)Math.Clamp(level + 1, 1, 4));
    }

    // RGB (joystick rings). Profile n = 1..3 on Go S; Go 2 uses the same 3 slots per half.
    public enum RgbEffect : byte { Solid = 0, Breathe = 1, Chroma = 2, Rainbow = 3 }
    public record RgbProfile(RgbEffect Effect, Color Color, byte Brightness, byte Speed);

    public RgbProfile? GetRgbProfile(int n)
    {
        if (!_go2)
        {
            var r = Query(0x0F, (byte)(0x02 + n));
            return r is { Length: >= 6 } ? new RgbProfile((RgbEffect)r[0], Color.FromArgb(r[1], r[2], r[3]), r[4], r[5]) : null;
        }
        RefreshStatus();
        var s = _status;
        if (s is not { Length: > 13 }) return Cached<RgbProfile?>("rgbprofile", null);
        byte rawMode = s[12], rawSpeed = s[13];
        // b0:01 [12] = 0 Solid, 1 Pulse/Breathe, 2 Dynamic/Chroma, 3 Spiral/Rainbow
        // (the setter takes enum + 1); 0xFF means lighting disabled.
        var effect = (RgbEffect)Math.Clamp(rawMode == 0xFF ? 0 : rawMode, 0, 3);
        return new RgbProfile(effect, Color.FromArgb(s[8], s[9], s[10]), s[11], (byte)(100 - rawSpeed));
    }

    public bool SetRgbProfile(int n, RgbProfile p)
    {
        if (!_go2)
            return Set(0x10, (byte)(0x02 + n), [(byte)p.Effect, p.Color.R, p.Color.G, p.Color.B, Math.Min(p.Brightness, (byte)100), Math.Min(p.Speed, (byte)100)]);
        Cache("rgbprofile", p);
        // 05 0C 72 01 [ctrl] [mode] R G B [brightness 0-100] [100-speed] [profile] 01
        byte mode = (byte)((int)p.Effect + 1);
        byte brightness = Math.Min(p.Brightness, (byte)100);
        byte speed = (byte)(100 - Math.Min(p.Speed, (byte)100));
        bool ok = Go2Command(0x0C, 0x72, 0x01, 0x03, mode, p.Color.R, p.Color.G, p.Color.B, brightness, speed, (byte)n, 0x01);
        ok &= Go2Command(0x0C, 0x72, 0x01, 0x04, mode, p.Color.R, p.Color.G, p.Color.B, brightness, speed, (byte)n, 0x01);
        return ok;
    }

    public byte? GetActiveRgbProfile()
    {
        if (!_go2) return Get1(0x0F, 0x02);
        return Cached<byte?>("activeprofile", 1);
    }

    public bool SelectRgbProfile(int n)
    {
        if (!_go2) return Set(0x10, 0x02, [(byte)n]);
        Cache("activeprofile", (byte)n);
        return Go2Command(0x06, 0x73, 0x02, 0x03, (byte)n, 0x01) && Go2Command(0x06, 0x73, 0x02, 0x04, (byte)n, 0x01);
    }

    /// <summary>0 = dynamic (host/LampArray), 1 = custom (firmware effects).</summary>
    public byte? GetRgbMode() => _go2 ? Cached<byte?>("rgbmode", 1) : Get1(0x0F, 0x01);

    public bool SetRgbMode(byte mode)
    {
        if (!_go2) return Set(0x10, 0x01, [mode]);
        Cache("rgbmode", mode);
        // Dynamic on the Go 2 means "host drives the LampArray; leave the firmware effect off".
        // The LampArray itself is switched through LampArray.SetAutonomous(false) in Lighting.
        return Go2Command(0x06, 0x70, 0x02, 0x03, 0x01, 0x01) && Go2Command(0x06, 0x70, 0x02, 0x04, 0x01, 0x01);
    }

    /// <summary>Switch to custom lighting and activate profile n.</summary>
    public bool UseRgbProfile(int n) => SetRgbMode(1) & SelectRgbProfile(n);

    // ---- Gyro ---------------------------------------------------------------------------------
    // The firmware gyro mapping is not used; Legion Helper implements gyro-mouse in software
    // (GyroMouse.cs). On the Go 2 we explicitly keep the firmware target off.
    public byte? GetGyroMode() => _go2 ? Cached<byte?>("gyromode", 0) : Get1(0x0D, 0x01);

    public bool SetGyroMode(byte mode)
    {
        if (!_go2) return Set(0x0E, 0x01, [mode]);
        Cache("gyromode", mode);
        return Go2Command(0x00, 0x0E, 0x02, 0x04, 0x00); // target: none (software gyro)
    }

    // ---- Button remapping -------------------------------------------------------------------
    // Go S: entry (7 bytes) [button, 0x80|type, code1..code5], write 12 04 <entry>, commit 12 05.
    // Go 2: 05 00 12 0A [ctrl] 01 11 01 [button] [type] [mappings...] (single command, no commit).
    public enum MapType : byte { Keyboard = 0, Combo = 1, Gamepad = 2, Mouse = 3, Media = 4, System = 0xFF }
    public record KeyMapping(byte Button, MapType Type, byte[] Codes);

    public KeyMapping? GetKeyMap(byte button)
    {
        if (!_go2)
        {
            var r = Query(0x11, 0x04, [button]);
            if (r is not { Length: >= 7 } || r[0] != button) return null;
            var t = (r[1] & 0x80) == 0 ? MapType.System : (MapType)(r[1] & 0x07);
            return new KeyMapping(button, t, r[2..7].TakeWhile(b => b != 0).ToArray());
        }
        // The Go 2 firmware has no getter for a single remap entry; keep the last written
        // value so the UI reflects reality without issuing a bogus read.
        lock (_lock) return _mapCache.TryGetValue(button, out var m) ? m : DefaultMapping(button);
    }

    public bool SetKeyMap(KeyMapping m)
    {
        if (!_go2)
        {
            var entry = new byte[7];
            entry[0] = m.Button;
            entry[1] = m.Type == MapType.System ? (byte)0 : (byte)(0x80 | (byte)m.Type);
            for (int i = 0; i < Math.Min(5, m.Codes.Length); i++) entry[2 + i] = m.Codes[i];
            return Set(0x12, 0x04, entry) && Set(0x12, 0x05, []);
        }
        if (m.Type == MapType.Media) { Log.Write("Go2: media-key remaps are not supported by the firmware"); return false; }
        byte ctrl = Go2ControllerFor(m.Button);
        var cmd = new List<byte> { 0x00, 0x12, 0x0A, ctrl, 0x01, 0x11, 0x01, m.Button };
        if (m.Type == MapType.System)
        {
            // Restore the default (gamepad self-map / Legion system button).
            cmd.Add(0x01);
        }
        else
        {
            byte type = m.Type switch
            {
                MapType.Gamepad => 0x01,
                MapType.Keyboard or MapType.Combo => 0x02,
                MapType.Mouse => 0x03,
                _ => 0x01,
            };
            cmd.Add(type);
            foreach (var c in m.Codes.Take(5)) cmd.Add(c);
        }
        bool ok = Go2Command([.. cmd]);
        if (ok) lock (_lock) _mapCache[m.Button] = m;
        return ok;
    }

    static byte Go2ControllerFor(byte button) => button switch
    {
        0x1C or 0x1D => 0x03,                         // Y1, Y2 on the left half
        0x1E or 0x20 or 0x21 or 0x22 => 0x04,        // Y3, M1, M2, M3 on the right half
        0x03 or 0x0D or 0x0E or 0x0F or 0x10 or 0x16 or 0x17 or 0x23 or 0x25 or 0x26 => 0x03,
        _ => 0x04,
    };

    /// <summary>Factory mapping: Legion L/R and the Go 2 front buttons (Desktop/Page) are system
    /// buttons handled by the firmware / Legion Space; everything else maps to itself.</summary>
    public static KeyMapping DefaultMapping(byte button) =>
        button is 0x01 or 0x02 or 0x25 or 0x26 ? new(button, MapType.System, []) : new(button, MapType.Gamepad, [button]);

    // Deadzones, side 1 = left, 2 = right. Stick: [inner, outer] %. Trigger: [deadzone, max] %.
    public (byte inner, byte outer)? GetStickDeadzone(byte side)
    {
        if (!_go2) return Query(0x0B, side) is { Length: >= 2 } r ? (r[0], r[1]) : null;
        return Cached<(byte, byte)?>("stick" + side, (5, 100));
    }

    public bool SetStickDeadzone(byte side, byte inner, byte outer)
    {
        if (!_go2) return Set(0x0C, side, [inner, outer]);
        Cache("stick" + side, (inner, outer));
        // 05 06 3F 06 [ctrl] [0-50] 01
        return Go2Command(0x06, 0x3F, 0x06, side == 1 ? (byte)0x03 : (byte)0x04, Math.Min(inner, (byte)50), 0x01);
    }

    public (byte dead, byte max)? GetTriggerDeadzone(byte side)
    {
        if (!_go2) return Query(0x09, side) is { Length: >= 2 } r ? (r[0], r[1]) : null;
        return Cached<(byte, byte)?>("trig" + side, (5, 95));
    }

    public bool SetTriggerDeadzone(byte side, byte dead, byte max)
    {
        if (!_go2) return Set(0x0A, side, [dead, max]);
        Cache("trig" + side, (dead, max));
        // 05 00 0A 02 [ctrl] [start%] [end%]
        return Go2Command(0x00, 0x0A, 0x02, side == 1 ? (byte)0x03 : (byte)0x04, dead, max);
    }

    // ---- Go 2 status --------------------------------------------------------------------------

    long _statusAt;

    /// <summary>Requests 04 00 B0 01 00 (device status); returns the newest status frame.
    /// The stream also carries status frames on its own (and Legion Space requests them), so a
    /// fresh cached frame is reused instead of issuing a command for every getter.</summary>
    public byte[]? RefreshStatus()
    {
        if (!_go2) return null;
        lock (_lock)
        {
            if (_status is not null && Environment.TickCount64 - _statusAt < 750) return _status;
            long started = Environment.TickCount64;
            while (_inbox.TryTake(out _)) { }
            Go2Write(0x00, 0xB0, 0x01, 0x00);
            // Drain the 125 Hz state frames for up to 1.2 s; the reader caches any b0:01 frame
            // it sees, so getters work even if the reply lands on the other HID handle.
            long deadline = started + 1200;
            while (Environment.TickCount64 < deadline)
            {
                if (_inbox.TryTake(out var r, 50) && r.Length >= 5 && r[0] == 0x04 && r[1] == 0x00 && r[2] == 0xB0)
                { _status = r; _statusAt = Environment.TickCount64; break; }
                if (_status is not null && _statusAt >= started) break;
            }
            return _status;
        }
    }

    void Cache(string key, object value) { lock (_lock) _valueCache["feature." + key] = value; }
    T Cached<T>(string key, T fallback) => _valueCache.TryGetValue("feature." + key, out var v) && v is T t ? t : fallback;
}

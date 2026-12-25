using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LegionHelper.Hardware;

/// <summary>
/// Per-LED control through the controller's HID LampArray (usage page 0x59):
///  * Legion Go S: mi_04, 6 lamps (one lamp drives one LED on each stick ring).
///  * Legion Go 2: mi_03, 18 lamps (reported by feature report 1), 51-byte feature reports,
///    report 5 = LampRangeUpdate (LampIdStart/LampIdEnd + one RGB set), report 6 =
///    LampArrayControl (AutonomousMode).
/// The official HID usage values (0x55 LampUpdateComplete, 0x61/0x62 LampIdStart/End,
/// 0x51/0x52/0x53/0x54 colour/intensity, 0x71 AutonomousMode) are set with HidP_SetUsageValue,
/// so the report ids and bit offsets come from the report descriptor instead of being guessed.
/// </summary>
public sealed class LampArray : IDisposable
{
    public static int Count => LegionDevice.LampCount;
    const ushort PAGE = LegionDevice.LampArrayUsagePage;
    const int FEATURE = 2, HIDP_OK = 0x00110000;

    readonly SafeFileHandle _h;
    readonly IntPtr _pp;
    readonly int _len;
    readonly byte _ridRange, _ridControl;

    LampArray(SafeFileHandle h, IntPtr pp, int len, byte range, byte control)
    { _h = h; _pp = pp; _len = len; _ridRange = range; _ridControl = control; }

    /// <summary>Opens the LampArray interface, or null if the controller isn't in per-LED mode.</summary>
    public static LampArray? Open()
    {
        foreach (var d in HidEnum.Devices().Where(d =>
                     d.Is(LegionDevice.Vid, LegionDevice.Pids) &&
                     d.UsagePage == PAGE && d.Usage == LegionDevice.LampArrayUsage))
        {
            var h = HidEnum.CreateFileW(d.Path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (h.IsInvalid) continue;
            if (!Native.HidD_GetPreparsedData(h, out var pp)) { h.Dispose(); continue; }
            var caps = new ushort[64]; Native.HidP_GetCaps(pp, caps);
            byte range = Native.ReportIdFor(pp, caps, 0x61), control = Native.ReportIdFor(pp, caps, 0x71);
            if (range == 0xFF || control == 0xFF) { h.Dispose(); Native.HidD_FreePreparsedData(pp); continue; }
            return new LampArray(h, pp, Math.Max((int)caps[4], 51), range, control);
        }
        return null;
    }

    /// <summary>false = the app drives the lamps; true = the device's own (default) behaviour.</summary>
    public bool SetAutonomous(bool on)
    {
        var r = new byte[_len];
        Native.HidP_InitializeReportForID(FEATURE, _ridControl, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x71, on ? 1u : 0u, _pp, r, _len);
        return Native.HidD_SetFeature(_h, r, _len);
    }

    bool Range(int start, int end, Color c, bool complete)
    {
        var r = new byte[_len];
        Native.HidP_InitializeReportForID(FEATURE, _ridRange, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x55, complete ? 1u : 0u, _pp, r, _len); // LampUpdateComplete
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x61, (uint)start, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x62, (uint)end, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x51, c.R, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x52, c.G, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x53, c.B, _pp, r, _len);
        Native.HidP_SetUsageValue(FEATURE, PAGE, 0, 0x54, 255, _pp, r, _len);
        return Native.HidD_SetFeature(_h, r, _len);
    }

    /// <summary>Sets all lamps. Consecutive lamps of the same colour are merged into one range
    /// update (LampRangeUpdate covers a whole range with a single RGB set), which keeps the
    /// 18-lamp Go 2 down to a handful of feature reports per frame.</summary>
    public bool Set(ReadOnlySpan<Color> lamps)
    {
        int n = Math.Min(Count, lamps.Length);
        if (n <= 0) return false;
        bool ok = true;
        int i = 0;
        while (i < n)
        {
            int j = i;
            while (j + 1 < n && lamps[j + 1].ToArgb() == lamps[i].ToArgb()) j++;
            bool complete = j == n - 1;
            ok &= Range(i, j, lamps[i], complete);
            i = j + 1;
        }
        return ok;
    }

    public void Dispose()
    {
        Native.HidD_FreePreparsedData(_pp);
        _h.Dispose();
    }

    static class Native
    {
        [DllImport("hid.dll")] public static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] public static extern bool HidD_GetAttributes(SafeFileHandle h, ref Attr a);
        [DllImport("hid.dll")] public static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] public static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] public static extern bool HidD_SetFeature(SafeFileHandle h, byte[] buf, int len);
        [DllImport("hid.dll")] public static extern int HidP_GetCaps(IntPtr p, ushort[] caps);
        [DllImport("hid.dll")] public static extern int HidP_GetValueCaps(int type, byte[] caps, ref ushort len, IntPtr p);
        [DllImport("hid.dll")] public static extern int HidP_SetUsageValue(int type, ushort page, ushort link, ushort usage, uint v, IntPtr p, byte[] r, int len);
        [DllImport("hid.dll")] public static extern int HidP_InitializeReportForID(int type, byte id, IntPtr p, byte[] r, int len);
        [StructLayout(LayoutKind.Sequential)] public struct Attr { public int Size; public ushort Vid, Pid, Ver; }

        /// <summary>Feature report id that carries a usage (HIDP_VALUE_CAPS: ReportID @2, IsRange @12, Usage/UsageMin @56).</summary>
        public static byte ReportIdFor(IntPtr pp, ushort[] caps, ushort usage)
        {
            ushort n = caps[30];
            var buf = new byte[72 * Math.Max(1, (int)n)];
            HidP_GetValueCaps(FEATURE, buf, ref n, pp);
            for (int i = 0; i < n; i++)
            {
                int o = i * 72;
                ushort u = BitConverter.ToUInt16(buf, o + 56), uMax = BitConverter.ToUInt16(buf, o + 58);
                if (BitConverter.ToUInt16(buf, o) == PAGE && (u == usage || (buf[o + 12] != 0 && usage >= u && usage <= uMax)))
                    return buf[o + 2];
            }
            return 0xFF;
        }
    }
}

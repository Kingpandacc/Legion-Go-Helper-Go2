using LegionHelper.Hardware;

namespace LegionHelper;

/// <summary>
/// Diagnostic mode (-probe / -probe-write): verifies every hardware call on the current
/// device without changing the UI. Results go to %AppData%\LegionHelper\log.txt.
/// -probe       read-only checks (WMI, status, stream, getters)
/// -probe-write additionally re-applies the *current* values (idempotent writes) and
///              briefly exercises the HID LampArray so a failing command is visible.
/// </summary>
public static class Probe
{
    public static void Run(bool write)
    {
        void Say(string s) { Console.WriteLine(s); Log.Write("PROBE: " + s); }

        Say("=== Legion Helper hardware probe ===");
        Say($"Elevated: {Program.IsElevated} (hardware writes need an elevated process; run -probe-write from an admin terminal or via the LegionHelper task)");
        Say($"Device: {LegionDevice.Name} (kind={LegionDevice.Kind}, VID=0x{LegionDevice.Vid:X4}, PIDs={string.Join(",", LegionDevice.Pids.Select(p => $"0x{p:X4}"))})");
        Say($"Command report: id=0x{LegionDevice.CommandReportId:X2} len={LegionDevice.CommandReportLength}; state len={LegionDevice.StateReportLength}; lamps={LegionDevice.LampCount}");

        var all = HidEnum.Devices();
        Say($"HID interfaces enumerated: {all.Count}");
        foreach (var d in all.Where(d => d.Is(LegionDevice.Vid, LegionDevice.Pids)))
            Say("HID: " + d + " :: " + d.Path);

        // ---- WMI Gaming Zone ----
        Say($"WMI available: {LenovoWmi.IsAvailable()}");
        try { Say("Mode: " + LenovoWmi.GetMode()); } catch (Exception ex) { Say("Mode ERROR: " + ex.Message); }
        foreach (var (name, id) in new (string, uint)[]
        {
            ("CustomSPL", LenovoWmi.CustomSPL), ("CustomSPPT", LenovoWmi.CustomSPPT), ("CustomFPPT", LenovoWmi.CustomFPPT),
            ("ChargeLimit", LenovoWmi.ChargeLimit), ("FullSpeedFan", LenovoWmi.FullSpeedFan), ("FanRpm", LenovoWmi.FanRpm),
            ("CpuTemp", LenovoWmi.CpuTemp), ("CpuVrTemp", LenovoWmi.CpuVrTemp),
        })
        {
            try { Say($"Feature {name} 0x{id:X8} = {LenovoWmi.TryGetFeature(id)?.ToString() ?? "null"}"); }
            catch (Exception ex) { Say($"Feature {name} ERROR: {ex.Message}"); }
        }
        try
        {
            var r = LenovoWmi.ReadRanges();
            Say($"Capability ranges: {r.Count} entries; SPL={Show(r, LenovoWmi.CustomSPL)} SPPT={Show(r, LenovoWmi.CustomSPPT)} FPPT={Show(r, LenovoWmi.CustomFPPT)}");
            var (fan, temp) = LenovoWmi.GetFanTable();
            Say($"Fan table: [{string.Join(",", fan)}] @ [{string.Join(",", temp)}] C");
        }
        catch (Exception ex) { Say("Fan table ERROR: " + ex.Message); }

        // ---- Controller status / getters ----
        try
        {
            using var pad = LegionController.Open();
            Say("Vendor command interface: " + (pad is null ? "NOT FOUND" : "open"));
            if (pad is not null)
            {
                Say("Status frame: " + Hex(pad.RefreshStatus()));
                foreach (var (name, f) in new (string, byte)[]
                {
                    ("RgbEnable", LegionController.Feature.RgbEnable), ("TouchpadEnable", LegionController.Feature.TouchpadEnable),
                    ("ImuEnable", LegionController.Feature.ImuEnable), ("PollRate", LegionController.Feature.PollRate),
                    ("GamepadMode", LegionController.Feature.GamepadMode), ("AutoSleep", LegionController.Feature.AutoSleep),
                })
                {
                    try { Say($"GetFeature({name}) = {pad.GetFeature(f)?.ToString() ?? "null"}"); }
                    catch (Exception ex) { Say($"GetFeature({name}) ERROR: {ex.Message}"); }
                }
                try { Say("Vibration = " + (pad.GetVibration()?.ToString() ?? "null")); } catch (Exception ex) { Say("Vibration ERROR: " + ex.Message); }
                try { Say("RgbProfile(1) = " + (pad.GetRgbProfile(1)?.ToString() ?? "null")); } catch (Exception ex) { Say("RgbProfile ERROR: " + ex.Message); }
                try { Say("ActiveRgbProfile = " + (pad.GetActiveRgbProfile()?.ToString() ?? "null")); } catch (Exception ex) { Say("ActiveRgbProfile ERROR: " + ex.Message); }
                try { Say("KeyMap(Y1) = " + (pad.GetKeyMap(PaddleChords.PaddleY1)?.ToString() ?? "null")); } catch (Exception ex) { Say("KeyMap ERROR: " + ex.Message); }
                try { Say("StickDeadzone(L) = " + (pad.GetStickDeadzone(1)?.ToString() ?? "null")); } catch (Exception ex) { Say("StickDeadzone ERROR: " + ex.Message); }
                try { Say("TriggerDeadzone(R) = " + (pad.GetTriggerDeadzone(2)?.ToString() ?? "null")); } catch (Exception ex) { Say("TriggerDeadzone ERROR: " + ex.Message); }

                if (write)
                {
                    byte? rgb = pad.GetFeature(LegionController.Feature.RgbEnable);
                    if (rgb is not null) Say("SetFeature(RgbEnable, same) = " + pad.SetFeature(LegionController.Feature.RgbEnable, rgb.Value));
                    byte? vib = pad.GetVibration();
                    if (vib is not null) Say("SetVibration(same) = " + pad.SetVibration(vib.Value));
                    var m = pad.GetKeyMap(PaddleChords.PaddleY1);
                    if (m is not null) Say("SetKeyMap(Y1, same) = " + pad.SetKeyMap(m));
                    Say("SelectRgbProfile(1) = " + pad.SelectRgbProfile(1));
                }
            }
        }
        catch (Exception ex) { Say("Controller probe ERROR: " + ex); }

        // ---- State stream (Legion L/R + paddles + coexistence) ----
        try
        {
            using var state = new ControllerState();
            Thread.Sleep(2500);
            Say($"State stream: connected={state.Connected}, paddles=0x{state.PaddleBits:X2}, front=0x{state.FrontBits:X2}");
        }
        catch (Exception ex) { Say("State probe ERROR: " + ex); }

        // ---- LampArray ----
        try
        {
            using var lamps = LampArray.Open();
            Say("LampArray: " + (lamps is null ? "NOT FOUND" : $"open, count={LampArray.Count}"));
            if (lamps is not null && write)
            {
                var colors = new Color[LampArray.Count];
                for (int i = 0; i < colors.Length; i++) colors[i] = Color.FromArgb(0, 0, 80);
                Say("SetAutonomous(false) = " + lamps.SetAutonomous(false));
                Say("Set(colors) = " + lamps.Set(colors));
                Thread.Sleep(400);
                Say("SetAutonomous(true) = " + lamps.SetAutonomous(true));
            }
        }
        catch (Exception ex) { Say("LampArray probe ERROR: " + ex); }

        Say("=== probe complete ===");
    }

    static string Show(Dictionary<uint, FeatureRange> r, uint id) => r.TryGetValue(id, out var v) ? $"{v.Min}-{v.Max} (def {v.Default})" : "n/a";
    static string Hex(byte[]? b) => b is null ? "null" : string.Join(" ", b.Take(Math.Min(b.Length, 32)).Select(x => x.ToString("X2")));
}

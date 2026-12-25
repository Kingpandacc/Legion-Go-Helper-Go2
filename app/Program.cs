using System.Diagnostics;
using System.Security.Principal;
using LegionHelper.Hardware;

namespace LegionHelper;

static class Program
{
    const string MutexName = @"Global\LegionHelper.SingleInstance";
    const string ShowEventName = @"Global\LegionHelper.Show";

    internal static bool IsElevated =>
        new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    [STAThread]
    static void Main(string[] args)
    {
        // Diagnostic mode runs independently of the single-instance guard so it can be
        // used while the tray app is running.
        if (args.Contains("-probe") || args.Contains("-probe-write"))
        {
            try { Probe.Run(args.Contains("-probe-write")); }
            catch (Exception ex) { Log.Write("Probe failed: " + ex); Console.WriteLine(ex); }
            return;
        }

        // Silent elevation relay: this build starts asInvoker so double-clicking never prompts.
        // The Lenovo WMI hardware calls need an elevated process, so a non-elevated launch
        // hands over to the elevated tray instance (started silently via its HighestAvailable
        // logon task) and asks it to show its window. Only when that task does not exist yet
        // (first run before "Run on startup" was ever ticked) do we fall back to a classic
        // UAC relaunch — once, after which the user can tick Run on startup and never see it again.
        if (!IsElevated)
        {
            if (TryRelayToElevatedInstance(args)) return;
            Log.Write("Relay unavailable (no logon task?) - falling back to UAC relaunch");
            try
            {
                string argLine = string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
                Process.Start(new ProcessStartInfo(Environment.ProcessPath!, argLine) { Verb = "runas", UseShellExecute = true });
            }
            catch { /* user declined the prompt */ }
            return;
        }

        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // A background (-tray) launch while already running must stay hidden: autostart
            // can legitimately fire twice (logon task + Startup folder entry), and popping
            // the window up at every logon would be a bug, not a feature.
            if (args.Contains("-tray")) { Log.Write("Second -tray launch ignored (already running hidden)"); return; }
            // Ask the running instance to show itself.
            if (!TrySignalShow()) Log.Write("Second launch: running instance's Show event not found");
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Fatal: " + e.ExceptionObject);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (!LenovoWmi.IsAvailable())
        {
            MessageBox.Show("Lenovo Gaming Zone WMI interface not found.\nThis tool only supports Lenovo Legion handhelds and must run as administrator.",
                "Legion Helper", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var mc = new ModeControl();
        try { mc.Init(); }
        catch (Exception ex) { Log.Write("Init failed: " + ex); }

        var form = new MainForm(mc);
        _ = form.Handle; // create handle so events can marshal to the UI thread

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var showThread = new Thread(() => { while (showEvent.WaitOne()) form.BeginInvoke(form.ShowNearTray); }) { IsBackground = true };
        showThread.Start();

        mc.RefreshMode();
        if (mc.Cfg.MouseMode != "off") Task.Run(() => MouseModes.Apply(mc.Cfg));
        Lighting.Init(mc);
        if (mc.Cfg.RgbEffect is not null || mc.Cfg.RgbChargingDisplay) Task.Run(Lighting.Apply);
        if (args.Contains("-fans")) form.OpenFans();
        else if (args.Contains("-controller")) { form.ShowNearTray(); form.OpenControllerWindow(); }
        else if (args.Contains("-rgb")) { form.ShowNearTray(); form.OpenRgbWindow(); }
        else if (!args.Contains("-tray")) form.ShowNearTray();

        Application.Run();
    }

    static bool TrySignalShow()
    {
        try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); return true; }
        catch { return false; }
    }

    // Cross-integrity signaling: the elevated instance owns the named Show event with a
    // descriptor a medium-integrity caller cannot open (verified on device), so relayed
    // launches drop a request file the elevated instance polls for instead.
    static bool TryRequestShowViaFile()
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LegionHelper");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "show.request"), DateTime.Now.ToString("o"));
            return true;
        }
        catch { return false; }
    }

    static bool RequestShowWithRetry(int timeoutMs)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (TryRequestShowViaFile()) return true;
            Thread.Sleep(150);
        }
        return false;
    }

    static bool InstanceRunning()
    {
        try { using var m = Mutex.OpenExisting(MutexName); return true; }
        catch { return false; }
    }

    /// <summary>
    /// Hands a non-elevated launch over to the elevated instance: signals it if running,
    /// otherwise starts it silently via the "LegionHelper" logon task and then signals it.
    /// Returns true when the handover succeeded (caller should simply exit).
    /// </summary>
    static bool TryRelayToElevatedInstance(string[] args)
    {
        bool wantShow = !args.Contains("-tray");
        try
        {
            if (InstanceRunning())
            {
                bool shown = !wantShow || TrySignalShow() || RequestShowWithRetry(2000);
                Log.Write($"Relay: existing elevated instance signalled (show={shown})");
                return true;
            }

            var psi = new ProcessStartInfo("schtasks.exe", "/run /tn \"LegionHelper\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
            if (p?.ExitCode != 0) { Log.Write($"Relay: schtasks /run failed (exit {p?.ExitCode})"); return false; }

            long deadline = Environment.TickCount64 + 5000;
            while (Environment.TickCount64 < deadline)
            {
                if (InstanceRunning())
                {
                    bool shown = !wantShow || TrySignalShow() || RequestShowWithRetry(3000);
                    Log.Write($"Relay: elevated instance started via task (show={shown})");
                    return true;
                }
                Thread.Sleep(150);
            }
            Log.Write("Relay: task ran but no elevated instance appeared");
            return false;
        }
        catch (Exception ex)
        {
            Log.Write($"Relay failed: {ex.Message}");
            return false;
        }
    }
}

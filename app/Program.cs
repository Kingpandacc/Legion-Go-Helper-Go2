using LegionHelper.Hardware;

namespace LegionHelper;

static class Program
{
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

        using var mutex = new Mutex(true, @"Global\LegionHelper.SingleInstance", out bool first);
        if (!first)
        {
            // A background (-tray) launch while already running must stay hidden: autostart
            // can legitimately fire twice (logon task + Startup folder entry), and popping
            // the window up at every logon would be a bug, not a feature.
            if (args.Contains("-tray")) { Log.Write("Second -tray launch ignored (already running hidden)"); return; }
            // Ask the running instance to show itself.
            using var ev = EventWaitHandle.OpenExisting(@"Global\LegionHelper.Show");
            ev.Set();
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

        using var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Global\LegionHelper.Show");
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
}

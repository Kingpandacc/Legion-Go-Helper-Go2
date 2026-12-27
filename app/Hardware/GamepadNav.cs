using System.Runtime.InteropServices;
using System.Text;

namespace LegionHelper.Hardware;

/// <summary>What the controller asked the UI to do (produced on the poll thread, handled on the UI thread).</summary>
public enum NavIntent { Up, Down, Left, Right, Activate, Back, CycleNext, CyclePrev, ShowMain, HideAll, ToggleApp }

/// <summary>Synthetic keyboard input for gamepad navigation (same-process windows, so plain SendInput is faithful).</summary>
public static class NavKeys
{
    [StructLayout(LayoutKind.Sequential)]
    struct KeybdInput { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public UIntPtr dwExtraInfo; }
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public KeybdInput ki;
    }
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, Input[] inputs, int size);

    const uint KEYDOWN = 0x0000, KEYUP = 0x0002;
    public const ushort VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_ESCAPE = 0x1B, VK_SPACE = 0x20,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_MENU = 0x12;

    static Input Key(ushort vk, bool up) => new() { type = 1, ki = new KeybdInput { wVk = vk, dwFlags = up ? KEYUP : KEYDOWN } };

    static void Send(Input[] inputs, uint expected, string what)
    {
        uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != expected)
            Log.Write($"NAV SendInput({what}) sent={sent}/{expected} err={Marshal.GetLastWin32Error()}");
    }

    /// <summary>Sends a key press (down+up) to the foreground window.</summary>
    public static void Press(ushort vk) => Send([Key(vk, false), Key(vk, true)], 2, $"key 0x{vk:X2}");

    /// <summary>Tab (next focus) or Shift+Tab (previous focus).</summary>
    public static void Tab(bool previous)
    {
        if (previous) Send([Key(VK_SHIFT, false), Key(VK_TAB, false), Key(VK_TAB, true), Key(VK_SHIFT, true)], 4, "shift+tab");
        else Press(VK_TAB);
    }

    /// <summary>Alt+Down — opens a focused combo box dropdown.</summary>
    public static void AltDown() => Send([Key(VK_MENU, false), Key(VK_DOWN, false), Key(VK_DOWN, true), Key(VK_MENU, true)], 4, "alt+down");
}

/// <summary>
/// Controller navigation for the app's own windows: D-Pad / left stick moves focus,
/// A activates, B goes back (closes the dropdown, else hides the window to the tray),
/// LB/RB (or X/Y) cycles windows, Start shows the main window, View hides everything.
///
/// Runs on its own poll thread and only emits intents while one of this process's
/// windows is in the foreground; the UI thread (MainForm) turns intents into focus
/// moves / key presses so it can see the actually-focused control. Disabled while a
/// mouse-emulation mode is active (the sticks belong to the mouse then) and while a
/// back paddle is held (that press belongs to a paddle chord).
/// </summary>
public sealed class GamepadNav : IDisposable
{
    const ushort DPAD_UP = 0x0001, DPAD_DOWN = 0x0002, DPAD_LEFT = 0x0004, DPAD_RIGHT = 0x0008,
        START = 0x0010, BACK = 0x0020, LB = 0x0100, RB = 0x0200, GUIDE = 0x0400, BTN_A = 0x1000, BTN_B = 0x2000, BTN_X = 0x4000, BTN_Y = 0x8000;
    const ushort KNOWN_MASK = 0x77FF; // every assigned XInput button bit except the unused 0x0800

    readonly Func<bool> _enabled;
    readonly Func<bool> _paddlesHeld;
    readonly Func<bool> _anyVisible;
    readonly Action<NavIntent> _intent;
    readonly int _pid = System.Diagnostics.Process.GetCurrentProcess().Id;
    volatile bool _run = true;
    Thread? _thread;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder sb, int max);

    /// <summary>"Process(pid) 'title'" of the current foreground window, for gated-press diagnostics.</summary>
    static string FgDescription()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero) return "none";
        GetWindowThreadProcessId(h, out uint pid);
        string name = "?";
        try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch { }
        var sb = new StringBuilder(128);
        GetWindowText(h, sb, 128);
        return $"{name}({pid}) '{sb}'";
    }

    public GamepadNav(Func<bool> enabled, Func<bool> paddlesHeld, Func<bool> anyVisible, Action<NavIntent> intent)
    {
        _enabled = enabled; _paddlesHeld = paddlesHeld; _anyVisible = anyVisible; _intent = intent;
    }

    public void Start()
    {
        if (_thread is not null) return;
        _thread = new Thread(Loop) { IsBackground = true, Name = "GamepadNav", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public void Dispose()
    {
        _run = false;
        try { _thread?.Join(500); } catch { }
        _thread = null;
    }

    bool IsOurWindowForeground()
    {
        var h = GetForegroundWindow();
        // NOTE: GetWindowThreadProcessId RETURNS the creator thread id; the pid comes from the out param.
        return h != IntPtr.Zero && GetWindowThreadProcessId(h, out uint pid) != 0 && pid == (uint)_pid;
    }

    void Loop()
    {
        ushort prevButtons = 0;
        bool pUp = false, pDown = false, pLeft = false, pRight = false;
        long repUp = 0, repDown = 0, repLeft = 0, repRight = 0;
        while (_run)
        {
            bool on = false;
            try { on = _enabled(); } catch { }
            if (!on) { prevButtons = 0; pUp = pDown = pLeft = pRight = false; Thread.Sleep(100); continue; }
            if (!Pad360.TryGet(out var s)) { prevButtons = 0; pUp = pDown = pLeft = pRight = false; Thread.Sleep(50); continue; }

            ushort buttons = s.Buttons;
            ushort down = (ushort)(buttons & ~prevButtons);
            bool up = (buttons & DPAD_UP) != 0 || s.LY > 18000;
            bool downDir = (buttons & DPAD_DOWN) != 0 || s.LY < -18000;
            bool left = (buttons & DPAD_LEFT) != 0 || s.LX < -18000;
            bool right = (buttons & DPAD_RIGHT) != 0 || s.LX > 18000;
            bool wasUp = pUp, wasDown = pDown, wasLeft = pLeft, wasRight = pRight;
            // Always track edges, even while inactive, so nothing bursts when the window gains focus.
            prevButtons = buttons; pUp = up; pDown = downDir; pLeft = left; pRight = right;

            // Guide (Xbox) button: global toggle, emitted regardless of foreground/paddles.
            // Xbox mode/Game Bar prefer Guide over Win+G, and the HID stream cannot be relied
            // on there; XInput reports Guide on the standard 0x0400 bit where the OS passes it.
            if ((down & GUIDE) != 0)
            {
                Log.Write($"NAV guide button (XInput buttons=0x{buttons:X4})");
                _intent(NavIntent.ToggleApp);
            }
            ushort unknown = (ushort)(buttons & ~KNOWN_MASK);
            if (unknown != 0 && (down & unknown) != 0)
                Log.Write($"NAV unknown XInput bits 0x{unknown:X4} (all=0x{buttons:X4})");

            bool foreground = IsOurWindowForeground();
            bool paddles = false;
            try { paddles = _paddlesHeld(); } catch { }
            if (!foreground || paddles)
            {
                // Diagnoses "window visible but not foreground" (blocked activation) without spamming during games.
                bool vis = false;
                try { vis = _anyVisible(); } catch { }
                if (vis && down != 0)
                    Log.Write($"NAV gated: buttons=0x{down:X4} foregroundOurs={foreground} paddlesHeld={paddles} fg={FgDescription()}");
                Thread.Sleep(16); continue;
            }

            long now = Environment.TickCount64;
            void Emit(NavIntent i) => _intent(i);
            void Dir(bool held, bool wasHeld, NavIntent intent, ref long nextRepeat)
            {
                if (held && !wasHeld) { Emit(intent); nextRepeat = now + 400; }
                else if (held && now >= nextRepeat) { Emit(intent); nextRepeat = now + 130; }
                else if (!held) nextRepeat = 0;
            }
            Dir(up, wasUp, NavIntent.Up, ref repUp);
            Dir(downDir, wasDown, NavIntent.Down, ref repDown);
            Dir(left, wasLeft, NavIntent.Left, ref repLeft);
            Dir(right, wasRight, NavIntent.Right, ref repRight);

            if ((down & BTN_A) != 0) Emit(NavIntent.Activate);
            if ((down & BTN_B) != 0) Emit(NavIntent.Back);
            if ((down & (RB | BTN_Y)) != 0) Emit(NavIntent.CycleNext);
            if ((down & (LB | BTN_X)) != 0) Emit(NavIntent.CyclePrev);
            if ((down & START) != 0) Emit(NavIntent.ShowMain);
            if ((down & BACK) != 0) Emit(NavIntent.HideAll);

            Thread.Sleep(16);
        }
    }
}

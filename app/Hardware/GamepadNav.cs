using System.Runtime.InteropServices;

namespace LegionHelper.Hardware;

/// <summary>What the controller asked the UI to do (produced on the poll thread, handled on the UI thread).</summary>
public enum NavIntent { Up, Down, Left, Right, Activate, Back, CycleNext, CyclePrev, ShowMain, HideAll }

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
    [DllImport("user32.dll")] static extern uint SendInput(uint n, Input[] inputs, int size);

    const uint KEYDOWN = 0x0000, KEYUP = 0x0002;
    public const ushort VK_TAB = 0x09, VK_RETURN = 0x0D, VK_SHIFT = 0x10, VK_ESCAPE = 0x1B, VK_SPACE = 0x20,
        VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28, VK_MENU = 0x12;

    static Input Key(ushort vk, bool up) => new() { type = 1, ki = new KeybdInput { wVk = vk, dwFlags = up ? KEYUP : KEYDOWN } };

    /// <summary>Sends a key press (down+up) to the foreground window.</summary>
    public static void Press(ushort vk) { SendInput(2, [Key(vk, false), Key(vk, true)], Marshal.SizeOf<Input>()); }

    /// <summary>Tab (next focus) or Shift+Tab (previous focus).</summary>
    public static void Tab(bool previous)
    {
        if (previous) SendInput(4, [Key(VK_SHIFT, false), Key(VK_TAB, false), Key(VK_TAB, true), Key(VK_SHIFT, true)], Marshal.SizeOf<Input>());
        else Press(VK_TAB);
    }

    /// <summary>Alt+Down — opens a focused combo box dropdown.</summary>
    public static void AltDown() => SendInput(4, [Key(VK_MENU, false), Key(VK_DOWN, false), Key(VK_DOWN, true), Key(VK_MENU, true)], Marshal.SizeOf<Input>());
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
        START = 0x0010, BACK = 0x0020, LB = 0x0100, RB = 0x0200, BTN_A = 0x1000, BTN_B = 0x2000, BTN_X = 0x4000, BTN_Y = 0x8000;

    readonly Func<bool> _enabled;
    readonly Func<bool> _paddlesHeld;
    readonly Action<NavIntent> _intent;
    readonly int _pid = System.Diagnostics.Process.GetCurrentProcess().Id;
    volatile bool _run = true;
    Thread? _thread;

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    public GamepadNav(Func<bool> enabled, Func<bool> paddlesHeld, Action<NavIntent> intent)
    {
        _enabled = enabled; _paddlesHeld = paddlesHeld; _intent = intent;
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
        return h != IntPtr.Zero && GetWindowThreadProcessId(h, out uint pid) == (uint)_pid;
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

            bool foreground = IsOurWindowForeground();
            bool paddles = false;
            try { paddles = _paddlesHeld(); } catch { }
            if (!foreground || paddles) { Thread.Sleep(16); continue; }

            long now = Environment.TickCount64;
            void Dir(bool held, bool wasHeld, NavIntent intent, ref long nextRepeat)
            {
                if (held && !wasHeld) { _intent(intent); nextRepeat = now + 400; }
                else if (held && now >= nextRepeat) { _intent(intent); nextRepeat = now + 130; }
                else if (!held) nextRepeat = 0;
            }
            Dir(up, wasUp, NavIntent.Up, ref repUp);
            Dir(downDir, wasDown, NavIntent.Down, ref repDown);
            Dir(left, wasLeft, NavIntent.Left, ref repLeft);
            Dir(right, wasRight, NavIntent.Right, ref repRight);

            if ((down & BTN_A) != 0) _intent(NavIntent.Activate);
            if ((down & BTN_B) != 0) _intent(NavIntent.Back);
            if ((down & (RB | BTN_Y)) != 0) _intent(NavIntent.CycleNext);
            if ((down & (LB | BTN_X)) != 0) _intent(NavIntent.CyclePrev);
            if ((down & START) != 0) _intent(NavIntent.ShowMain);
            if ((down & BACK) != 0) _intent(NavIntent.HideAll);

            Thread.Sleep(16);
        }
    }
}

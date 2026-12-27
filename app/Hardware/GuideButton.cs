using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace LegionHelper.Hardware;

/// <summary>
/// Guide-button press for opening Xbox Game Bar — the way GoTweaks does it: a virtual Xbox
/// 360 pad (ViGEmBus) with only the Guide bit tapped, held ~120 ms. This works in Xbox mode,
/// where the Win+G keystroke is ignored and Game Bar listens for Guide. Without the ViGEmBus
/// driver (one-time install) it falls back to Win+G, which still opens Game Bar on the desktop.
/// Guide belongs to Game Bar — this never toggles the helper window.
/// </summary>
public static class GuideButton
{
    static readonly object _lock = new();
    static ViGEmClient? _client;
    static IXbox360Controller? _pad;
    static bool _tried;

    /// <summary>Presses Guide (async: the 120 ms hold must not freeze the UI thread).</summary>
    public static void Press() => Task.Run(PressCore);

    static void PressCore()
    {
        try
        {
            lock (_lock)
            {
                if (!_tried)
                {
                    _tried = true;
                    try
                    {
                        _client = new ViGEmClient();
                        _pad = _client.CreateXbox360Controller();
                        _pad.AutoSubmitReport = true;
                        // ViGEm.Client 1.x: the target must be connected explicitly, otherwise
                        // SetButtonState throws VigemInvalidTargetException.
                        _pad.Connect();
                        Log.Write("Guide: virtual pad ready");
                    }
                    catch (Exception ex)
                    {
                        // No ViGEmBus driver: log once with install guidance, then Win+G fallback below.
                        Log.Write($"Guide: ViGEm unavailable ({ex.Message}) - Win+G fallback. Install the ViGEm Bus Driver (winget: ViGEm.ViGEmBus) for Guide presses in Xbox mode.");
                    }
                }

                if (_pad is null)
                {
                    Shortcuts.SendKeys("5B+47"); // Win+G fallback (desktop Game Bar)
                    return;
                }

                _pad.SetButtonState(Xbox360Button.Guide, true);
                Thread.Sleep(120);
                _pad.SetButtonState(Xbox360Button.Guide, false);
                Log.Write("Guide: pressed on virtual pad (opens Game Bar)");
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Guide press failed ({ex.Message}) - Win+G fallback");
            try { Shortcuts.SendKeys("5B+47"); } catch { }
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using SharpHook.Native;
using VoiceWink.Helpers;
using VoiceWink.Services.Input;

namespace VoiceWink.Controls;

/// <summary>ONB-17: "Press your hotkey once to check" on setup's hotkey step, ticked when the key is seen.</summary>
/// <remarks>Polls the key state, because the keyboard hook does not run yet during a first setup.</remarks>
internal sealed class HotkeyCheckLine
{
    private readonly HotkeyService _hotkeys;
    private readonly HotkeyPressWatch _watch = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    // The hook's broad question: a Left Ctrl that comes with AltGr is not a press.
    private readonly bool _altGrLayout = KeyboardLayoutProfile.AnyInstalledLayoutUsesAltGr();
    private string? _hotkey;
    private HotkeyBinding? _binding;
    private bool _active;
    private bool _seen;

    internal TextBlock Root { get; } = new()
    {
        FontSize = 13,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed,
    };

    internal HotkeyCheckLine(HotkeyService hotkeys)
    {
        _hotkeys = hotkeys;
        AutomationProperties.SetLiveSetting(Root, AutomationLiveSetting.Polite);
        _timer.Tick += (_, _) => Poll();
    }

    /// <summary>The hotkey to check; null hides the line. Another hotkey starts a new check.</summary>
    internal void SetHotkey(string? hotkey)
    {
        if (hotkey == _hotkey) return;
        _hotkey = hotkey;
        _binding = HotkeyBinding.TryParse(hotkey, out var binding, out _) ? binding : null;
        _seen = false;
        Root.Text = "Press your hotkey once to check";
        Root.Foreground = AppTheme.Brush(AppTheme.SubtleText);
        Root.Visibility = _binding is null ? Visibility.Collapsed : Visibility.Visible;
        Restart();
    }

    /// <summary>On while the step shows. The page calls it: a child's Loaded and Unloaded also fire when the step is cached.</summary>
    internal void SetActive(bool active)
    {
        _active = active;
        HotkeyCapture.EndAny(); // a cached step is left without its box being unloaded
        _hotkeys.CheckPassThrough.Gate = active ? ForegroundOwnership.IsForegroundOurs : null;
        Restart();
    }

    /// <summary>Whether this key press is the hotkey being checked, which must not also open a drop-down or press a button.</summary>
    internal bool Takes(global::Windows.System.VirtualKey key)
        => _active && !HotkeyCapture.InProgress && _binding is { } binding && (int)key == HotkeyService.MapKeyCodeToVk(binding.Trigger)
           && HotkeyModifierMatch.IsSatisfiedBy(binding, _hotkeys.KeyDownProbe, _altGrLayout);

    private void Restart()
    {
        _watch.Reset(_binding);
        if (_active && !_seen && _binding is not null) _timer.Start();
        else _timer.Stop();
    }

    private void Poll()
    {
        if (HotkeyCapture.InProgress || !ForegroundOwnership.IsForegroundOurs())
        {
            _watch.Reset(_binding);
            return;
        }
        if (!_watch.Poll(IsPressed, _hotkeys.KeyDownProbe, _altGrLayout)) return;

        _seen = true;
        _timer.Stop();
        Root.Text = $"\u2713 {HotkeyKeyDisplay.Describe(_hotkey!)} detected";
        Root.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
        // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
        (FrameworkElementAutomationPeer.FromElement(Root) ?? FrameworkElementAutomationPeer.CreatePeerForElement(Root))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // Any bit: the "pressed since the last call" bit catches a press shorter than one poll, such as Pause.
    private static bool IsPressed(KeyCode key)
        => HotkeyService.MapKeyCodeToVk(key) is var vk and not 0 && NativeInterop.GetAsyncKeyState(vk) != 0;
}

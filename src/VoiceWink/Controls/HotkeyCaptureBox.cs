using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VoiceWink.Helpers;
using Windows.UI.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace VoiceWink.Controls;

/// <summary>HKY-5: a button that shows a hotkey; click it, then press the new one. Escape, a second click or leaving the box cancels.</summary>
/// <remarks>Reads the keys its own window receives, because no keyboard hook runs during a first setup.</remarks>
internal sealed class HotkeyCaptureBox
{
    private readonly string _title;
    private readonly TextBlock _label;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(25) };
    private readonly PointerEventHandler _onPointerPressed;
    private UIElement? _pointerRoot;
    private HotkeyCapture? _capture;
    private string _hotkey = string.Empty;
    private bool _announcing;

    internal Button Root { get; }

    /// <summary>Why the last press was refused, for the host to place under the row.</summary>
    internal TextBlock Message { get; } = new()
    {
        FontSize = 12,
        Foreground = AppTheme.Brush(AppTheme.WarningText),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        Visibility = Visibility.Collapsed,
    };

    /// <summary>Raised with the canonical hotkey once every key is up again.</summary>
    internal event Action<string>? Captured;

    internal HotkeyCaptureBox(string title, double minWidth)
    {
        _title = title;
        Root = AppTheme.CreateSecondaryButton(string.Empty, (_, _) => Toggle());
        _label = (TextBlock)Root.Content;
        Root.MinWidth = minWidth;
        Root.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(Root, AutomationLiveSetting.Polite);
        _onPointerPressed = OnPointerPressed;
        _timer.Tick += (_, _) => Tick();
        Root.PreviewKeyDown += OnPreviewKeyDown;
        // The release of Alt or F10 would otherwise open the window menu.
        Root.PreviewKeyUp += (_, e) =>
        {
            _capture?.Release((int)e.Key);
            e.Handled |= _capture is not null && e.Key is (VirtualKey.Menu or VirtualKey.F10);
        };
        Root.LostFocus += (_, _) => Stop();
        Root.Unloaded += (_, _) => Stop();
        Refresh(null);
    }

    /// <summary>Shows a hotkey; empty reads "None".</summary>
    internal void Show(string canonical)
    {
        _hotkey = canonical;
        if (_capture is null) Refresh(null);
    }

    private void Toggle()
    {
        if (_capture is not null)
        {
            Stop();
            return;
        }
        // The app's buttons do not take focus on a click, and the keys go to the focused control.
        if (!Root.Focus(FocusState.Programmatic)) return;
        _capture = HotkeyCapture.Start(IsDown, Environment.TickCount64);
        if (_capture is null)
        {
            _timer.Start(); // clears the line once the dictation is finished
            Refresh("Wait until the dictation is finished.");
            return;
        }
        _pointerRoot = Root.XamlRoot?.Content;
        _pointerRoot?.AddHandler(UIElement.PointerPressedEvent, _onPointerPressed, true);
        _timer.Start();
        Refresh(null);
    }

    private void Stop()
    {
        _capture?.TryEnd();
        _capture = null;
        _timer.Stop();
        _pointerRoot?.RemoveHandler(UIElement.PointerPressedEvent, _onPointerPressed);
        _pointerRoot = null;
        Refresh(null);
    }

    private void Tick()
    {
        if (_capture is null)
        {
            if (!HotkeyCapture.IsBusy) Stop();
            return;
        }
        if (_capture is not { IsCurrent: true } capture || !ForegroundOwnership.IsForegroundOurs())
        {
            Stop();
            return;
        }
        if (capture.Poll(IsDown, Environment.TickCount64) is { } binding)
        {
            var saves = capture.TryEnd();
            Stop();
            if (saves) Captured?.Invoke(binding.Canonical);
            return;
        }
        if (!capture.IsCurrent) Stop();
        else Refresh(HotkeyCapture.Describe(capture.Refusal));
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        // The Enter sent after a dictation pasted into this window would click the box.
        if (_capture is null && e.Key == VirtualKey.Enter && HotkeyCapture.MayBePasteEnter(Environment.TickCount64))
        {
            e.Handled = true;
            return;
        }
        // Tab leaves the box, and LostFocus ends the capture; WinUI does not move the focus on Ctrl+Tab.
        if (_capture is not { } capture || (e.Key == VirtualKey.Tab && !IsDown((int)VirtualKey.Control))) return;
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Stop();
            return;
        }
        // Alt+F4 still closes the window.
        e.Handled = !(e.Key == VirtualKey.F4 && IsDown((int)VirtualKey.Menu));
        if (e.KeyStatus.WasKeyDown || !capture.IsCurrent) return;
        capture.Press((int)e.Key, IsDownAtEvent, Environment.TickCount64);
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var button = e.GetCurrentPoint(null).Properties.PointerUpdateKind switch
        {
            PointerUpdateKind.XButton1Pressed => VirtualKey.XButton1,
            PointerUpdateKind.XButton2Pressed => VirtualKey.XButton2,
            _ => VirtualKey.None,
        };
        if (button != VirtualKey.None)
        {
            e.Handled = true;
            if (_capture is { IsCurrent: true } capture) capture.Press((int)button, IsDownAtEvent, Environment.TickCount64);
        }
        // A click elsewhere cancels, also on a button that does not take focus; a click on the box is Toggle's.
        else if (!Root.IsPointerOver) Stop();
    }

    // Now, for the mouse and for a key whose press went to another program's hotkey, or at the last input this window read.
    private static bool IsDown(int vk) => (NativeInterop.GetAsyncKeyState(vk) & 0x8000) != 0 || IsDownAtEvent(vk);

    // The state at the last input this window read: a Ctrl pressed after the key being handled does not count yet.
    private static bool IsDownAtEvent(int vk)
        => InputKeyboardSource.GetKeyStateForCurrentThread((VirtualKey)vk).HasFlag(CoreVirtualKeyStates.Down);

    private void Refresh(string? message)
    {
        var listening = _capture is not null;
        var face = listening ? "Press your shortcut"
            : _hotkey.Length == 0 ? "None"
            : HotkeyKeyDisplay.Describe(_hotkey);
        var spoken = $"{_title}, {message ?? face}";
        if (spoken == AutomationProperties.GetName(Root) && face == _label.Text) return;

        _label.Text = face;
        if (Root.BorderBrush is SolidColorBrush border)
            border.Color = listening ? AppTheme.AccentBlue : AppTheme.CardBorderColor;
        Message.Text = message ?? string.Empty;
        Message.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(Root, spoken);
        Announce();
    }

    // Queued, so a hotkey the page refuses at once is never spoken as set.
    private void Announce()
    {
        if (_announcing || !Root.IsLoaded) return;
        _announcing = Root.DispatcherQueue.TryEnqueue(() =>
        {
            _announcing = false;
            // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
            (FrameworkElementAutomationPeer.FromElement(Root) ?? FrameworkElementAutomationPeer.CreatePeerForElement(Root))
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }
}

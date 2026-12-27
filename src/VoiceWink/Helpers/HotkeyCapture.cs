using SharpHook.Native;
using VoiceWink.Services.Input;

namespace VoiceWink.Helpers;

/// <summary>HKY-5: one "press your shortcut" capture: which key press becomes the hotkey, and which box is listening.</summary>
/// <remarks>Holds no keyboard hook and no timer. The box feeds it the keys its window receives; the hook only asks <see cref="InProgress"/>.</remarks>
internal sealed class HotkeyCapture
{
    /// <summary>A key still down after this long lost its release (a locked screen, another desktop); the capture ends unsaved.</summary>
    internal const long LostReleaseMs = 5000;

    /// <summary>How long after a dictation its own Enter may still arrive.</summary>
    internal const long PasteEnterMs = 500;

    private static readonly KeyCode[] ModifierKeys =
    [
        KeyCode.VcLeftControl, KeyCode.VcRightControl, KeyCode.VcLeftShift, KeyCode.VcRightShift,
        KeyCode.VcLeftAlt, KeyCode.VcRightAlt, KeyCode.VcLeftMeta, KeyCode.VcRightMeta,
    ];

    private static readonly Dictionary<int, KeyCode> KeyByVk = HotkeyService.AllKeys
        .Select(name => HotkeyService.MapKeyCode(name)!.Value)
        .ToDictionary(HotkeyService.MapKeyCodeToVk);

    // Every key and the two mouse buttons a hotkey may use; 0xFF is no key.
    private static readonly int[] AllVks = [.. Enumerable.Range(0x05, 0xFA)];

    // Read on the hook thread, written on the UI thread, ended from any thread.
    private static volatile HotkeyCapture? _current;
    private static volatile bool _pipelineBusy;
    private static long _idleSince;
    private static int _pastes;

    // One press runs from the first key down until every key is up.
    private long? _pressStarted;
    private readonly HashSet<KeyCode> _modifiersPressed = [];
    private int _triggerVk;
    private HotkeyBinding? _binding;
    // Not seen from its first key on, or more than one key beside the modifiers: such a press saves nothing.
    private bool _unclear;
    private readonly HashSet<int> _keysSeenDown = [];

    private HotkeyCapture(Func<int, bool> isDown, long now)
    {
        if (!AllVks.Any(isDown)) return;
        _pressStarted = now;
        _unclear = true;
    }

    /// <summary>Whether a box is listening; the hook then lets key presses in VoiceWink's own window through.</summary>
    internal static bool InProgress => _current is not null;

    /// <summary>Whether this capture still owns the keyboard.</summary>
    internal bool IsCurrent => _current == this;

    /// <summary>Why the last press was refused; None while a new press is under way.</summary>
    internal HotkeyBindingError Refusal { get; private set; }

    /// <summary>Starts listening and ends any other capture; null while a dictation is recorded or processed: its keys must keep working, and its paste must not become the hotkey.</summary>
    internal static HotkeyCapture? Start(Func<int, bool> isDown, long now)
    {
        var capture = new HotkeyCapture(isDown, now);
#pragma warning disable CS0420 // Interlocked gives the volatile field full fences
        Interlocked.Exchange(ref _current, capture);
#pragma warning restore CS0420
        // Read after the write, so a dictation that starts at this moment is seen here or ends the capture itself.
        if (!IsBusy) return capture;
        capture.TryEnd();
        return null;
    }

    /// <summary>Ends whichever capture is running; safe from any thread.</summary>
    internal static void EndAny() => _current = null;

    /// <summary>Whether a dictation is recorded or processed, or a text is being pasted.</summary>
    internal static bool IsBusy => _pipelineBusy || Volatile.Read(ref _pastes) > 0;

    /// <summary>A paste starts, "Paste last" included; its Ctrl+V must not become the hotkey, so a capture ends.</summary>
    internal static void BeginPaste()
    {
        Interlocked.Increment(ref _pastes);
        EndAny();
    }

    /// <summary>The paste of one <see cref="BeginPaste"/> is over.</summary>
    internal static void EndPaste() => Interlocked.Decrement(ref _pastes);

    /// <summary>Clears the process-wide state; other tests leave a paste open.</summary>
    internal static void ResetForTesting()
    {
        _pastes = 0;
        _pipelineBusy = false;
        EndAny();
    }

    /// <summary>Published on every change of the pipeline; a dictation that starts ends the capture.</summary>
    internal static void SetPipelineBusy(bool busy, long now)
    {
        if (_pipelineBusy && !busy) Volatile.Write(ref _idleSince, now);
        _pipelineBusy = busy;
        if (busy) EndAny();
    }

    /// <summary>Whether an Enter now may be the one sent after a paste, which looks like a pressed one.</summary>
    internal static bool MayBePasteEnter(long now) => _pipelineBusy || now - Volatile.Read(ref _idleSince) < PasteEnterMs;

    /// <summary>Ends this capture; true for the one caller that ended it, and only that caller may save.</summary>
#pragma warning disable CS0420 // Interlocked gives the volatile field full fences
    internal bool TryEnd() => Interlocked.CompareExchange(ref _current, null, this) == this;
#pragma warning restore CS0420

    /// <summary>A key or mouse button went down; repeats must not be passed on. <paramref name="isDown"/> tells the state at that press, not now.</summary>
    internal void Press(int vk, Func<int, bool> isDown, long now)
    {
        NoteModifiers(isDown, now);
        if (IsModifier(vk)) return;
        if (_unclear || _triggerVk != 0)
        {
            RefuseUnclear();
            return;
        }
        BeginPress(now);
        _triggerVk = vk;
        if (!KeyByVk.TryGetValue(vk, out var key))
        {
            Refusal = HotkeyBindingError.UnknownToken;
            return;
        }
        // altGrLayout false: AltGr counts as Ctrl + Alt here, so AltGr beside a key is refused instead of dropped.
        var candidate = new HotkeyBinding(
            HotkeyModifierMatch.Effective(k => isDown(HotkeyService.MapKeyCodeToVk(k)), altGrLayout: false), key);
        Refusal = HotkeyBinding.Validate(candidate);
        if (Refusal == HotkeyBindingError.None) _binding = candidate;
    }

    /// <summary>A key went up. Windows keeps the press of another program's hotkey from this window, so only its release shows it.</summary>
    internal void Release(int vk)
    {
        if (_pressStarted is not null && !_unclear && vk != _triggerVk && !IsModifier(vk)) RefuseUnclear();
    }

    /// <summary>The finished hotkey once every key is up, else null.</summary>
    internal HotkeyBinding? Poll(Func<int, bool> isDown, long now)
    {
        NoteModifiers(isDown, now);
        // Every key, not only the hotkey's: one still held would click the box or a dialog next.
        var anyDown = false;
        foreach (var vk in AllVks)
        {
            if (!isDown(vk)) continue;
            anyDown = true;
            BeginPress(now);
            if (!IsModifier(vk)) _keysSeenDown.Add(vk);
        }
        if (_pressStarted is not { } started) return null;
        if (anyDown)
        {
            if (now - started >= LostReleaseMs) TryEnd();
            return null;
        }

        // A key was down whose press never arrived.
        if (!_unclear && _keysSeenDown.Any(vk => vk != _triggerVk)) RefuseUnclear();
        var result = _unclear ? null : _triggerVk != 0 ? _binding : ModifierAlone();
        _pressStarted = null;
        _modifiersPressed.Clear();
        _triggerVk = 0;
        _binding = null;
        _unclear = false;
        _keysSeenDown.Clear();
        return result;
    }

    /// <summary>What the box says about a refused press; null for none.</summary>
    internal static string? Describe(HotkeyBindingError refusal) => refusal switch
    {
        HotkeyBindingError.None => null,
        HotkeyBindingError.TypingKeyNeedsCtrl => "Letters, digits and Space need Ctrl.",
        HotkeyBindingError.UnsupportedModifier => "Alt and the Windows key can't be combined with other keys.",
        HotkeyBindingError.NoTrigger => "Add a key that isn't Ctrl or Shift.",
        HotkeyBindingError.MultipleTriggers => "Not recognized. Try again or choose from the list.",
        _ => "This key can't be a hotkey.",
    };

    private static bool IsModifier(int vk) => vk is >= 0x10 and <= 0x12 or >= 0xA0 and <= 0xA5 or 0x5B or 0x5C;

    private void RefuseUnclear()
    {
        _unclear = true;
        Refusal = HotkeyBindingError.MultipleTriggers;
    }

    private void NoteModifiers(Func<int, bool> isDown, long now)
    {
        foreach (var key in ModifierKeys)
        {
            if (!isDown(HotkeyService.MapKeyCodeToVk(key))) continue;
            BeginPress(now);
            _modifiersPressed.Add(key);
        }
    }

    private void BeginPress(long now)
    {
        if (_pressStarted is not null) return;
        _pressStarted = now;
        Refusal = HotkeyBindingError.None;
    }

    private HotkeyBinding? ModifierAlone()
    {
        // AltGr reports a Left Ctrl nobody pressed.
        if (_modifiersPressed.Contains(KeyCode.VcRightAlt)) _modifiersPressed.Remove(KeyCode.VcLeftControl);
        if (_modifiersPressed.Count == 1)
        {
            var key = _modifiersPressed.Single();
            if (KeyByVk.ContainsValue(key)) return new HotkeyBinding(HotkeyModifiers.None, key);
            Refusal = HotkeyBindingError.UnknownToken; // the Windows key
            return null;
        }
        Refusal = _modifiersPressed.All(key => key is KeyCode.VcLeftControl or KeyCode.VcRightControl
                or KeyCode.VcLeftShift or KeyCode.VcRightShift)
            ? HotkeyBindingError.NoTrigger
            : HotkeyBindingError.UnsupportedModifier;
        return null;
    }
}

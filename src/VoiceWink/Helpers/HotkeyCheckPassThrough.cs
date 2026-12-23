using SharpHook.Native;
using VoiceWink.Models.Enums;

namespace VoiceWink.Helpers;

/// <summary>ONB-17: lets key presses reach setup's hotkey check, which reads the key state a suppressed press never updates.</summary>
internal sealed class HotkeyCheckPassThrough
{
    private volatile Func<bool>? _gate;
    private volatile RecordingState _pipeline = RecordingState.Idle;

    // Hook thread only.
    private readonly HashSet<KeyCode> _passed = [];

    /// <summary>Set while the check is on screen; answers whether VoiceWink is in front. Null = off.</summary>
    internal Func<bool>? Gate { set => _gate = value; }

    /// <summary>The recording pipeline's state, published on every change.</summary>
    internal RecordingState Pipeline { set => _pipeline = value; }

    /// <summary>Whether this press goes to the check instead of the hotkeys; a starting or running recording keeps its cancel and stop key.</summary>
    internal bool OnDown(KeyCode key, bool handsFree, Func<KeyCode, bool> isHeld)
    {
        // A key let through stays let through while held: its repeat must not start a recording once the step is left.
        if (_passed.Contains(key) && isHeld(key)) return true;
        _passed.Remove(key); // released where the hook does not see it, such as the lock screen
        if (handsFree || _pipeline is RecordingState.Starting or RecordingState.Recording) return false;
        if (_gate is not { } gate || !gate()) return false;
        _passed.Add(key);
        return true;
    }

    /// <summary>Whether this release belongs to a press that was let through; suppressing it would leave the key down in Windows.</summary>
    internal bool OnUp(KeyCode key) => _passed.Remove(key);
}

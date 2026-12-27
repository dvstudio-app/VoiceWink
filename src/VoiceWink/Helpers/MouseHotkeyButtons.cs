using SharpHook.Native;

namespace VoiceWink.Helpers;

/// <summary>HKY-22: the mouse's Back and Forward buttons as hotkey triggers, on the same <see cref="KeyCode"/> path as the keys.</summary>
/// <remarks>One instance per <c>HotkeyService</c>; its state belongs to the hook thread.</remarks>
internal sealed class MouseHotkeyButtons
{
    // Codes SharpHook never sends, so one KeyCode names a key or a side button everywhere (HKY-22).
    internal const KeyCode Back = (KeyCode)0xFE04;
    internal const KeyCode Forward = (KeyCode)0xFE05;

    private readonly HashSet<KeyCode> _swallowed = [];

    /// <summary>The trigger for a side button; <see cref="KeyCode.VcUndefined"/> for every other button.</summary>
    internal static KeyCode Map(MouseButton button) => button switch
    {
        MouseButton.Button4 => Back,
        MouseButton.Button5 => Forward,
        _ => KeyCode.VcUndefined
    };

    internal static bool IsSideButton(KeyCode key) => key is Back or Forward;

    /// <summary>Runs a side button's press through the hotkeys; true swallows it.</summary>
    internal bool OnPressed(MouseButton button, long timestampMs, Func<KeyCode, long, bool> handleDown)
    {
        var key = Map(button);
        if (key == KeyCode.VcUndefined) return false;
        _swallowed.Remove(key); // its release was lost, such as over an elevated window
        if (!handleDown(key, timestampMs)) return false;
        _swallowed.Add(key);
        return true;
    }

    /// <summary>Finishes the gesture; true swallows the release, exactly when its press was swallowed.</summary>
    internal bool OnReleased(
        MouseButton button, long timestampMs, Func<KeyCode, long, bool> handleUp, Func<KeyCode, bool> isHeld)
    {
        var key = Map(button);
        if (key == KeyCode.VcUndefined) return false;
        // Not handleUp's answer: Windows goes back on the release, so a rebind or a paste mid-hold would navigate.
        // Held in Windows means a later press arrived while no hook ran; swallowing its release would leave it down.
        var swallowed = _swallowed.Remove(key) && !isHeld(key);
        handleUp(key, timestampMs);
        return swallowed;
    }
}

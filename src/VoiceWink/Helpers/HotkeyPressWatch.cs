using SharpHook.Native;

namespace VoiceWink.Helpers;

/// <summary>ONB-17: sees one fresh press of a hotkey in polled key states. Pure.</summary>
internal sealed class HotkeyPressWatch
{
    private HotkeyBinding? _binding;
    private bool _wasDown;

    /// <summary>Starts over; a key already held counts only after a release.</summary>
    internal void Reset(HotkeyBinding? binding)
    {
        _binding = binding;
        _wasDown = true;
    }

    /// <summary>True on the poll that finds the trigger newly pressed with its modifiers held.</summary>
    internal bool Poll(Func<KeyCode, bool> isPressed, Func<KeyCode, bool> isHeld, bool altGrLayout)
    {
        if (_binding is not { } binding) return false;

        var down = isPressed(binding.Trigger);
        var fresh = down && !_wasDown;
        _wasDown = down;

        // AltGr also reports a Left Ctrl nobody pressed.
        var phantom = altGrLayout && binding.Trigger == KeyCode.VcLeftControl && isHeld(KeyCode.VcRightAlt);
        return fresh && !phantom && HotkeyModifierMatch.IsSatisfiedBy(binding, isHeld, altGrLayout);
    }
}

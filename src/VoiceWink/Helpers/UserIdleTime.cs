using System;
using System.Runtime.InteropServices;

namespace VoiceWink.Helpers;

/// <summary>UPD-18: how long the user has been away from mouse and keyboard, so an automatic update restarts only while nobody is working.</summary>
internal static class UserIdleTime
{
    /// <summary>Time since the last input in this session; zero when Windows cannot tell, so an unknown reads as "busy".</summary>
    public static TimeSpan Read()
    {
        var info = new NativeInterop.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<NativeInterop.LASTINPUTINFO>() };
        // Last input first, then now: read the other way round, input between the two calls would look like the future.
        if (!NativeInterop.GetLastInputInfo(ref info)) return TimeSpan.Zero;
        return ComputeElapsed(info.dwTime, NativeInterop.GetTickCount());
    }

    /// <summary>Milliseconds from <paramref name="lastInputTick"/> to <paramref name="nowTick"/> across the 49.7-day tick wrap; a last input up to 10 s after now reads as zero.</summary>
    internal static TimeSpan ComputeElapsed(uint lastInputTick, uint nowTick)
    {
        // Unsigned, so an idle past 24.8 days stays long; only a few seconds of "future" input is the read-order skew.
        var elapsed = unchecked(nowTick - lastInputTick);
        const uint FutureSkewMs = 10_000;
        return elapsed > uint.MaxValue - FutureSkewMs ? TimeSpan.Zero : TimeSpan.FromMilliseconds(elapsed);
    }
}

namespace VoiceWink.Services.AppMode;

/// <summary>
/// Process-name lookup abstraction. Introduced as a DI
/// seam so <see cref="AppModeManager"/> can be tested against a fake that
/// simulates the slow <c>Process.GetProcessById</c> behavior observed under
/// contention (a 2.25 s UI-thread block on 2026-05-21 was diagnosed there).
///
/// <para>Visibility is <c>public</c> because <see cref="AppModeManager"/> is
/// public with a public constructor that takes this interface — the
/// accessibility chain must hold.</para>
/// </summary>
public interface IActiveWindowService
{
    /// <summary>
    /// Look up the process name for a previously-captured PID. This is the
    /// slow .NET-enumeration step. Designed to be called from a
    /// thread-pool worker via
    /// <see cref="Helpers.BoundedComCall.RunBoundedAsync{T}"/> with a tight
    /// timeout so a wedged lookup can't block the UI dispatcher. Returns
    /// <c>null</c> on lookup failure (PID exited, access denied, etc.).
    /// </summary>
    string? GetProcessNameById(int pid);
}

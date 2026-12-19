namespace VoiceWink.Helpers;

/// <summary>
/// UPD-18: a What's new held back by a tray start, shown the next time the user opens the
/// main window. UI thread only; the caller feeds it the window's activations.
/// </summary>
internal sealed class DeferredWhatsNew
{
    private readonly Func<bool> _isOnScreen;
    private readonly Func<bool> _isOnboarding;
    private readonly Func<bool> _isQuitting;
    private readonly Func<Task<bool>> _tryShowAsync;
    private bool _armed;
    private bool _inFlight;

    /// <param name="tryShowAsync">Shows the dialog; true once nothing is left to show (shown, or no longer newer).</param>
    public DeferredWhatsNew(Func<bool> isOnScreen, Func<bool> isOnboarding, Func<bool> isQuitting, Func<Task<bool>> tryShowAsync)
    {
        _isOnScreen = isOnScreen;
        _isOnboarding = isOnboarding;
        _isQuitting = isQuitting;
        _tryShowAsync = tryShowAsync;
    }

    public bool IsArmed => _armed;

    public void Arm() => _armed = true;

    /// <summary>Called after the window was activated; a hidden window (the tray menu) does not count.</summary>
    public async Task OnActivatedAsync()
    {
        if (!_armed || _inFlight) return;
        if (_isQuitting()) { _armed = false; return; }
        if (!_isOnScreen() || _isOnboarding()) return;

        _inFlight = true;
        try
        {
            if (await _tryShowAsync()) _armed = false;
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Deferred What's-new dialog failed (non-fatal); it stays armed");
        }
        finally
        {
            _inFlight = false;
        }
    }
}

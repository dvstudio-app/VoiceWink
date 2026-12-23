using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;
using Serilog;

namespace VoiceWink.Helpers;

/// <summary>UI-5: the main window's one ContentDialog slot — WinUI throws on a second ShowAsync per XamlRoot.</summary>
internal sealed class DialogLease
{
    /// <summary>The lease for the main window, the only XamlRoot these dialogs share.</summary>
    public static DialogLease MainWindow { get; } = new();

    private readonly SemaphoreSlim _slot = new(1, 1);
    private readonly CancellationTokenSource _windowClosed = new();

    /// <summary>The slot, or null at once (logged, naming <paramref name="dialog"/>) when another dialog holds it.</summary>
    public IDisposable? TryAcquire(string dialog)
    {
        if (_slot.Wait(0)) return new Lease(_slot);
        Log.ForContext<DialogLease>().Information("{Dialog} not shown — another dialog is open", dialog);
        return null;
    }

    /// <summary>UI-5b: shows <paramref name="dialog"/> in the slot; None, without showing it, while another dialog holds it.</summary>
    /// <param name="wait">LIC-54: waits for the other dialog to close instead; None when the window closes first.</param>
    public async Task<ContentDialogResult> ShowAsync(ContentDialog dialog, string name, bool wait = false)
    {
        using var slot = wait ? await WaitAsync() : TryAcquire(name);
        return slot is null ? ContentDialogResult.None : await dialog.ShowAsync();
    }

    /// <summary>LIC-54: waits for the slot; null once the window has closed, so nothing is shown on it.</summary>
    public async Task<IDisposable?> WaitAsync()
    {
        try { return await AcquireAsync(_windowClosed.Token); }
        catch (OperationCanceledException) { return null; }
    }

    /// <summary>LIC-54: ends every <see cref="WaitAsync"/>, running and later.</summary>
    public void WindowClosed() => _windowClosed.Cancel();

    /// <summary>Waits for the slot — for a dialog the user asked for that must not be dropped.</summary>
    public async Task<IDisposable> AcquireAsync(CancellationToken ct = default)
    {
        await _slot.WaitAsync(ct);
        // UI-5d: the grant can reach the caller after its token tripped; a stale caller gives the slot back.
        if (ct.IsCancellationRequested)
        {
            _slot.Release();
            ct.ThrowIfCancellationRequested();
        }
        return new Lease(_slot);
    }

    private sealed class Lease(SemaphoreSlim slot) : IDisposable
    {
        private int _released;

        // Idempotent: a second Dispose must not free a slot another dialog now holds.
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                slot.Release();
        }
    }
}

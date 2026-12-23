using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Services.Audio;

/// <summary>ENH-50b: records one spoken request to a temporary WAV on a recorder of its own, apart from the dictation's.</summary>
internal sealed class SpokenRequestRecorder : IDisposable
{
    private static ILogger Logger => Log.ForContext<SpokenRequestRecorder>();

    /// <summary>What every take's file name starts with; the recordings clean-up knows a leftover by it.</summary>
    internal const string FilePrefix = "spoken-request-";
    /// <summary>Put before every shared recording line, so no log reader or tally takes a request for a dictation (ENH-50b).</summary>
    internal const string LogPrefix = "Spoken request: ";
    private static readonly TimeSpan QuitBound = TimeSpan.FromSeconds(1.5);

    private sealed record Take(AudioRecorderService Recorder, string Path, CancellationTokenSource Cts)
    {
        internal Task Started { get; set; } = Task.CompletedTask;
    }

    private readonly Func<CancellationToken, Task<ResolvedRecordingDevice>> _resolve;
    private readonly Func<AudioRecorderService> _createRecorder;
    private readonly Func<string> _folder;
    private readonly object _gate = new();
    private Take? _take;
    private string? _lastPath;
    private Task _released = Task.CompletedTask;

    public SpokenRequestRecorder(RecordingDeviceSelectionService devices)
        : this(devices.ResolveForRecordingAsync, () => new AudioRecorderService(), AppPaths.EnsureRecordings)
    {
    }

    /// <summary>Test seam: the microphone choice, the recorder and the folder as delegates.</summary>
    internal SpokenRequestRecorder(Func<CancellationToken, Task<ResolvedRecordingDevice>> resolve,
        Func<AudioRecorderService> createRecorder, Func<string> folder)
    {
        _resolve = resolve;
        _createRecorder = createRecorder;
        _folder = folder;
    }

    /// <summary>Starts a take; throws when the microphone cannot start or the take was discarded meanwhile.</summary>
    internal Task StartAsync()
    {
        lock (_gate)
        {
            if (_take is not null) throw new InvalidOperationException("A spoken request is already being recorded.");
            var path = Path.Combine(_folder(), $"{FilePrefix}{Guid.NewGuid():N}.wav");
            _lastPath = path;
            var take = new Take(_createRecorder(), path, new());
            take.Recorder.LogPrefix = LogPrefix;
            _take = take;
            return take.Started = Task.Run(() => StartCoreAsync(take));
        }
    }

    private async Task StartCoreAsync(Take take)
    {
        var ct = take.Cts.Token;
        var device = await _resolve(ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            device.Device?.Dispose();
            ct.ThrowIfCancellationRequested();
        }
        // The recorder owns the device from here, also when the start fails (ENH-50b).
        // shortcut: no second try on the default microphone when the chosen one vanishes in this instant, add the dictation's retry if users hit it.
        await take.Recorder.StartRecordingAsync(take.Path, device.Device, ct, device.Kind, 0, device.DeviceTag, device.EndpointId)
            .ConfigureAwait(false);
    }

    /// <summary>Ends the take and returns its closed WAV, which the caller deletes; null when there is none.</summary>
    internal Task<string?> StopAsync(CancellationToken ct = default)
    {
        Take take;
        lock (_gate)
        {
            if (_take is null) return Task.FromResult<string?>(null);
            take = _take;
            _take = null;
        }
        return Task.Run<string?>(async () =>
        {
            try
            {
                await take.Started.ConfigureAwait(false);
                // A microphone lost on the way leaves a cut-off WAV, which must not pass for the whole request (ENH-50b).
                if (!take.Recorder.IsRecording) throw new AudioCaptureUnavailableException("The microphone stopped during the request.");
                await take.Recorder.StopRecordingAsync(ct, grace: true).ConfigureAwait(false);
            }
            catch
            {
                Release(take);
                throw;
            }
            DisposeRecorder(take);
            return take.Path;
        });
    }

    /// <summary>Throws the take away, off the calling thread; completes once the microphone is off and the WAV is gone, and never fails.</summary>
    internal Task DiscardAsync()
    {
        lock (_gate)
        {
            if (_take is not { } take) return _released;
            _take = null;
            return _released = Task.Run(async () =>
            {
                try
                {
                    take.Cts.Cancel();
                    await take.Started.ConfigureAwait(false);
                    await take.Recorder.StopRecordingAsync().ConfigureAwait(false);
                }
                catch (Exception ex) { Logger.Debug("Spoken request discarded: {ErrorType}", ex.GetType().Name); }
                Release(take);
            });
        }
    }

    /// <summary>The app quits: turns the microphone off and deletes the last take's WAV, also one still being transcribed, within a bound.</summary>
    public void Dispose()
    {
        string? path;
        lock (_gate) path = _lastPath;
        if (path is null) return;
        var discarded = DiscardAsync();
        // A reader or a stop in progress holds the file for a moment; what outlasts the bound goes at the next start (ENH-50b).
        for (var deadline = Environment.TickCount64 + (long)QuitBound.TotalMilliseconds; Environment.TickCount64 < deadline; Thread.Sleep(20))
        {
            if (!discarded.IsCompleted) continue;
            if (!File.Exists(path)) return;
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes a take's WAV; one that is still held falls to the recordings folder's own clean-up.</summary>
    internal static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) { Logger.Warning("Spoken request recording not deleted: {ErrorType}", ex.GetType().Name); }
    }

    // The recorder first: it holds the WAV open until it is disposed (ENH-50b).
    private static void Release(Take take)
    {
        DisposeRecorder(take);
        Delete(take.Path);
    }

    private static void DisposeRecorder(Take take)
    {
        try { take.Recorder.Dispose(); }
        catch (Exception ex) { Logger.Warning("Spoken request recorder not disposed cleanly: {ErrorType}", ex.GetType().Name); }
    }
}

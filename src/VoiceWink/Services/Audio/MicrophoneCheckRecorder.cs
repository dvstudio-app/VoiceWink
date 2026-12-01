using NAudio.CoreAudioApi;
using NAudio.Wave;
using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Services.Audio;

/// <summary>What one microphone test ended with (AUD-50).</summary>
internal sealed record MicrophoneCheckOutcome(
    MicrophoneCheckResult Result,
    SystemAudioIdentity Identity,
    string? DeviceName,
    bool AccessDenied,
    string? EndpointId);

/// <summary>
/// Records one microphone test into memory and scores it (AUD-50); it shares nothing with the dictation recorder.
/// </summary>
public sealed class MicrophoneCheckRecorder
{
    private static ILogger Logger => Log.ForContext<MicrophoneCheckRecorder>();

    private static readonly TimeSpan ConstructBound = TimeSpan.FromSeconds(1);
    private const int MaxPcmBytes =
        MicrophoneCheckVerdict.MaxSeconds * CaptureFormatConverter.TargetSampleRate * 2;

    private readonly Func<CancellationToken, Task<ResolvedRecordingDevice>> _resolve;
    private readonly Func<MMDevice?, IWaveIn> _captureFactory;
    private readonly bool _antiAliasEnabled;
    private readonly Func<string?, string?> _nameOf;
    private readonly Func<SystemAudioIdentity> _readIdentity;
    private readonly Action<string?, string> _logEffects;

    /// <summary>Elapsed time after which a test ends whatever it heard.</summary>
    internal TimeSpan HardCap { get; init; } = TimeSpan.FromSeconds(MicrophoneCheckVerdict.MaxSeconds + 2);

    private readonly object _gate = new();
    private int _seq;
    private int _epoch;
    private Attempt? _current;

    /// <summary>Speech heard so far in the running test, in seconds; raised on the capture thread.</summary>
    internal event Action<double>? SpeechSecondsChanged;

    /// <summary>The test's outcome; raised once per test that was not cancelled, on a pool thread.</summary>
    internal event Action<MicrophoneCheckOutcome>? Completed;

    public MicrophoneCheckRecorder(RecordingDeviceSelectionService deviceSelection, AudioDeviceManager devices,
        SpeechCutTracker speechCuts)
        : this(
            deviceSelection.ResolveForRecordingAsync,
            device => device != null ? new GuardedWasapiCapture(device) : new GuardedWasapiCapture(),
            CaptureFilterFeature.IsEnabled,
            id => id is null ? null : devices.FindCachedName(id),
            MicrophoneCheckAdvice.ReadIdentity,
            (id, tag) => CaptureEffectsReader.Instance.LogAfterStart(id, tag))
    {
        _describeMicrophone = async () =>
            PickDeviceName(await devices.RefreshDevicesAsync().ConfigureAwait(false), deviceSelection.ReadSelection()?.Id);
        NoCutsFound = speechCuts.TestPassed;
    }

    /// <summary>AUD-51: called with the tested microphone's tag when a test finds no cut-outs.</summary>
    internal Action<string>? NoCutsFound { get; init; }

    private readonly Func<Task<string?>> _describeMicrophone = () => Task.FromResult<string?>(null);

    /// <summary>The name of the microphone a test would use now, or null when it is not known.</summary>
    internal async Task<string?> DescribeMicrophoneAsync()
    {
        try { return await _describeMicrophone().ConfigureAwait(false); }
        catch (Exception ex)
        {
            Logger.Debug("Microphone check: device name unavailable ({Error})", ex.GetType().Name);
            return null;
        }
    }

    /// <summary>The pinned microphone when it is present, else the one marked as the system default.</summary>
    internal static string? PickDeviceName(IReadOnlyList<AudioDeviceInfo> devices, string? pinnedId)
    {
        AudioDeviceInfo? pinned = null, fallback = null;
        foreach (var d in devices)
        {
            if (pinnedId != null && string.Equals(d.Id, pinnedId, StringComparison.Ordinal)) pinned = d;
            if (d.IsDefault) fallback ??= d;
        }
        var name = (pinned ?? fallback)?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    internal MicrophoneCheckRecorder(
        Func<CancellationToken, Task<ResolvedRecordingDevice>> resolve,
        Func<MMDevice?, IWaveIn> captureFactory,
        bool antiAliasEnabled,
        Func<string?, string?> nameOf,
        Func<SystemAudioIdentity> readIdentity,
        Action<string?, string> logEffects)
    {
        _resolve = resolve;
        _captureFactory = captureFactory;
        _antiAliasEnabled = antiAliasEnabled;
        _nameOf = nameOf;
        _readIdentity = readIdentity;
        _logEffects = logEffects;
    }

    private sealed class Attempt
    {
        internal required int Id;
        internal required int Epoch;
        internal IWaveIn? Capture;
        internal MMDevice? Device;
        internal string DeviceTag = CaptureDeviceTag.Unknown;
        internal string? EndpointId;
        internal readonly MemoryStream Pcm = new();
        internal readonly SpeechSecondsCounter Speech = new(CaptureFormatConverter.TargetSampleRate);
        internal int Finished;
        internal volatile bool UserStopped;
        // Set once StartRecording has returned or will never run; disposal waits for it.
        internal readonly TaskCompletionSource StartSettled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly CancellationTokenSource Clock = new();
    }

    internal bool IsRunning { get { lock (_gate) return _current != null; } }

    /// <summary>Starts a test; a running one is dropped without a result.</summary>
    internal async Task StartAsync()
    {
        Cancel();
        Attempt attempt;
        lock (_gate)
        {
            attempt = new Attempt { Id = ++_seq, Epoch = _epoch };
            _current = attempt;
        }

        try
        {
            var resolution = await _resolve(CancellationToken.None).ConfigureAwait(false);
            var device = resolution.Device;
            attempt.DeviceTag = resolution.DeviceTag;
            attempt.EndpointId = resolution.EndpointId;
            if (Volatile.Read(ref attempt.Finished) != 0)
            {
                DisposeDetached(null, device);
                return;
            }

            IWaveIn? capture;
            try
            {
                capture = await BoundedComCall.RunBoundedAsync(
                    () => _captureFactory(device), ConstructBound, "miccheck-NewWasapiCapture",
                    dependency: device).ConfigureAwait(false);
            }
            catch
            {
                device?.Dispose();
                throw;
            }
            // A timed-out construction hands the device to BoundedComCall's cleanup.
            if (capture == null)
                throw new AudioCaptureUnavailableException("Microphone check: capture construction timed out.");

            lock (_gate)
            {
                if (!ReferenceEquals(_current, attempt))
                {
                    DisposeDetached(capture, device);
                    return;
                }
                attempt.Capture = capture;
                attempt.Device = device;
            }

            var format = capture.WaveFormat;
            if (!CaptureFormatConverter.IsSupportedFormat(format))
                throw new AudioCaptureUnavailableException(
                    $"Microphone check: unsupported format {format.Encoding} {format.BitsPerSample}bit");

            var downsampler = _antiAliasEnabled
                ? new CaptureDownsampler(format.SampleRate, CaptureFormatConverter.TargetSampleRate)
                : null;
            capture.DataAvailable += (_, e) => OnData(attempt, format, downsampler, e);
            capture.RecordingStopped += (_, e) => OnStopped(attempt, e);
            BeforeStartRecordingForTests?.Invoke();
            if (Volatile.Read(ref attempt.Finished) != 0) return;
            capture.StartRecording();
            if (Volatile.Read(ref attempt.Finished) != 0) return;
            _logEffects(attempt.EndpointId, attempt.DeviceTag);
            // A stream that delivers nothing never reaches the byte cap, so the clock ends it.
            _ = Task.Delay(HardCap, attempt.Clock.Token).ContinueWith(
                t => { if (!t.IsCanceled) Finish(attempt, null); }, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Fail(attempt, ex);
        }
        finally
        {
            attempt.StartSettled.TrySetResult();
        }
    }

    /// <summary>Runs just before StartRecording; tests use it to cancel at that point.</summary>
    internal Action? BeforeStartRecordingForTests { get; init; }

    /// <summary>Ends the running test and scores what was recorded.</summary>
    internal void Stop()
    {
        Attempt? attempt;
        lock (_gate) attempt = _current;
        if (attempt == null) return;
        attempt.UserStopped = true;
        Finish(attempt, null);
    }

    /// <summary>Drops the running test without a result; safe on the UI thread.</summary>
    internal void Cancel()
    {
        Attempt? attempt;
        lock (_gate)
        {
            attempt = _current;
            _current = null;
            // A test that already finished may still be scoring; its result must not arrive after this.
            _epoch++;
        }
        if (attempt == null || Interlocked.Exchange(ref attempt.Finished, 1) != 0) return;
        _ = ReleaseAsync(attempt);
    }

    private void OnData(Attempt attempt, WaveFormat format, CaptureDownsampler? downsampler, WaveInEventArgs e)
    {
        if (Volatile.Read(ref attempt.Finished) != 0) return;
        var pcm = CaptureFormatConverter.ConvertToTarget(e.Buffer, e.BytesRecorded, format, downsampler);
        if (pcm.Length == 0) return;

        var room = MaxPcmBytes - (int)attempt.Pcm.Length;
        var take = Math.Min(room, pcm.Length) & ~1;
        if (take > 0)
        {
            attempt.Pcm.Write(pcm, 0, take);
            attempt.Speech.AddPcm16(pcm.AsSpan(0, take));
            SpeechSecondsChanged?.Invoke(attempt.Speech.SpeechSeconds);
        }

        if (attempt.Speech.SpeechSeconds >= MicrophoneCheckVerdict.RequiredSpeechSeconds || take < pcm.Length)
            Finish(attempt, null);
    }

    private void OnStopped(Attempt attempt, StoppedEventArgs e)
    {
        // A stop this recorder asked for has already claimed the attempt; anything else is a failure.
        if (Volatile.Read(ref attempt.Finished) != 0) return;
        Fail(attempt, e.Exception ?? new AudioCaptureUnavailableException("Microphone check: capture stopped by itself."));
    }

    private void Fail(Attempt attempt, Exception ex) => Finish(attempt, ex);

    private void Finish(Attempt attempt, Exception? failure)
    {
        if (Interlocked.Exchange(ref attempt.Finished, 1) != 0) return;
        lock (_gate)
        {
            if (ReferenceEquals(_current, attempt)) _current = null;
        }

        // Scored and released off the calling thread: this may be the capture thread, which Dispose joins.
        _ = Task.Run(async () =>
        {
            await ReleaseAsync(attempt).ConfigureAwait(false);
            MicrophoneCheckOutcome outcome;
            try
            {
                var identity = _readIdentity();
                var result = failure != null
                    ? MicrophoneCheckVerdict.Evaluate([], CaptureFormatConverter.TargetSampleRate)
                    : attempt.UserStopped && attempt.Pcm.Length == 0
                        // Stopped before the first buffer: nothing failed, nothing was heard yet.
                        ? new MicrophoneCheckResult(MicrophoneCheckKind.NotEnoughSpeech, 0, 0,
                            WavLevelAnalyzer.SilenceSentinelDbfs, 0, 0)
                        : MicrophoneCheckVerdict.Evaluate(
                            MicrophoneCheckVerdict.DecodePcm16(attempt.Pcm.GetBuffer().AsSpan(0, (int)attempt.Pcm.Length)),
                            CaptureFormatConverter.TargetSampleRate);
                outcome = new MicrophoneCheckOutcome(result, identity, _nameOf(attempt.EndpointId), IsAccessDenied(failure),
                    attempt.EndpointId);
                Logger.Information(
                    "Microphone check: verdict={Verdict} zeroCut={ZeroCut} zeroEdge={ZeroEdge} activeRms={ActiveRms:F1}dBFS speechSeconds={SpeechSeconds:F1} seconds={Seconds:F1} dev={DeviceTag} hint={Hint} maker={SystemMaker} model={SystemModel} error={Error}",
                    result.Kind, result.CutRuns, result.EdgeRuns, result.ActiveRmsDbfs, result.SpeechSeconds, result.Seconds,
                    attempt.DeviceTag, identity.IsLenovoWithElevoc ? "lenovo-elevoc" : "none",
                    identity.Maker, identity.Model, failure?.GetType().Name ?? "none");
            }
            catch (Exception ex)
            {
                Logger.Warning("Microphone check: scoring failed ({Error})", ex.GetType().Name);
                outcome = new MicrophoneCheckOutcome(
                    MicrophoneCheckVerdict.Evaluate([], CaptureFormatConverter.TargetSampleRate),
                    SystemAudioIdentity.None, null, false, null);
            }
            attempt.Pcm.SetLength(0);
            attempt.Pcm.Capacity = 0;
            bool current;
            lock (_gate) current = attempt.Epoch == _epoch;
            if (!current) return;
            if (outcome.Result.Kind == MicrophoneCheckKind.NoCutsFound && NoCutsFound is { } passed)
            {
                try { passed(attempt.DeviceTag); }
                catch (Exception ex) { Logger.Debug("Microphone check: pass not recorded ({Error})", ex.GetType().Name); }
            }
            Completed?.Invoke(outcome);
        });
    }

    internal static bool IsAccessDenied(Exception? ex) =>
        ex is UnauthorizedAccessException
        || ex?.HResult == StandingCapturePolicy.AccessDenied
        || ex?.InnerException?.HResult == StandingCapturePolicy.AccessDenied;

    // Waits for StartRecording to return, so a capture is never disposed while it is starting.
    private static async Task ReleaseAsync(Attempt attempt)
    {
        attempt.Clock.Cancel();
        await attempt.StartSettled.Task.ConfigureAwait(false);
        var capture = attempt.Capture;
        var device = attempt.Device;
        attempt.Capture = null;
        attempt.Device = null;
        await Task.Run(() => DisposeNow(capture, device)).ConfigureAwait(false);
    }

    private static void DisposeDetached(IWaveIn? capture, MMDevice? device)
    {
        if (capture == null && device == null) return;
        _ = Task.Run(() => DisposeNow(capture, device));
    }

    // The capture before its device: the capture borrows the device's native resources.
    private static void DisposeNow(IWaveIn? capture, MMDevice? device)
    {
        try { capture?.Dispose(); }
        catch (Exception ex) { Logger.Debug("Microphone check: capture dispose threw ({Error})", ex.GetType().Name); }
        try { device?.Dispose(); }
        catch (Exception ex) { Logger.Debug("Microphone check: device dispose threw ({Error})", ex.GetType().Name); }
    }
}

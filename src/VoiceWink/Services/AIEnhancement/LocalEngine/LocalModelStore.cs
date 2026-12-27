using Serilog;
using VoiceWink.Models;
using VoiceWink.Services.Transcription;

namespace VoiceWink.Services.AIEnhancement.LocalEngine;

/// <summary>What <see cref="LocalModelStore.DownloadAsync"/> did.</summary>
internal enum LocalModelDownloadOutcome
{
    Installed,
    /// <summary>An update or a data erasure holds the exclusive maintenance lease: nothing was
    /// started, no partial file exists.</summary>
    RefusedDuringMaintenance,
    UnknownModel,
}

/// <summary>
/// One running download, owned by the store rather than the row that started it: the Enhancement
/// page rebuilds its rows (the enhancement toggle, a prompt switch, navigating away and back), and
/// a rebuilt row must find the transfer again — show its progress, and still be able to cancel it.
/// </summary>
internal sealed class LocalModelDownloadAttempt
{
    private readonly CancellationTokenSource _cts = new();

    /// <summary><see cref="Environment.TickCount64"/> when the attempt started — the double-click
    /// guard's reference (a Cancel tap inside the double-click interval is the second half of the
    /// Download click).</summary>
    internal long StartedTicks { get; } = Environment.TickCount64;

    /// <summary>NET-16: installs a file the user picked instead of downloading.</summary>
    internal bool FromFile { get; init; }

    /// <summary>The last progress reported, 0..1.</summary>
    internal double Progress { get; private set; }

    /// <summary>Raised on the thread that started the download (the UI thread).</summary>
    internal event Action<double>? ProgressChanged;

    internal Task<LocalModelDownloadOutcome> Completion { get; set; } = Task.FromResult(LocalModelDownloadOutcome.UnknownModel);

    internal CancellationToken Token => _cts.Token;

    internal bool IsCancellationRequested => _cts.IsCancellationRequested;

    // Never disposed: a Cancel that races completion must not throw ObjectDisposedException, and
    // this source has no timer to release.
    internal void Cancel() => _cts.Cancel();

    internal void Report(double value)
    {
        Progress = value;
        ProgressChanged?.Invoke(value);
    }
}

/// <summary>
/// LAI-3: download, delete and installed-state of the <see cref="LocalModelCatalog"/> models, in
/// <c>%LOCALAPPDATA%\VoiceWink\Models\llm\</c>. A thin owner over a SECOND
/// <see cref="ModelDownloadManager"/> (its own root and catalog), so the download, SHA-256 and
/// exact-length verification, staging and atomic commit are the speech models' own protocol,
/// not a copy. Files come from the mirror, with a Hugging Face fallback where the catalog file's
/// upstream is there (LAI-31, <see cref="LocalModelEntry.ToDownloadDescriptor"/>).
/// <para>A download is refused while an update-apply or a GDPR erasure holds the exclusive
/// maintenance lease (the check <c>ModelManagementViewModel.DownloadModelAsync</c> makes for
/// speech models), and <see cref="IsDownloading"/> feeds the maintenance gate so neither can
/// start under a running download.</para>
/// </summary>
public sealed class LocalModelStore
{
    private static ILogger Logger => Log.ForContext<LocalModelStore>();

    /// <summary>The folder under the speech models root.</summary>
    internal const string FolderName = "llm";

    private readonly ModelDownloadManager _manager;
    private readonly Func<bool> _isExclusiveMaintenanceActive;
    private readonly Dictionary<string, TranscriptionModelInfo> _descriptors;
    private readonly Dictionary<string, LocalModelDownloadAttempt> _attempts = new(StringComparer.Ordinal);
    private readonly object _attemptsLock = new();

    internal LocalModelStore(IHttpClientFactory httpFactory, string root, Func<bool> isExclusiveMaintenanceActive)
        : this(root, isExclusiveMaintenanceActive,
               catalog => ModelDownloadManager.ForCatalog(httpFactory, root, catalog))
    {
    }

    /// <summary>Test seam: the manager factory (tests pass one built on the internal timing ctor).</summary>
    internal LocalModelStore(
        string root, Func<bool> isExclusiveMaintenanceActive,
        Func<IReadOnlyList<TranscriptionModelInfo>, ModelDownloadManager> managerFactory)
    {
        Root = root;
        _isExclusiveMaintenanceActive = isExclusiveMaintenanceActive;
        _descriptors = LocalModelCatalog.All.ToDictionary(e => e.Id, e => e.ToDownloadDescriptor(), StringComparer.Ordinal);
        _manager = managerFactory(_descriptors.Values.ToList());
    }

    internal string Root { get; }

    internal bool IsDownloading => _manager.IsDownloading;

    internal bool IsInstalled(string id)
        => _descriptors.TryGetValue(id, out var descriptor) && _manager.TryGetInstalledLocation(descriptor) is not null;

    /// <summary>The installed GGUF's path — what LAI-4 hands to <c>LlamaServerProcess</c> — or null.</summary>
    internal string? InstalledModelPath(string id)
    {
        var entry = LocalModelCatalog.Find(id);
        if (entry is null || !_descriptors.TryGetValue(id, out var descriptor))
        {
            return null;
        }
        return _manager.TryGetInstalledLocation(descriptor) is { } location
            ? Path.Combine(location.Path, entry.Model.FileName)
            : null;
    }

    /// <summary>The download running for <paramref name="id"/>, or null.</summary>
    internal LocalModelDownloadAttempt? ActiveDownload(string id)
    {
        lock (_attemptsLock)
        {
            return _attempts.TryGetValue(id, out var attempt) ? attempt : null;
        }
    }

    /// <summary>
    /// Starts a download of <paramref name="id"/>, or returns the one already running — a second
    /// start never queues a second transfer behind the first. Call it on the UI thread: progress is
    /// reported on the thread that started it. Failures are logged here, once, however many rows
    /// await <see cref="LocalModelDownloadAttempt.Completion"/>.
    /// </summary>
    internal LocalModelDownloadAttempt StartDownload(string id) => Start(id, pickedFile: null);

    /// <summary>NET-16: the same attempt, copying the file the user picked instead of downloading.</summary>
    internal LocalModelDownloadAttempt StartInstallFromFile(string id, string pickedFile) => Start(id, pickedFile);

    private LocalModelDownloadAttempt Start(string id, string? pickedFile)
    {
        LocalModelDownloadAttempt attempt;
        lock (_attemptsLock)
        {
            if (_attempts.TryGetValue(id, out var running))
            {
                return running;
            }
            attempt = new LocalModelDownloadAttempt { FromFile = pickedFile is not null };
            _attempts[id] = attempt;
        }
        // The Downloads card reads the download from here, whichever page started it, and its Cancel
        // is this attempt's.
        var relay = BackgroundDownloads.Instance.Begin(id, LocalModelCatalog.Find(id)?.DisplayName ?? id,
            _descriptors.TryGetValue(id, out var descriptor) ? descriptor.FileSizeBytes : null,
            cancel: attempt.Cancel, userStarted: true);
        var startedOn = SynchronizationContext.Current;
        // Reported when the Cancel is pressed, not when the download throws: a Cancel after the
        // manager's last token check (the bundle being committed) completes Installed without an
        // exception (Kimi diff r2). The attempt's source is never disposed, like this registration.
        _ = attempt.Token.Register(() => RaiseCancelled(id, startedOn));
        var progress = new Progress<double>(p =>
        {
            attempt.Report(p);
            relay.Report(p);
        });
        attempt.Completion = RunAttemptAsync(id, attempt, progress, relay, pickedFile);
        return attempt;
    }

    /// <summary>
    /// Raised when the user cancels a download, wherever the Cancel came from (the AI page, the
    /// Downloads card, setup's AI step) — on the thread that started it, like progress.
    /// <see cref="BuiltInModelAdoption"/> removes an AI switch stored ON that would otherwise fail
    /// (Codex diff r1: a custom-setup download has no Express job watching it).
    /// </summary>
    internal event Action<string>? DownloadCancelled;

    private async Task<LocalModelDownloadOutcome> RunAttemptAsync(
        string id, LocalModelDownloadAttempt attempt, IProgress<double> progress, IDisposable relay, string? pickedFile)
    {
        using var _ = relay;
        try
        {
            return await DownloadAsync(id, progress, attempt.Token, pickedFile).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested)
        {
            Logger.Information("Local model download cancelled: {LocalModelId}", id);
            throw;
        }
        catch (ModelFileRefusedException ex)
        {
            Logger.Warning("Local model install from file refused: {LocalModelId}: {Reason}", id, ex.Reason);
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Local model download failed: {LocalModelId}", id);
            throw;
        }
        finally
        {
            lock (_attemptsLock)
            {
                _attempts.Remove(id);
            }
        }
    }

    private void RaiseCancelled(string id, SynchronizationContext? startedOn)
    {
        if (DownloadCancelled is not { } cancelled)
            return;
        void Raise()
        {
            try
            {
                cancelled(id);
            }
            catch (Exception ex)
            {
                Logger.Warning("A download-cancelled subscriber threw: {ErrorType}", ex.GetType().Name);
            }
        }
        if (startedOn is null)
            Raise();
        else
            startedOn.Post(_ => Raise(), null);
    }

    internal async Task<LocalModelDownloadOutcome> DownloadAsync(string id, IProgress<double>? progress, CancellationToken ct, string? pickedFile = null)
    {
        if (!_descriptors.TryGetValue(id, out var descriptor))
        {
            return LocalModelDownloadOutcome.UnknownModel;
        }
        if (_isExclusiveMaintenanceActive())
        {
            Logger.Information("Local model download refused for {LocalModelId}: an update or data erasure is running", id);
            return LocalModelDownloadOutcome.RefusedDuringMaintenance;
        }
        if (pickedFile is null)
            await _manager.DownloadModelAsync(descriptor, progress, ct).ConfigureAwait(false);
        else
            await _manager.InstallFromFileAsync(descriptor, pickedFile, progress, ct).ConfigureAwait(false);
        Logger.Information("Local model installed: {LocalModelId}", id);
        return LocalModelDownloadOutcome.Installed;
    }

    /// <summary>NET-16: what the Install from file dialog lists; null for an id the catalog does not have.</summary>
    internal TranscriptionModelInfo? DescriptorFor(string id) => _descriptors.GetValueOrDefault(id);

    /// <summary>True when the model is gone afterwards (deleted, or was never there).</summary>
    internal bool Delete(string id)
    {
        if (!_descriptors.TryGetValue(id, out var descriptor))
        {
            return false;
        }
        var outcome = _manager.DeleteModel(descriptor);
        Logger.Information("Local model delete {LocalModelId}: {Outcome}", id, outcome);
        return outcome != ModelDeleteOutcome.FailedBeforeInvalidation;
    }
}

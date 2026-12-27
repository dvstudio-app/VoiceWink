using System.Diagnostics;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Transcription;

namespace VoiceWink.Services.AIEnhancement.LocalEngine;

/// <summary>
/// LAI-2: the resident llama-server — one child at a time, spawned behind
/// <see cref="LlamaSpawnGate"/>, health-checked on <c>GET /health</c>, killable by generation. A
/// SIBLING of <see cref="ParakeetServerProcess"/>, not a subclass: that manager carries install
/// identity, adapter pinning and warm-up coupling this engine has none of (llama.cpp prefers a
/// discrete GPU itself). What is shared is reused rather than re-typed — the Win32 launcher, the
/// storm bound and retire wait (<see cref="ParakeetServerPolicy"/>), the provenance rule. The
/// lifecycle rules are Parakeet's, each from one of its review rounds:
/// <list type="bullet">
/// <item>One never-disposed gate serialises every state change; a child whose kill is unconfirmed
/// parks in <c>_retiring</c> and no successor spawns until it is seen dead.</item>
/// <item>Every lease carries a generation; reuse mints a new one, so a stale caller's kill can
/// never reach a successor.</item>
/// <item>An involuntary exit is charged to the storm fuse the first time it is observed; an
/// expected stop (model switch, CPU request, kill, refusal) never is. Past
/// <see cref="ParakeetServerPolicy.MaxCrashesPerWindow"/> in the window the engine is unrunnable
/// until app restart.</item>
/// </list>
/// <para><b>CPU fallback:</b> an <c>Auto</c> child that exits before health, OR that dies after
/// health before any request succeeded (<see cref="NotifyServed"/>), is a driver-shaped death —
/// not charged, one CPU respawn, and Cpu is latched for the session. <see cref="RequestCpu"/> is the
/// non-blocking intent the GPU self-test's FAIL uses.</para>
/// <para><b>Thinking is a contract:</b> each call asks for a thinking state (off unless LAI-24's
/// switch is on); a child is reused only for the state it was launched with, and a child that states
/// another <c>thinking = 0|1</c> than the one asked for is retired and its model refused for that
/// state for the session.</para>
/// <para>Its app caller is <c>OnThisPcEngine</c>; <c>tools/llama-server-probe</c> drives it end to end.</para>
/// </summary>
internal sealed class LlamaServerProcess
{
    private static ILogger Logger => Log.ForContext<LlamaServerProcess>();

    /// <summary>Spawn → <c>/health</c> 200. Model load plus llama's load-time warm-up run, which is
    /// where the Vulkan shader compile lands (6–30 s measured on first use); a cold load from a
    /// slow disk on the laptop took up to 30 s through Ollama.</summary>
    internal static readonly TimeSpan DefaultHealthBudget = TimeSpan.FromSeconds(120);

    private readonly ILlamaServerLauncher _launcher;
    private readonly Func<Uri, CancellationToken, Task<bool>> _probe;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _healthBudget;
    private readonly Func<string, AuthenticodeSignature.Verdict>? _verifySignature;
    private readonly Func<string, LlamaSpawnGate.Verdict> _spawnGate;
    private readonly string _exePath;
    private readonly SemaphoreSlim _gate = new(1, 1); // never disposed, deliberately.
    private readonly List<DateTime> _involuntaryExitsUtc = [];

    private Resident? _resident;
    private ILlamaServerChild? _retiring;
    private int _generation;
    private bool _stormTripped;
    private LlamaLaunchMode _launchMode;
    private int _cpuRequested;
    /// <summary>Model identity + asked thinking state (<see cref="RefusalKey"/>) refused this session.</summary>
    private readonly HashSet<string> _thinkingRefusedModels = new(StringComparer.Ordinal);

    /// <summary>How long a healthy child gets to print its <c>thinking = 0|1</c> line when the drain
    /// has not delivered it yet (llama.cpp logs from a worker thread, so the line can trail
    /// <c>/health</c>). Past this the child is served on the command line's word.</summary>
    internal static readonly TimeSpan ThinkingLineWait = TimeSpan.FromSeconds(1);

    /// <summary>What an acquire hands out: where to send, the key to send, which generation a later
    /// kill may target, whether this child showed GPU evidence, and whether it thinks (LAI-24).</summary>
    internal readonly record struct LlamaLease(Uri BaseUri, string ApiKey, int Generation, bool OnGpu, bool Thinking = false);

    /// <summary>An acquire's result when the caller asked to be told about a busy graphics card:
    /// <see cref="Busy"/> = the child was stopped while loading because the card could not hold
    /// it (an expected stop: not charged, no CPU fallback, nothing latched).</summary>
    internal readonly record struct LlamaAcquire(LlamaLease? Lease, bool Busy);

    /// <summary>Asked once per Auto child, as soon as it has printed how much graphics memory it
    /// needs and which device it chose — before it loads the weights: (pid, projected MiB, device
    /// name) → true to stop the load because the card is busy.</summary>
    internal delegate bool LoadGuard(uint pid, int projectedMiB, string deviceName);

    /// <param name="payloadDirectory">The llama directory (<see cref="LlamaPayloadSet.DirectoryFor"/>).</param>
    /// <param name="payload">Whose pins the spawn gate checks that directory against; null = the
    /// x64 set. Production passes <see cref="LlamaServerPayload.Current"/> for both.</param>
    /// <param name="probe">One <c>GET /health</c>; true = 200. Injected so tests open no socket.</param>
    /// <param name="spawnGate">Test seam over <see cref="LlamaSpawnGate.Check"/>; production passes null.</param>
    internal LlamaServerProcess(
        string payloadDirectory,
        ILlamaServerLauncher launcher,
        Func<Uri, CancellationToken, Task<bool>> probe,
        LlamaLaunchMode initialLaunchMode = LlamaLaunchMode.Auto,
        Func<DateTime>? utcNow = null,
        TimeSpan? healthBudget = null,
        Func<string, AuthenticodeSignature.Verdict>? verifySignature = null,
        Func<string, LlamaSpawnGate.Verdict>? spawnGate = null,
        LlamaPayloadSet? payload = null)
    {
        var pins = payload ?? LlamaServerPayload.X64;
        _exePath = Path.Combine(payloadDirectory, LlamaServerPayload.ExeName);
        _launcher = launcher;
        _probe = probe;
        _launchMode = initialLaunchMode;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _healthBudget = healthBudget ?? DefaultHealthBudget;
        _verifySignature = verifySignature;
        _spawnGate = spawnGate ?? (dir => LlamaSpawnGate.Check(dir, pins, _verifySignature));
    }

    /// <summary>The production health probe: <c>GET /health</c> answers 200 once the model is
    /// loaded (503 while loading). It needs no key — the one route the server leaves open.</summary>
    internal static Func<Uri, CancellationToken, Task<bool>> HealthProbe(HttpClient http)
        => async (baseUri, ct) =>
        {
            try
            {
                using var response = await http.GetAsync(new Uri(baseUri, "health"), ct).ConfigureAwait(false);
                return response.StatusCode == global::System.Net.HttpStatusCode.OK;
            }
            catch (HttpRequestException)
            {
                return false; // not listening yet
            }
        };

    /// <summary>Advisory, lock-free: the fuse only ever goes false → true.</summary>
    internal bool IsStormTripped => _stormTripped;

    /// <summary>The mode the NEXT child spawns with; a pending CPU request already reads Cpu.</summary>
    internal LlamaLaunchMode LaunchMode
        => Volatile.Read(ref _cpuRequested) != 0 ? LlamaLaunchMode.Cpu : _launchMode;

    /// <summary>The mode one call runs in. The session's Cpu (the GPU toggle off, a failed GPU
    /// check, a GPU child that died) always wins; otherwise the caller's own choice for THIS call,
    /// else Auto. A per-call Cpu never latches anything: it is how one model runs on the processor
    /// because it measured faster there, while another model in the same session keeps the GPU.</summary>
    internal static LlamaLaunchMode EffectiveMode(LlamaLaunchMode sessionMode, LlamaLaunchMode? requested)
        => sessionMode == LlamaLaunchMode.Cpu ? LlamaLaunchMode.Cpu : requested ?? LlamaLaunchMode.Auto;

    internal int InvoluntaryExitCountForTest => _involuntaryExitsUtc.Count;

    /// <summary>Ask for CPU from the next spawn on — monotonic, non-blocking, never takes the gate
    /// (the self-test lands outside it). The next acquire retires a GPU-served child.</summary>
    internal void RequestCpu(string reason)
    {
        if (Interlocked.Exchange(ref _cpuRequested, 1) == 0)
        {
            Logger.Warning("llama-server: CPU requested for the rest of this session - {Reason}; the next acquire retires a GPU-served child",
                LogValueSanitizer.SingleLine(reason));
        }
    }

    /// <summary>The live child's lease for <paramref name="modelIdentity"/> without waiting — null
    /// when there is none, or when a gated acquire would not reuse it: exited, another model, a
    /// pending CPU request against a GPU child (a failed self-test must stop the fast path too),
    /// another thinking state than <paramref name="thinking"/>, or a child that reported a thinking
    /// state other than its own. A dictation arriving while a child is still loading must
    /// not wait on the gate. Like a gated reuse it MINTS a generation, so a stale holder's kill can
    /// never reach this caller's child; the resident is re-read after the mint, so a lease never
    /// pairs one child's address and key with a successor's generation.</summary>
    internal LlamaLease? TryGetReadyLease(string modelIdentity, LlamaLaunchMode? mode = null, bool thinking = false)
    {
        var resident = Volatile.Read(ref _resident);
        if (!IsServable(resident, modelIdentity, mode, thinking))
        {
            return null;
        }
        var generation = Interlocked.Increment(ref _generation);
        if (!ReferenceEquals(Volatile.Read(ref _resident), resident) || !IsServable(resident, modelIdentity, mode, thinking))
        {
            return null;
        }
        return resident!.LeaseFor(generation);
    }

    /// <summary>The reuse rule <see cref="TryAcquireAsync"/> applies under the gate, read lock-free.</summary>
    private bool IsServable(Resident? resident, string modelIdentity, LlamaLaunchMode? mode, bool thinking)
        => resident is not null
           && !resident.Child.HasExited
           && resident.Mode == EffectiveMode(LaunchMode, mode)
           && resident.Thinking == thinking
           && !resident.ReportsOtherThinking
           && string.Equals(resident.ModelIdentity, modelIdentity, StringComparison.Ordinal);

    /// <summary>The refused-set key: a model refused with thinking on still serves with it off.</summary>
    private static string RefusalKey(string modelIdentity, bool thinking) => modelIdentity + (thinking ? "|thinking" : "");

    /// <summary>The first request on this child succeeded: from now on its death is a crash, not
    /// a driver-shaped death that earns the CPU fallback.</summary>
    internal void NotifyServed(int generation)
    {
        var resident = Volatile.Read(ref _resident);
        if (resident is not null && generation >= resident.FirstGeneration && generation <= Volatile.Read(ref _generation))
        {
            resident.Served = true;
        }
    }

    /// <summary>The live child: the model it serves, whether it shows GPU evidence, and its device
    /// name; null when no child is running. Lock-free; a torn read can only refuse.</summary>
    internal (string ModelIdentity, bool OnGpu, string? DeviceName)? LiveChild()
    {
        var resident = Volatile.Read(ref _resident);
        if (resident is null || resident.Child.HasExited)
            return null;
        return (resident.ModelIdentity, resident.OnGpu, resident.Child.ObservedDevice?.Name);
    }

    /// <summary>The live child's device evidence for <paramref name="generation"/>, or null when that
    /// generation is not the live one. Lock-free; a torn read can only refuse.</summary>
    internal (string? DeviceToken, string? DeviceName)? ObservedFor(int generation)
    {
        var resident = Volatile.Read(ref _resident);
        if (resident is null || generation < resident.FirstGeneration
            || Volatile.Read(ref _generation) < generation || resident.Child.HasExited)
        {
            return null;
        }
        return resident.Child.ObservedDevice is { } device ? (device.Token, device.Name) : (null, null);
    }

    /// <summary>The live child's pid, the graphics memory it said it needs and its device name,
    /// for <paramref name="generation"/>; null when that generation is not the live one. Lock-free;
    /// a torn read can only refuse.</summary>
    internal (uint Pid, int? ProjectedMiB, string? DeviceName)? ObservedLoadFor(int generation)
    {
        var resident = Volatile.Read(ref _resident);
        if (resident is null || generation < resident.FirstGeneration
            || Volatile.Read(ref _generation) < generation || resident.Child.HasExited)
        {
            return null;
        }
        return (resident.Child.Pid, resident.Child.ObservedProjectedMiB, resident.Child.ObservedDevice?.Name);
    }

    /// <summary>
    /// A healthy resident server for <paramref name="modelPath"/>, or null when the engine cannot
    /// serve this call (payload refused, storm tripped, launch or health failure, a model refused
    /// for its thinking state). <paramref name="modelIdentity"/> binds the child to the model INSTALL, not its path:
    /// a re-download lands new bytes at the same path. Never throws for lifecycle reasons;
    /// cancellation propagates. <paramref name="requestedMode"/> is this call's own mode
    /// (<see cref="EffectiveMode"/>): it neither sets nor clears the session latch.
    /// <paramref name="thinking"/> is this call's thinking state (LAI-24); a resident in the other
    /// state is retired and replaced.
    /// </summary>
    internal async Task<LlamaLease?> TryAcquireAsync(
        string modelPath, string modelIdentity, CancellationToken ct, LlamaLaunchMode? requestedMode = null, bool thinking = false)
        => (await AcquireCoreAsync(modelPath, modelIdentity, ct, requestedMode, loadGuard: null, thinking: thinking).ConfigureAwait(false)).Lease;

    /// <summary>
    /// An Auto acquire for a GPU measurement: like <see cref="TryAcquireAsync"/>, except that a
    /// NEWLY spawned Auto child is shown to <paramref name="loadGuard"/> while it loads, and stopped
    /// when the guard says the graphics card is busy (<see cref="LlamaAcquire.Busy"/>). A reused
    /// child is not asked again: it already holds its memory.
    /// </summary>
    /// <para><paramref name="cpuFallback"/> false (the graphics-card re-try): an Auto child that
    /// dies before health is retired uncharged and the acquire returns nothing — no CPU respawn and
    /// no session latch, because a re-try must never move the OTHER models to the processor
    /// (self-review). The first-use check keeps the fallback, as before.</para>
    internal Task<LlamaAcquire> AcquireCheckingLoadAsync(
        string modelPath, string modelIdentity, LoadGuard loadGuard, CancellationToken ct, bool cpuFallback = true)
        => AcquireCoreAsync(modelPath, modelIdentity, ct, LlamaLaunchMode.Auto, loadGuard, cpuFallback);

    private async Task<LlamaAcquire> AcquireCoreAsync(
        string modelPath, string modelIdentity, CancellationToken ct, LlamaLaunchMode? requestedMode, LoadGuard? loadGuard,
        bool cpuFallback = true, bool thinking = false)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!TryClearRetiring())
            {
                Logger.Warning("llama-server: predecessor still exiting - not serving this call");
                return default;
            }

            if (Volatile.Read(ref _cpuRequested) != 0 && _launchMode != LlamaLaunchMode.Cpu)
            {
                _launchMode = LlamaLaunchMode.Cpu;
                Logger.Information("llama-server: CPU request consumed - launch mode is Cpu for the rest of this session");
            }

            if (_resident is { } current)
            {
                var reusable = !current.Child.HasExited
                    && current.Mode == EffectiveMode(_launchMode, requestedMode)
                    && string.Equals(current.ModelIdentity, modelIdentity, StringComparison.Ordinal)
                    && current.Thinking == thinking
                    && !current.ReportsOtherThinking;
                if (reusable)
                {
                    return new(current.LeaseFor(Interlocked.Increment(ref _generation)), false);
                }
                if (current.ReportsOtherThinking)
                {
                    // The line arrived after this child was published: refuse the model now, or
                    // every later call would reload it only to retire it again.
                    RefuseThinking(current.ModelIdentity, current.Thinking);
                }
                if (!RetireResident(current, current.ReportsOtherThinking ? "thinking state mismatch" : "not reusable"))
                {
                    return default;
                }
            }

            if (_thinkingRefusedModels.Contains(RefusalKey(modelIdentity, thinking)))
            {
                return default; // refused once this session with a logged reason; never respawned.
            }

            if (_stormTripped || !ParakeetServerPolicy.MayRespawn(_involuntaryExitsUtc, _utcNow()))
            {
                if (!_stormTripped)
                {
                    _stormTripped = true;
                    Logger.Error("llama-server: crash storm tripped ({Count} involuntary exits in {Window}) - the local engine is unrunnable until app restart",
                        _involuntaryExitsUtc.Count, ParakeetServerPolicy.StormWindow);
                }
                return default;
            }

            var payloadDir = Path.GetDirectoryName(_exePath)!;
            // Read AFTER the retirement above: a dead unserved Auto child latches the session to Cpu.
            var mode = EffectiveMode(_launchMode, requestedMode);
            var cpuRetried = false;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                // Per SPAWN, the CPU retry included: it can come up to a health budget after the
                // first check.
                // LAI-46: off the caller's thread, which can be the window's; the gate is held until it ends.
                var verdict = await Task.Run(() => _spawnGate(payloadDir)).ConfigureAwait(false);
                if (!verdict.Spawnable)
                {
                    // Not charged: nothing was spawned. Sanitized - the reason can carry a certificate
                    // subject, which is attacker-authored text on a planted file - and logged as
                    // {LocalException}, which the Sentry path redacts: the first refusal is a Sentry event,
                    // and {Reason} carried that subject into it (2026-10-17, the parakeet-server sites' fix).
                    // Error once per run and refusal kind, Warning after: a persistent refusal (an
                    // antivirus holding the files) would otherwise file one Sentry event per acquire.
                    // The kind is a fixed token, so it is the key and the one field Sentry can read.
                    var kind = verdict.RefusalKind ?? "refused";
                    Logger.Write(SessionErrorBudget.LevelFor("llama-spawn-refused:" + kind),
                        "llama-server: refusing to spawn ({RefusalKind}) - {LocalException}", kind, LogValueSanitizer.SingleLine(verdict.RefusalReason));
                    return default;
                }
                ct.ThrowIfCancellationRequested(); // LAI-46: a cancel during the check loads no model
                var apiKey = LlamaServerLaunch.NewApiKey();
                var child = _launcher.TryLaunch(_exePath, modelPath, apiKey, mode, thinking);
                if (child is null)
                {
                    Logger.Warning("llama-server: launch failed (job setup or process creation, launch mode {Mode})", mode);
                    return default;
                }

                var (outcome, busy) = await WaitForHealthAsync(child, ct,
                    mode == LlamaLaunchMode.Auto ? loadGuard : null).ConfigureAwait(false);
                if (busy)
                {
                    // An expected stop, like a model switch: not charged, no CPU fallback, nothing
                    // latched. The caller decides what a busy card means for this model.
                    Retire(child);
                    Logger.Information("llama-server: stopped loading on the graphics card - it is busy (pid {Pid})", child.Pid);
                    return new(null, true);
                }
                if (outcome is { } baseUri)
                {
                    var waited = Stopwatch.StartNew();
                    while (child.ObservedThinking is null && waited.Elapsed < ThinkingLineWait && !child.HasExited)
                    {
                        // Not the caller's token: a cancel here would leave a healthy child that is
                        // neither resident nor retiring - alive, unowned, holding the model file.
                        // The wait is bounded at ThinkingLineWait.
                        await Task.Delay(50, CancellationToken.None).ConfigureAwait(false);
                    }
                    if (child.ObservedThinking is { } reported && reported != thinking)
                    {
                        Retire(child);
                        RefuseThinking(modelIdentity, thinking);
                        return default;
                    }
                    if (mode == LlamaLaunchMode.Cpu && cpuRetried)
                    {
                        _launchMode = LlamaLaunchMode.Cpu;
                        Logger.Warning("llama-server: CPU retry healthy after the Auto (GPU) child died before health - latching CPU for this session");
                    }
                    var generation = Interlocked.Increment(ref _generation);
                    var resident = new Resident(child, baseUri, apiKey, modelIdentity, mode, generation, cpuFallback, thinking);
                    Volatile.Write(ref _resident, resident);
                    Logger.Information("llama-server: generation {Gen} healthy on port {Port} (pid {Pid}, launch mode {Mode}, gpu evidence {OnGpu}, thinking {Thinking})",
                        generation, baseUri.Port, child.Pid, mode, resident.OnGpu, thinking ? "on" : "off");
                    return new(resident.LeaseFor(generation), false);
                }

                var exitedOnItsOwn = child.HasExited;
                // TRN-79b: read before Retire, which disposes the handle the code is read through.
                var exit = NtStatusName.Describe(exitedOnItsOwn ? child.ExitCode : null);
                Retire(child);
                if (exitedOnItsOwn && mode == LlamaLaunchMode.Auto && !cpuRetried && !cpuFallback)
                {
                    Logger.Warning("llama-server: Auto (GPU) child exited before health (exit {ExitCode}) during a graphics-card re-try - no CPU fallback (not charged)",
                        exit);
                    return default;
                }
                if (exitedOnItsOwn && mode == LlamaLaunchMode.Auto && !cpuRetried)
                {
                    Logger.Warning("llama-server: Auto (GPU) child exited before health (exit {ExitCode}) - retrying once on CPU (not charged to the storm fuse)",
                        exit);
                    if (_retiring is not null)
                    {
                        Logger.Warning("llama-server: predecessor exit unconfirmed - CPU retry deferred to the next call");
                        return default;
                    }
                    mode = LlamaLaunchMode.Cpu;
                    cpuRetried = true;
                    continue;
                }
                if (exitedOnItsOwn)
                {
                    RecordInvoluntaryExit();
                }
                Logger.Warning("llama-server: not healthy within {Budget} (childExited={Exited}, exit {ExitCode}, launch mode {Mode})",
                    _healthBudget, exitedOnItsOwn, exit, mode);
                return default;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Kill the live child, but only if <paramref name="generation"/> is still the live
    /// one. An expected stop — charged only if the child had already died on its own. A bounded
    /// <paramref name="gateWait"/> that expires skips the kill: the holder is an acquire, which
    /// mints a newer generation anyway.</summary>
    internal async Task KillGenerationAsync(int generation, TimeSpan? gateWait = null)
    {
        if (gateWait is { } bound)
        {
            if (!await _gate.WaitAsync(bound).ConfigureAwait(false))
            {
                return;
            }
        }
        else
        {
            await _gate.WaitAsync().ConfigureAwait(false);
        }
        try
        {
            if (_resident is { } resident && Volatile.Read(ref _generation) == generation)
            {
                RetireResident(resident, "killed by generation");
                Logger.Information("llama-server: generation {Gen} killed", generation);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>A child is loaded right now (read without the gate - a hint; under the gate it is exact).</summary>
    internal bool HasResident => Volatile.Read(ref _resident) is not null;

    /// <summary>Mid-session retire (a model delete, the GPU toggle): confirm-or-park, bounded gate
    /// wait. False = could not retire inside the bound, or the kill is unconfirmed. With
    /// <paramref name="onlyModelIdentity"/>, a resident serving ANOTHER model is left alone.</summary>
    internal async Task<bool> TryRetireResidentAsync(TimeSpan gateWait, string? onlyModelIdentity = null, Func<bool>? onlyIf = null)
    {
        if (!await _gate.WaitAsync(gateWait).ConfigureAwait(false))
        {
            return false;
        }
        try
        {
            // Asked UNDER the gate: a caller that took a lease while this waited is seen here, so
            // an idle unload never kills a child a request has just been handed.
            if (onlyIf is not null && !onlyIf())
            {
                return false;
            }
            if (!TryClearRetiring())
            {
                return false;
            }
            return _resident is not { } resident
                   || (onlyModelIdentity is not null && !string.Equals(resident.ModelIdentity, onlyModelIdentity, StringComparison.Ordinal))
                   || RetireResident(resident, "retired");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>App exit: explicit kill with the same bounded gate wait as Parakeet's
    /// (<see cref="ParakeetServerPolicy.ShutdownGateWait"/>). On a miss the kill-on-close job
    /// terminates the child at process exit.</summary>
    internal async Task ShutdownAsync()
    {
        if (!await _gate.WaitAsync(ParakeetServerPolicy.ShutdownGateWait).ConfigureAwait(false))
        {
            Logger.Warning("llama-server: shutdown gate busy - skipping the explicit kill; the kill-on-close job terminates the child at process exit");
            return;
        }
        try
        {
            if (_resident is { } resident)
            {
                resident.Child.Kill();
                _ = resident.Child.WaitForExit(ParakeetServerPolicy.RetireWait);
                resident.Child.Dispose();
                Volatile.Write(ref _resident, null);
            }
            if (_retiring is { } retiring)
            {
                retiring.Dispose();
                _retiring = null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Poll until <c>/health</c> answers, the child dies, or the budget ends. Returns the
    /// base URI on health. The health budget is bounded in real time and each probe await is
    /// bounded too, so a probe that never answers cannot hold the gate. User cancellation retires
    /// the candidate and propagates. <paramref name="loadGuard"/>, when given, is asked once — as
    /// soon as the child has printed its graphics-memory projection and its device — and a true
    /// answer ends the wait as Busy.</summary>
    private async Task<(Uri? BaseUri, bool Busy)> WaitForHealthAsync(ILlamaServerChild child, CancellationToken ct, LoadGuard? loadGuard = null)
    {
        var spawnedUtc = _utcNow();
        Uri? baseUri = null;
        var guardAsked = loadGuard is null;
        using var health = CancellationTokenSource.CreateLinkedTokenSource(ct);
        health.CancelAfter(_healthBudget);
        try
        {
            while (_utcNow() - spawnedUtc <= _healthBudget)
            {
                health.Token.ThrowIfCancellationRequested();
                if (child.HasExited)
                {
                    return (null, false);
                }
                if (!guardAsked && child.ObservedProjectedMiB is { } projected && child.ObservedDevice is { } device)
                {
                    guardAsked = true;
                    bool busy;
                    try
                    {
                        busy = loadGuard!(child.Pid, projected, device.Name);
                    }
                    catch (Exception ex)
                    {
                        // A guard that cannot answer never stops a load: behave as before.
                        Logger.Debug("llama-server: the load guard failed ({ErrorType}) - loading as usual", ex.GetType().Name);
                        busy = false;
                    }
                    if (busy)
                    {
                        return (null, true);
                    }
                }
                if (baseUri is null && child.TryReadListeningPort() is { } port)
                {
                    baseUri = new Uri($"http://127.0.0.1:{port}/");
                }
                if (baseUri is not null)
                {
                    var probeTask = _probe(baseUri, health.Token);
                    bool healthy;
                    try
                    {
                        healthy = await probeTask.WaitAsync(health.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        _ = probeTask.ContinueWith(static t => _ = t.Exception, CancellationToken.None,
                            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                        throw;
                    }
                    if (healthy)
                    {
                        return (baseUri, false);
                    }
                }
                await Task.Delay(ParakeetServerPolicy.HealthPollInterval, health.Token).ConfigureAwait(false);
            }
            return (null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Retire(child);
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, false); // the budget fired during an await: a health failure, not a cancel.
        }
        catch (Exception ex)
        {
            // A throwing probe is a health failure; the child did not exit on its own.
            Logger.Warning(ex, "llama-server: health probe threw");
            return (null, false);
        }
    }

    /// <summary>Retire the resident. A child that died on its own is charged — unless it was an
    /// Auto child that never served a request, which is the driver-shaped death: not charged, and
    /// Cpu is latched so the next spawn uses it — except for a graphics-card re-try's child
    /// (<see cref="Resident.CpuFallback"/> false), which latches nothing. False when the kill is
    /// unconfirmed.</summary>
    private bool RetireResident(Resident resident, string why)
    {
        if (resident.Child.HasExited)
        {
            // TRN-79b: read before Retire, which disposes the handle the code is read through.
            var exit = NtStatusName.Describe(resident.Child.ExitCode);
            if (resident.Mode == LlamaLaunchMode.Auto && !resident.Served && _launchMode == LlamaLaunchMode.Auto)
            {
                if (resident.CpuFallback)
                {
                    _launchMode = LlamaLaunchMode.Cpu;
                    Logger.Warning("llama-server: the Auto (GPU) child died before serving a request (exit {ExitCode}) - latching CPU for this session (not charged to the storm fuse)",
                        exit);
                }
                else
                {
                    Logger.Warning("llama-server: the graphics-card re-try child died before serving a request (exit {ExitCode}) - no CPU latch (not charged)",
                        exit);
                }
            }
            else
            {
                Logger.Warning("llama-server: resident child exited on its own (exit {ExitCode})", exit);
                RecordInvoluntaryExit();
            }
        }
        Retire(resident.Child);
        Volatile.Write(ref _resident, null);
        Logger.Information("llama-server: resident child {Why}", why);
        return _retiring is null;
    }

    private bool TryClearRetiring()
    {
        if (_retiring is not { } retiring)
        {
            return true;
        }
        if (!retiring.HasExited)
        {
            return false;
        }
        retiring.Dispose();
        _retiring = null;
        return true;
    }

    /// <summary>Kill and CONFIRM; an unconfirmed exit parks the child in <c>_retiring</c>.</summary>
    private void Retire(ILlamaServerChild child)
    {
        child.Kill();
        if (child.WaitForExit(ParakeetServerPolicy.RetireWait))
        {
            child.Dispose();
            return;
        }
        Logger.Warning("llama-server: kill not confirmed within {Wait} - parking in retiring state", ParakeetServerPolicy.RetireWait);
        _retiring = child;
    }

    /// <summary>The model reported another thinking state than the one asked for: refused in that state for the session.</summary>
    private void RefuseThinking(string modelIdentity, bool asked)
    {
        _thinkingRefusedModels.Add(RefusalKey(modelIdentity, asked));
        Logger.Error("llama-server: the model reports thinking {Reported} although thinking {Asked} was asked for - refused in that state for this session",
            asked ? "off" : "on", asked ? "on" : "off");
    }

    private void RecordInvoluntaryExit()
    {
        var now = _utcNow();
        _involuntaryExitsUtc.Add(now);
        _involuntaryExitsUtc.RemoveAll(t => t <= now - ParakeetServerPolicy.StormWindow);
        Logger.Warning("llama-server: involuntary exit recorded ({Count} in window)", _involuntaryExitsUtc.Count);
    }

    /// <summary>The live child and what it was spawned for. <see cref="Served"/> is written by
    /// <see cref="NotifyServed"/> off the gate, hence volatile.</summary>
    private sealed class Resident(
        ILlamaServerChild child, Uri baseUri, string apiKey, string modelIdentity, LlamaLaunchMode mode, int firstGeneration, bool cpuFallback,
        bool thinking)
    {
        private volatile bool _served;

        public ILlamaServerChild Child { get; } = child;
        public string ModelIdentity { get; } = modelIdentity;
        public LlamaLaunchMode Mode { get; } = mode;
        public int FirstGeneration { get; } = firstGeneration;
        public bool CpuFallback { get; } = cpuFallback;
        public bool Thinking { get; } = thinking;
        public bool OnGpu => LlamaServerLogLine.IsGpuDevice(Child.ObservedDevice?.Token);

        /// <summary>The child printed a thinking state other than the one it was launched with.</summary>
        public bool ReportsOtherThinking => Child.ObservedThinking is { } reported && reported != Thinking;

        public bool Served
        {
            get => _served;
            set => _served = value;
        }

        public LlamaLease LeaseFor(int generation) => new(baseUri, apiKey, generation, OnGpu, Thinking);
    }
}

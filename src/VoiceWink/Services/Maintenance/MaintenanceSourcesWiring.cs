using System;
using Microsoft.Extensions.DependencyInjection;

namespace VoiceWink.Services.Maintenance;

/// <summary>
/// Registers every <see cref="IMaintenanceStatusSource"/> with the <see cref="IMaintenanceGate"/>, here so tests can run it without WinUI.
/// DI singletons are lazy: until <see cref="Resolve"/> runs, the gate sees no source and lets maintenance proceed.
/// </summary>
internal static class MaintenanceSourcesWiring
{
    /// <summary>
    /// Registers one singleton that binds all five sources to the gate when resolved; the probes read live state only when the gate checks.
    /// </summary>
    public static void Register(
        IServiceCollection services,
        Func<bool> audioTranscribeProbe,
        Func<bool> recorderProbe,
        Func<bool> modelDownloadProbe,
        Func<bool> pasteRestoreProbe,
        Func<bool> imageGenerationProbe)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(audioTranscribeProbe);
        ArgumentNullException.ThrowIfNull(recorderProbe);
        ArgumentNullException.ThrowIfNull(modelDownloadProbe);
        ArgumentNullException.ThrowIfNull(pasteRestoreProbe);
        ArgumentNullException.ThrowIfNull(imageGenerationProbe);

        // REL-47: the names reach the user in update, restart and erasure messages, in this order.
        services.AddSingleton(sp => new SourceRegistrations(
            sp.GetRequiredService<IMaintenanceGate>(),
            new("Audio file transcription", audioTranscribeProbe),
            new("Recording in progress", recorderProbe),
            new("Model download in progress", modelDownloadProbe),
            new("Clipboard restore pending", pasteRestoreProbe),
            new("Image generation in progress", imageGenerationProbe)));

        // Not a status SOURCE — a once-per-launch background pass, composed here because this is
        // the startup-composition seam for maintenance and routing it through the same place is
        // what keeps App.xaml.cs free of another provider lookup (AGENTS.md forbids new
        // App.Services usages; an earlier static Start(IServiceProvider) was refused at review as
        // the same violation relocated).
        //
        // The manager is passed as a FACTORY: its own registration creates the models directory, so
        // resolving it eagerly would move that failure onto the launch thread, outside the pass's
        // fail-soft handler.
        services.AddSingleton(sp => new StartupMaintenance(
            sp.GetRequiredService<IMaintenanceGate>(),
            () => sp.GetRequiredService<Transcription.ModelDownloadManager>()));
    }

    /// <summary>
    /// Registers every source with the <see cref="IMaintenanceGate"/>, without calling a probe.
    ///
    /// <para><b>Returns the <see cref="StartupMaintenance"/> handle</b> rather than starting it,
    /// so <c>App</c> can trigger the background pass off a call it ALREADY makes — no new
    /// <c>App.Services</c> lookup, which <c>AGENTS.md</c> forbids. Resolving and starting are kept
    /// separate because the pass takes a cleanup lease: starting it in here made this seam's own
    /// "all probes false ⇒ gate clean" assertions race it.</para>
    /// </summary>
    public static StartupMaintenance Resolve(IServiceProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);

        _ = provider.GetRequiredService<SourceRegistrations>();

        // Constructed, NOT started — see the summary. The caller decides when work begins.
        return provider.GetRequiredService<StartupMaintenance>();
    }

    private sealed class ProbeMaintenanceSource(string name, Func<bool> probe) : IMaintenanceStatusSource
    {
        public string Name => name;

        public bool IsBlocking(out string? detail)
        {
            detail = null;
            return probe();
        }
    }

    private sealed class SourceRegistrations(IMaintenanceGate gate, params ProbeMaintenanceSource[] sources) : IDisposable
    {
        private readonly IDisposable[] _handles = Array.ConvertAll(sources, source => gate.Register(source));

        public void Dispose() => Array.ForEach(_handles, handle => handle.Dispose());
    }
}

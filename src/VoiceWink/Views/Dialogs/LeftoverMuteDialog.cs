using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Audio;

namespace VoiceWink.Views.Dialogs;

/// <summary>AUD-61: asks at start whether to unmute an output an earlier run muted and never restored; plain ContentDialog, all in code.</summary>
internal sealed class LeftoverMuteDialog
{
    private static ILogger Logger => Log.ForContext<LeftoverMuteDialog>();

    private readonly SystemAudioMuteService _mute;

    public LeftoverMuteDialog(SystemAudioMuteService mute) => _mute = mute;

    /// <summary>Asks once per leftover mute; a held dialog slot, a quit or a failure keeps it saved for the next start. Never throws.</summary>
    /// <param name="openWindowAsync">Brings the main window on screen and returns its XamlRoot, or null.</param>
    internal async Task MaybeShowAsync(Func<bool> isQuitting, Func<Task<XamlRoot?>> openWindowAsync)
    {
        try
        {
            if (!_mute.HasLeftoverMutes)
                return;
            var ids = await Task.Run(_mute.FindLeftoverMutes);
            if (ids.Count == 0 || isQuitting())
                return;

            // Taken before the window opens, so a waiting What's new cannot open over the question.
            using var slot = DialogLease.MainWindow.TryAcquire("Leftover mute question");
            if (slot is null)
                return;
            var root = await openWindowAsync();
            if (root is null || isQuitting())
                return;

            // Close stays the default button: an Enter typed as the window opens must not open the speakers.
            var dialog = AppDialog.Create("Unmute your sound?",
                AppDialog.Body("VoiceWink was closed while your sound was muted."), "Keep muted", root);
            dialog.PrimaryButtonText = "Unmute";
            var unmute = await dialog.ShowAsync() == ContentDialogResult.Primary;
            // A quit closes the dialog without an answer.
            if (!unmute && isQuitting())
                return;

            Logger.Information("Leftover mute question answered: {Answer}", unmute ? "unmute" : "keep muted");
            await Task.Run(() => _mute.SettleLeftoverMutes(ids, unmute));
        }
        catch (Exception ex)
        {
            Logger.Warning("Leftover mute question failed ({ErrorType}); it is asked again at the next start", ex.GetType().Name);
        }
    }
}

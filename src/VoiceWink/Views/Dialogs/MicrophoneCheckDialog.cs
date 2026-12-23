using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Audio;

namespace VoiceWink.Views.Dialogs;

/// <summary>
/// AUD-50/51: the microphone test as a dialog, shared by Settings → Audio, the Home cut-out notice and the microphone-problem pills (AUD-64).
/// </summary>
public static class MicrophoneCheckDialog
{
    private static ILogger Logger => Log.ForContext(typeof(MicrophoneCheckDialog));

    /// <summary>Shows the test; never throws, and closes the panel on every path.</summary>
    /// <param name="onOpened">Runs once the dialog is on screen; never when another dialog holds the slot (AUD-64).</param>
    public static async Task OpenAsync(XamlRoot xamlRoot, Func<MicrophoneCheckRecorder> factory, Action? onOpened = null)
    {
        try
        {
            var panel = new Controls.MicrophoneCheckPanel(factory(), inDialog: true);
            var dialog = AppDialog.Create(MicrophoneCheckText.Title, panel, "Close", xamlRoot);
            // UI-37: Start, Stop and Test again run from the dialog's own main button, which never closes it.
            void SyncAction()
            {
                dialog.PrimaryButtonText = panel.ActionText;
                dialog.DefaultButton = panel.ActionIsMain ? ContentDialogButton.Primary : ContentDialogButton.Close;
                // AUD-57: WinUI paints the default button only while focus is on it or outside the button row, and a click on Stop leaves focus on the main button.
                if (!panel.ActionIsMain) AppDialog.FocusClose(dialog);
            }
            SyncAction();
            panel.ActionChanged += SyncAction;
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                panel.InvokeAction();
            };
            if (onOpened != null) dialog.Opened += (_, _) => onOpened();
            // Closing drops a running test before the dialog goes; disposal runs off this thread.
            dialog.Closing += (_, _) => panel.Close();
            try { await DialogLease.MainWindow.ShowAsync(dialog, "Microphone check"); }
            finally { panel.Close(); } // also when the slot was held and the dialog never opened
        }
        catch (Exception ex)
        {
            Logger.Warning("Microphone check dialog failed ({Error})", ex.GetType().Name);
        }
    }
}

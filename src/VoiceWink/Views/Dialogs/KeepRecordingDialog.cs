using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Views.Dialogs;

/// <summary>REL-68: two failed recordings and room for one: the dialog asks which stays.</summary>
internal sealed class KeepRecordingDialog : ContentDialog
{
    internal KeepRecordingDialog(KeepQuestion question)
    {
        Title = "Keep which recording?";
        PrimaryButtonText = $"Earlier ({Length(question.EarlierSeconds)})";
        SecondaryButtonText = $"Latest ({Length(question.LatestSeconds)})";
        CloseButtonText = AppDialog.CancelText;
        DefaultButton = ContentDialogButton.Close; // it opens unasked: a stray Enter must not delete the longer one
        AppDialog.SetBody(this, "The other one is deleted. Cancel keeps the longer one.");
        AppDialog.ApplyStandard(this);
    }

    /// <summary>Maps the dialog's result to a choice; null = cancelled, which keeps the longer one.</summary>
    internal static KeepChoice? ChoiceFor(ContentDialogResult result) => result switch
    {
        ContentDialogResult.Primary => KeepChoice.Earlier,
        ContentDialogResult.Secondary => KeepChoice.Latest,
        _ => null,
    };

    private static string Length(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
}

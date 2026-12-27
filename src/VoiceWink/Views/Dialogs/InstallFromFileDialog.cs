using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.Transcription;

namespace VoiceWink.Views.Dialogs;

/// <summary>NET-16: a model row's Install from file: where to get the files, then the file picker.</summary>
internal static class InstallFromFileDialog
{
    internal const string Title = "Install from file";

    private static ILogger Logger => Log.ForContext(typeof(InstallFromFileDialog));

    /// <summary>The picked file, or null when the user stopped; never throws.</summary>
    internal static async Task<string?> OpenAsync(XamlRoot xamlRoot, TranscriptionModelInfo model)
    {
        try
        {
            var dialog = AppDialog.Create(Title, content: null, AppDialog.CancelText, xamlRoot);
            var addresses = AppDialog.ScrollingText(dialog, AppDialog.Body(string.Join("\n", Addresses(model))), "Download addresses");
            AppDialog.SetContent(dialog, new StackPanel
            {
                Spacing = AppDialog.GroupSpacing,
                Children = { AppDialog.Body(Instruction(model)), addresses },
            });
            dialog.PrimaryButtonText = "Choose file";
            dialog.DefaultButton = ContentDialogButton.Primary;
            if (await DialogLease.MainWindow.ShowAsync(dialog, Title) != ContentDialogResult.Primary)
                return null;
            return await FilePickers.PickOpenFileAsync(Path.GetExtension(MainFileName(model)));
        }
        catch (Exception ex)
        {
            Logger.Warning("Install from file could not open: {ErrorType}", ex.GetType().Name);
            return null;
        }
    }

    internal static string Instruction(TranscriptionModelInfo model) => model.Files is { Count: > 1 }
        ? $"Download these files into one folder, then choose {MainFileName(model)}."
        : "Download this file, then choose it.";

    /// <summary>One address per file, the one to choose first.</summary>
    internal static IReadOnlyList<string> Addresses(TranscriptionModelInfo model) => model.Files is { } files
        ? [.. files.OrderByDescending(f => f.FileSizeBytes).Select(f => f.Url)]
        : [model.DownloadUrl!];

    internal static string MainFileName(TranscriptionModelInfo model) =>
        ModelDownloadManager.MainFileOf(model)?.RelativePath ?? Path.GetFileName(new Uri(model.DownloadUrl!).AbsolutePath);
}

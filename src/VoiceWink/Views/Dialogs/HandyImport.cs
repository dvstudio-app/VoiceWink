using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Dialogs;

/// <summary>DCT-17: the Dictionary page's "Import from Handy": finds Handy's file or asks for it, shows the new words, then adds them.</summary>
internal static class HandyImport
{
    private const string Failed = "Import failed";

    /// <summary>A Handy list is a few dozen words; the cap keeps a crafted file from freezing the dialog.</summary>
    internal const int MaxShown = 500;

    private static ILogger Logger => Log.ForContext(typeof(HandyImport));

    /// <summary>True once an import ran; every message goes through <paramref name="showInfo"/>, which is silent once the page is gone.</summary>
    internal static async Task<bool> RunAsync(Page page, DictionaryViewModel viewModel, Func<string, string, Task> showInfo)
    {
        try
        {
            var path = File.Exists(HandyWordList.DefaultPath) ? HandyWordList.DefaultPath : await AskForFileAsync(page);
            if (path is null) return false;

            var handy = await HandyWordList.ReadAsync(path);
            await viewModel.LoadAsync();
            var words = HandyWordList.NewWords(viewModel.VocabularyWords.Select(w => w.Word), handy);
            if (words.Count == 0)
            {
                await showInfo("No new words", "Handy's list has no words to add.");
                return false;
            }

            if (!page.IsLoaded || page.XamlRoot is not { } root) return false; // the root goes first when the page is left
            var preview = AppDialog.Confirm(PreviewTitle(words.Count), PreviewText(words), "Add", destructive: false, root);
            if (await DialogLease.MainWindow.ShowAsync(preview, "Handy import preview") != ContentDialogResult.Primary) return false;

            var result = await viewModel.ImportAsync(handy);
            await showInfo("Dictionary imported", BackupImportSummary.Describe(result, BackupParts.Dictionary));
            return true;
        }
        catch (BackupFileRefusedException ex)
        {
            Logger.Warning("Handy word list import refused: {Reason}", ex.Message);
            await showInfo(Failed, ex.Message);
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "Handy word list import");
            await showInfo(Failed, "The word list couldn't be imported.");
        }
        return false;
    }

    internal static string PreviewTitle(int count) => count == 1 ? "Add 1 word from Handy?" : $"Add {count} words from Handy?";

    internal static string PreviewText(IReadOnlyList<string> words)
        => string.Join("\n", words.Take(MaxShown)) + (words.Count > MaxShown ? $"\n…and {words.Count - MaxShown} more" : "");

    private static async Task<string?> AskForFileAsync(Page page)
    {
        if (page.XamlRoot is not { } root) return null;
        var ask = AppDialog.Confirm("Handy's word list wasn't found",
            "If you use portable Handy, choose settings_store.json in its Data folder.", "Choose file", destructive: false, root);
        return await DialogLease.MainWindow.ShowAsync(ask, "Handy file question") == ContentDialogResult.Primary && page.XamlRoot is not null
            ? await FilePickers.PickOpenFileAsync(".json")
            : null;
    }
}

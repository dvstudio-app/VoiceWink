using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;

namespace VoiceWink.Views.Dialogs;

/// <summary>LIC-54: the address of a link Windows refused to open, selectable and with a Copy link button.</summary>
internal static class BlockedLinkDialog
{
    internal const string TitleText = "Couldn't open your browser";

    private static ILogger Logger => Log.ForContext(typeof(BlockedLinkDialog));

    // The address of the one dialog waiting or open, null when there is none; UI thread only.
    private static string? _address;
    private static Action? _addressChanged;

    /// <summary>Opens <paramref name="url"/>; when Windows refuses, brings the window forward and shows the address there.</summary>
    internal static async Task OpenLinkAsync(string url, Func<Task<XamlRoot?>> bringWindowForward, Func<string, Task<bool>> copy)
    {
        if (!await ShellLink.TryOpenAsync(url))
            await ShowAddressAsync(await bringWindowForward(), url, copy);
    }

    /// <summary>Shows the address; never throws, since the callers are click handlers.</summary>
    internal static async Task ShowAddressAsync(XamlRoot? xamlRoot, string url, Func<string, Task<bool>> copy)
    {
        if (xamlRoot is null) return;
        // Waits for an open dialog to close: a dropped one would leave the click without an effect again.
        await OneAtATimeAsync(url, () => DialogLease.MainWindow.ShowAsync(Build(xamlRoot, url, copy), TitleText, wait: true));
    }

    /// <summary>Runs <paramref name="show"/>, or hands <paramref name="url"/> to the dialog already waiting or open.</summary>
    internal static async Task OneAtATimeAsync(string url, Func<Task> show)
    {
        var exists = _address is not null;
        _address = url;
        if (exists)
        {
            _addressChanged?.Invoke();
            return;
        }
        try
        {
            await show();
        }
        catch (Exception ex)
        {
            Logger.Warning("Could not show the blocked link dialog ({Error})", ex.GetType().Name);
        }
        finally
        {
            _address = null;
            _addressChanged = null;
        }
    }

    private static ContentDialog Build(XamlRoot xamlRoot, string url, Func<string, Task<bool>> copy)
    {
        var address = new TextBox { Text = url, IsReadOnly = true, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(address, "Web address");
        // Reached by Tab, Ctrl+C then copies the whole address.
        address.GotFocus += (_, _) => address.SelectAll();

        var status = AppDialog.Body("");
        status.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var dialog = AppDialog.Create(TitleText,
            new StackPanel { Spacing = AppDialog.GroupSpacing, Children = { address, status } }, AppDialog.CloseText, xamlRoot);
        dialog.PrimaryButtonText = FeedbackLinks.CopyLinkText;
        dialog.DefaultButton = ContentDialogButton.Primary;
        _addressChanged = () =>
        {
            address.Text = _address!;
            status.Visibility = Visibility.Collapsed;
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            var copied = false;
            // An exception escaping a click handler ends the app.
            try { copied = await copy(address.Text); }
            catch (Exception ex) { Logger.Warning("Copying a blocked link failed ({Error})", ex.GetType().Name); }
            status.Text = copied ? FeedbackLinks.ShareLinkCopied : FeedbackLinks.ShareLinkCopyFailure;
            status.Foreground = AppTheme.Brush(copied ? AppTheme.TextSecondary : AppTheme.WarningText);
            status.Visibility = Visibility.Visible;
            AppDialog.AnnounceLiveRegion(status);
        };
        return dialog;
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.Http;

namespace VoiceWink.Views.Dialogs;

/// <summary>NET-16: Settings' Check connection: one line per address, and a copy of the list for an IT team.</summary>
internal static class ConnectionCheckDialog
{
    internal const string Title = "Check connection";
    private const string CopyText = "Copy list";

    private static ILogger Logger => Log.ForContext(typeof(ConnectionCheckDialog));

    /// <summary>Shows the check; never throws, and closing the dialog stops it.</summary>
    internal static async Task OpenAsync(XamlRoot xamlRoot, ConnectionCheck check, Func<string, Task<bool>> copy)
    {
        var cts = new CancellationTokenSource();
        try
        {
            var targets = check.Targets();
            var results = targets.Where(t => !t.Tested).ToDictionary(t => t, _ => ConnectionResult.NotTested);
            var lines = new Dictionary<ConnectionTarget, TextBlock>();

            var summary = AppDialog.Body(ConnectionCheck.Label(null));
            AutomationProperties.SetLiveSetting(summary, AutomationLiveSetting.Polite);
            var list = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
            list.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            list.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            foreach (var target in targets)
            {
                var address = AppDialog.Body(target.Address);
                var result = lines[target] = AppDialog.Body("");
                ShowResult(result, target.Tested ? null : ConnectionResult.NotTested);
                Grid.SetRow(address, list.RowDefinitions.Count);
                Grid.SetRow(result, list.RowDefinitions.Count);
                Grid.SetColumn(result, 1);
                list.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                list.Children.Add(address);
                list.Children.Add(result);
            }

            var content = new StackPanel { Spacing = AppDialog.GroupSpacing, Children = { summary, list } };
            var dialog = AppDialog.Create(Title, content, AppDialog.CloseText, xamlRoot);
            dialog.PrimaryButtonText = CopyText;
            dialog.IsPrimaryButtonEnabled = false;
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true;
                var copied = await copy(ConnectionCheck.CopyText(targets.Select(t => (t, results[t]))));
                dialog.PrimaryButtonText = copied ? "Copied" : "Couldn't copy";
            };
            // Not before it is on screen: when another dialog holds the slot, nothing is sent.
            dialog.Opened += async (_, _) =>
            {
                try
                {
                    await check.RunAsync(targets, (target, result) => dialog.DispatcherQueue.TryEnqueue(() =>
                    {
                        if (cts.IsCancellationRequested) return; // Closed before this result arrived.
                        results[target] = result;
                        ShowResult(lines[target], result);
                        if (results.Count < targets.Count) return;
                        summary.Text = ConnectionCheck.Summary(results.Values);
                        AppDialog.AnnounceLiveRegion(summary);
                        dialog.IsPrimaryButtonEnabled = true;
                    }), cts.Token);
                }
                catch (OperationCanceledException)
                {
                    // The dialog was closed.
                }
                catch (Exception ex)
                {
                    Logger.Warning("Connection check stopped ({Error})", ex.GetType().Name);
                }
            };
            dialog.Closing += (_, _) => cts.Cancel();
            await DialogLease.MainWindow.ShowAsync(dialog, Title);
        }
        catch (Exception ex)
        {
            Logger.Warning("Connection check dialog failed ({Error})", ex.GetType().Name);
        }
    }

    private static void ShowResult(TextBlock line, ConnectionResult? result)
    {
        line.Text = ConnectionCheck.Label(result);
        line.Foreground = AppTheme.Brush(result switch
        {
            ConnectionResult.Reachable => AppTheme.AccentGreenText,
            ConnectionResult.MayBeBlocked or ConnectionResult.NoAnswer => AppTheme.WarningText,
            _ => AppTheme.SubtleText,
        });
    }
}

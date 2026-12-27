using System.Collections.Specialized;
using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VoiceWink.Controls;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Entities;
using VoiceWink.Models.Enums;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;
using VoiceWink.Services.TextProcessing;
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Transcription history page.
/// Dark polished theme with search, card-based list, and detail panel.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class HistoryPage : Page
{
    private static ILogger Logger => Log.ForContext<HistoryPage>();

    private readonly HistoryViewModel _viewModel;
    private readonly TranscriptionHistoryService _historyService;
    private readonly ClipboardService _clipboard;
    private readonly AIEnhancementService _enhancement;
    private readonly MainViewModel _mainViewModel;
    private readonly DictionaryViewModel _dictionary;
    private readonly PropertyChangedEventHandler _vmPropertyChanged;
    private readonly NotifyCollectionChangedEventHandler _transcriptionsCollectionChanged;
    private StackPanel? _listPanel;
    private TextBlock? _detailText;
    private TextBlock? _detailMeta;
    private TextBlock? _countText;
    private TextBlock? _originalLabel;
    private TextBlock? _originalText;
    // DCT-13: the texts on screen and the last selection in them, kept because a click elsewhere may drop it.
    private DictationText? _shownDictation;
    private string? _selectedText;
    private Button? _correctBtn;
    private Border? _enhancedBadge;
    private Microsoft.UI.Xaml.Controls.Image? _detailImage;
    private StackPanel? _imageButtons;
    private TextBlock? _detailImageNote; // HIS-1: missing/undisplayable-image note in the preview slot; ENH-53: numbers to check
    // HIS-1: fences async BitmapImage ImageOpened/ImageFailed callbacks — bumped on
    // every detail refresh so a stale selection's decode can't paint the current one.
    private int _detailImageLoadGeneration;
    private TextBlock? _detailPlaceholder;
    private TextBox? _searchBox;
    private CancellationTokenSource? _searchDebounce;
    private int? _selectedId;
    private readonly Dictionary<int, Border> _rowBorders = new();
    // HIS-7: the list's ScrollViewer, kept so an external refresh can restore the viewport.
    // Held as a field rather than looked up through the visual tree so the restore cannot
    // silently no-op if the card wrapper's shape ever changes.
    private ScrollViewer? _listScroll;

    // HIS-7: the id of the row currently at the TOP of the rendered list. Held as a FIELD, and
    // that is load-bearing rather than incidental: OnHistoryChanged awaits _viewModel.RefreshAsync()
    // BEFORE calling RefreshList, and RefreshAsync mutates the same ObservableCollection in place.
    // Reading the "previous" top row out of _viewModel.Transcriptions inside RefreshList therefore
    // reads the NEW top row -- searching a list for its own element 0, which returns 0 every time
    // and makes the whole shift compensation dead code. The field is written at the END of a render,
    // so it always describes what was actually on screen when the next refresh begins.
    private int? _firstRenderedId;
    private int _renderedCount;
    private ((int Row, double Into) Place, double Offset)? _keptPlace; // HIS-8: the list's place at the last layout switch, and the offset it got
    private bool _sideBySide; // HIS-8: the layout on screen, which is not the chosen one while the page is too narrow
    private FrameworkElement? _loadMoreFooter;
    // Reference-COUNTED (F26): overlapping bulk rebuilds (every reload goes through
    // WithCollectionRefreshSuppressedAsync) each open a suppression window across an await;
    // a plain bool let the first-completing flow clear it while another was still mid-rebuild,
    // leaking its adds through as spurious RefreshList calls. The per-item CollectionChanged
    // refresh is suppressed while ANY window is open — only the last to close re-enables it.
    // Every site is UI-thread-only, so a plain int is race-free.
    private int _suppressCollectionRefreshDepth;
    private bool SuppressCollectionRefresh => _suppressCollectionRefreshDepth > 0;

    /// <summary>Run a ViewModel load that rewrites <c>Transcriptions</c>; the caller then
    /// renders once. Unsuppressed, every Clear and Add of the reload queues its own full
    /// <c>RefreshList</c>: the filter pills did, about 50 list rebuilds per click.</summary>
    private async Task WithCollectionRefreshSuppressedAsync(Func<Task> load)
    {
        _suppressCollectionRefreshDepth++;
        try
        {
            await load();
        }
        finally
        {
            if (_suppressCollectionRefreshDepth > 0) _suppressCollectionRefreshDepth--;
        }
    }
    // Bumped by RefreshList() (search / filter / external refresh rebuild the list from
    // scratch). RenderMoreAsync captures it and bails after an await if it changed, so a
    // mid-load rebuild can't be clobbered by a stale render loop resuming against new state.
    private int _renderGeneration;
    private bool IsSearchActive => _viewModel.IsSearchActive;
    private bool _isLoadingMore;
    private enum FilterMode { All, Text, Images }
    private FilterMode _filterMode = FilterMode.All;
    private static bool? TypeFilterOf(FilterMode mode) => mode switch
    {
        FilterMode.Text => false,
        FilterMode.Images => true,
        _ => null
    };

    public HistoryPage(DictionaryViewModel dictionary)
    {
        _dictionary = dictionary;
        RequestedTheme = AppTheme.ElementTheme;
        _viewModel = App.Services.GetRequiredService<HistoryViewModel>();
        _historyService = App.Services.GetRequiredService<TranscriptionHistoryService>();
        _clipboard = App.Services.GetRequiredService<ClipboardService>();
        _enhancement = App.Services.GetRequiredService<AIEnhancementService>();
        _mainViewModel = App.Services.GetRequiredService<MainViewModel>();
        BuildUI();

        _vmPropertyChanged = (_, e) =>
        {
            if (e.PropertyName == nameof(HistoryViewModel.SelectedTranscription))
                this.EnqueueWhileLoaded(Detach, RefreshDetail);
            else if (e.PropertyName == nameof(HistoryViewModel.TotalCount))
                this.EnqueueWhileLoaded(Detach, UpdateCountText);
        };

        _transcriptionsCollectionChanged = (_, args) =>
        {
            if (args.Action == NotifyCollectionChangedAction.Remove && args.OldItems?.Count == 1)
            {
                var removed = (TranscriptionRecord)args.OldItems[0]!;
                this.EnqueueWhileLoaded(Detach, () =>
                {
                    var removedFocus = FocusState.Unfocused;
                    if (_rowBorders.Remove(removed.Id, out var border))
                    {
                        removedFocus = FocusWithin(border);
                        _listPanel?.Children.Remove(border);
                        _renderedCount = Math.Max(0, _renderedCount - 1);
                    }
                    ShowSelectionAfterRemove(removedFocus);
                    RefreshDetail();
                });
            }
            else if (!SuppressCollectionRefresh)
            {
                // Lambda, not a method group: RefreshList now takes an optional parameter, which
                // no longer converts to Action. Deliberately NOT preserving the
                // viewport here -- this is the fallback for an UNSUPPRESSED bulk collection
                // change, i.e. one whose shape this page did not drive and cannot reason about.
                // The new-transcription path the owner reported runs through OnHistoryChanged,
                // which does preserve.
                this.EnqueueWhileLoaded(Detach, () => RefreshList());
            }
        };

        // Subscribe in Loaded / unsubscribe in Unloaded so page caching works correctly
        Loaded += OnLoaded;
        this.Unloaded += OnUnloaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        Detach(); // a missed Unloaded would otherwise subscribe twice
        _viewModel.PropertyChanged += _vmPropertyChanged;
        _viewModel.Transcriptions.CollectionChanged += _transcriptionsCollectionChanged;
        _historyService.HistoryChanged += OnHistoryChanged;
        try
        {
            // Sync search state from the (possibly cached) TextBox before loading
            _viewModel.SearchQuery = _searchBox?.Text ?? string.Empty;
            // The singleton ViewModel may hold another page instance's filter; this page's pills decide.
            await WithCollectionRefreshSuppressedAsync(() => _viewModel.SetTypeFilterAsync(TypeFilterOf(_filterMode)));
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Failed to load history data");
        }
        RefreshList();
        UpdateCountText();
        RefreshDetail(); // the selection may have changed while detached (HIS-30)
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();

    private void Detach()
    {
        _searchDebounce?.Cancel();
        _viewModel.PropertyChanged -= _vmPropertyChanged;
        _viewModel.Transcriptions.CollectionChanged -= _transcriptionsCollectionChanged;
        _historyService.HistoryChanged -= OnHistoryChanged;
    }

    /// <summary>
    /// Defense-in-depth (F25): a persisted <c>ImageFilePath</c> is a free-form DB string that
    /// could be corrupt or imported from another machine. Before the preview/open/copy actions
    /// act on it, verify it through the KERNEL-RESOLVED containment gate (the same one the
    /// ENH-6 upload uses — lexical containment alone can be escaped via a junction planted
    /// inside Images\) and act on the returned verified physical path, so a bad row can never
    /// make History read, render, or shell-launch a file outside the app's own data.
    /// </summary>
    private static bool TryResolveHistoryImagePath(string? persisted, out string safePath)
        => ReferenceImagePolicy.TryGetVerifiedAppImagePath(persisted, AppPaths.ImagesDir, out safePath);

    /// <summary>
    /// ENH-6f: decode a row's encoded reference value into AppReferences selections
    /// for the Regenerate context (null when the row has none — RedoContext's
    /// null-≡-empty convention).
    /// </summary>
    private static IReadOnlyList<ReferenceImageSelection>? DecodeRowReferences(string? encoded)
    {
        var paths = ReferencePathList.Decode(encoded);
        if (paths.Count == 0)
            return null;
        return paths.Select(p => new ReferenceImageSelection(p, ReferenceImageOrigin.AppReferences)).ToArray();
    }

    private void OnHistoryChanged()
    {
        this.EnqueueWhileLoaded(Detach, async () =>
        {
            try
            {
                await WithCollectionRefreshSuppressedAsync(_viewModel.RefreshAsync);

                RefreshList(preserveViewport: true); // HIS-7
                UpdateCountText();
                RefreshDetail();
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to refresh history after external change");
            }
        });
    }

    private async Task ExportCsvAsync()
    {
        string? savePath = null;
        try
        {
            savePath = await FilePickers.PickSaveFileAsync($"voicewink-history-{DateTime.Now:yyyyMMdd}", "CSV files", ".csv");
            if (savePath is null) return; // user cancelled

            await FilePickers.SavePickedAsync(savePath, async () =>
            {
                var csvContent = _filterMode switch
                {
                    FilterMode.Text => await _viewModel.ExportCsvFilteredAsync(imagesOnly: false),
                    FilterMode.Images => await _viewModel.ExportCsvFilteredAsync(imagesOnly: true),
                    _ => await _viewModel.ExportCsvContentAsync()
                };

                await Task.Run(() => global::System.IO.File.WriteAllText(
                    savePath, csvContent, new global::System.Text.UTF8Encoding(true)));
            });

            await AppTheme.ShowMessageAsync(this.XamlRoot, "History exported", $"Saved to {savePath}");
        }
        catch (UnauthorizedAccessException ex) when (savePath is not null) // likely Controlled Folder Access
        {
            UserFileFailureLog.Error(Logger, ex, "CSV export");
            // UI-37: the old text named the developer host (dotnet.exe), which installed users do not have.
            await AppTheme.ShowMessageAsync(this.XamlRoot, "Export blocked",
                "Windows' Controlled folder access blocked saving to this folder. Save to another folder, such as " +
                "Downloads, or allow VoiceWink in Windows Security → Ransomware protection.");
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "CSV export"); // REL-56: the user-chosen path stays out of Sentry
            // The cause is in the log; a raw system message can name local paths and means little to a user.
            await AppTheme.ShowMessageAsync(this.XamlRoot, "Export failed", "History couldn't be saved to that file.");
        }
    }

    private void BuildUI()
    {
        // ── Page header ──────────────────────────────────────────────
        var header = AppTheme.CreatePageHeader("History");

        // ── How long entries stay, with a link to auto-delete (HIS-27) ──
        var settings = App.Services.GetRequiredService<SettingsService>();
        var keptLine = new TextBlock
        {
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        };
        keptLine.Inlines.Add(new Run { Text = FileTranscript.HistoryKeptLine(FileTranscript.RetentionMinutes(settings)) + "   " });
        var autoDeleteLink = new Hyperlink
        {
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            UnderlineStyle = UnderlineStyle.None,
        };
        autoDeleteLink.Inlines.Add(new Run { Text = "Auto-delete settings" });
        autoDeleteLink.Click += (_, _) => App.MainWindowInstance?.NavigateToHistoryCleanup();
        keptLine.Inlines.Add(autoDeleteLink);
        header.Children.Add(keptLine);

        // ── Enable history toggle ──────────────────────────────────────
        var enableToggle = AppTheme.CreateToggleSetting(
            "Enable History",
            "When off, new transcriptions and images aren't saved. The app's logs are still kept.",
            settings.GetBool(AppDefaults.IsHistoryEnabled, true),
            isOn => settings.SetBool(AppDefaults.IsHistoryEnabled, isOn));

        _countText = new TextBlock
        {
            Text = "0 transcriptions",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center
        };

        // ── Search box (card-styled) ─────────────────────────────────
        _searchBox = new TextBox
        {
            PlaceholderText = "Search transcriptions...",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 14,
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(AppTheme.CardCornerRadius)
        };
        _searchBox.TextChanged += (s, e) =>
        {
            _searchDebounce?.Cancel();
            _searchDebounce?.Dispose();
            _searchDebounce = new CancellationTokenSource();
            var token = _searchDebounce.Token;
            _ = DebounceSearchAsync(_searchBox.Text, token);
        };

        var searchWrapper = new Border
        {
            Child = _searchBox
        };

        // ── Toolbar ──────────────────────────────────────────────────
        var exportBtn = AppTheme.CreateSecondaryButton("Export CSV", async (s, e) => await ExportCsvAsync());

        var deleteAllBtn = AppTheme.CreateDangerButton("Delete all", async (s, e) =>
        {
            try
            {
                var filterLabel = _filterMode switch
                {
                    FilterMode.Text => "text transcriptions",
                    FilterMode.Images => "image generations",
                    _ => "transcription history"
                };

                var dialog = AppDialog.Confirm($"Delete all {filterLabel}?", "This can't be undone.",
                    "Delete all", destructive: true, this.XamlRoot);

                // UI-5d: the slot is held through the delete, so a redo picker waiting behind this confirm is cancelled before it can open.
                using var slot = DialogLease.MainWindow.TryAcquire("Delete All History");
                if (slot != null && await dialog.ShowAsync() == ContentDialogResult.Primary)
                {
                    await WithCollectionRefreshSuppressedAsync(() => _filterMode == FilterMode.All
                        ? _viewModel.DeleteAllCommand.ExecuteAsync(null)
                        : _viewModel.DeleteByTypeAsync(imagesOnly: _filterMode == FilterMode.Images));
                    RefreshList();
                }
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Failed to delete history");
            }
        });

        // ── Search + action buttons on one row ──────────────────────
        // HIS-2: with four buttons beside the star-width search box, a narrow window
        // could clip the action row once the search column hit zero — below the
        // threshold the buttons reflow onto their own second row, order preserved
        // (Codex review), and wrap there when they do not fit on one line.
        var toolBar = new Grid { Margin = new Thickness(0, 0, 0, 16) };
        toolBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        toolBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        toolBar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolBar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetColumn(searchWrapper, 0);
        var buttonRow = new FlowPanel
        {
            HorizontalSpacing = 10,
            VerticalSpacing = 10,
            CenterRows = true, // asks for its rows' width only, which the Auto column needs
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        // HIS-2 (owner request 2026-07-15): "New image…" + "Open images folder" moved
        // here from the AI Enhancement page — History is where generated images live.
        // Creation action leads the row; the folder shortcut pairs with it; the danger
        // button stays rightmost.
        var newImageBtn = AppTheme.CreateSecondaryButton("New image",
            (_, _) => _mainViewModel.RequestNewImageGeneration());
        var openImagesBtn = AppTheme.CreateSecondaryButton("Images folder",
            (_, _) => ShellFolder.Open(AppPaths.ImagesDir));
        if (_enhancement.ImageGenerationOn) // IMG-43
        {
            buttonRow.Children.Add(newImageBtn);
            buttonRow.Children.Add(openImagesBtn);
        }
        // The export takes the type filter only, never the search box (Codex + GLM diff r1).
        ToolTipService.SetToolTip(exportBtn, "Exports all entries of the selected type, ignoring the search");
        buttonRow.Children.Add(exportBtn);
        buttonRow.Children.Add(deleteAllBtn);
        Grid.SetColumn(buttonRow, 1);
        toolBar.Children.Add(searchWrapper);
        toolBar.Children.Add(buttonRow);

        // Reflow threshold = the buttons' natural width + a usable search width.
        // ActualWidth is that natural width, or less while the buttons wrap: then the toolbar is narrow either way.
        const double minUsableSearchWidth = 220;
        var toolBarNarrow = false;
        toolBar.SizeChanged += (_, e) =>
        {
            var buttonsWidth = buttonRow.ActualWidth > 0 ? buttonRow.ActualWidth : buttonRow.DesiredSize.Width;
            var narrow = e.NewSize.Width < buttonsWidth + minUsableSearchWidth;
            if (narrow == toolBarNarrow) return;
            toolBarNarrow = narrow;
            if (narrow)
            {
                Grid.SetRow(buttonRow, 1);
                Grid.SetColumn(buttonRow, 0);
                Grid.SetColumnSpan(buttonRow, 2);
                buttonRow.Margin = new Thickness(0, 10, 0, 0);
                buttonRow.HorizontalAlignment = HorizontalAlignment.Right;
            }
            else
            {
                Grid.SetRow(buttonRow, 0);
                Grid.SetColumn(buttonRow, 1);
                Grid.SetColumnSpan(buttonRow, 1);
                buttonRow.Margin = new Thickness(12, 0, 0, 0);
                buttonRow.HorizontalAlignment = HorizontalAlignment.Stretch;
            }
        };

        // ── Filter pills (All / Text / Images) ─────────────────────
        Button? _filterAllBtn = null, _filterTextBtn = null, _filterImagesBtn = null;

        void UpdateFilterVisuals()
        {
            var activeFg = AppTheme.Brush(AppTheme.AccentBlueText);
            var inactiveFg = AppTheme.Brush(AppTheme.SubtleText);

            void Style(Button btn, bool active)
            {
                var face = active ? AppTheme.ActivePillBg : Microsoft.UI.Colors.Transparent;
                AppTheme.SetButtonPalette(btn, face, face, face);
                if (btn.Content is TextBlock tb)
                    tb.Foreground = active ? activeFg : inactiveFg;
                // Colour alone tells Narrator nothing (A11Y-8).
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(btn, active ? "Selected" : string.Empty);
            }

            Style(_filterAllBtn!, _filterMode == FilterMode.All);
            Style(_filterTextBtn!, _filterMode == FilterMode.Text);
            Style(_filterImagesBtn!, _filterMode == FilterMode.Images);
        }

        Button CreateFilterPill(string label, FilterMode mode)
        {
            var tb = new TextBlock
            {
                Text = label,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.SubtleText),
                VerticalAlignment = VerticalAlignment.Center
            };
            var pill = AppTheme.CreatePlainButton(tb, new Thickness(14, 5, 14, 5), 14, async (_, _) =>
            {
                try
                {
                    _filterMode = mode;
                    UpdateFilterVisuals();
                    await WithCollectionRefreshSuppressedAsync(() => _viewModel.SetTypeFilterAsync(TypeFilterOf(mode)));
                    RefreshList();
                    UpdateCountText();
                }
                catch (Exception ex)
                {
                    Logger.Error(ex, "Failed to apply filter");
                }
            });
            return pill;
        }

        _filterAllBtn = CreateFilterPill("All", FilterMode.All);
        _filterTextBtn = CreateFilterPill("Text", FilterMode.Text);
        _filterImagesBtn = CreateFilterPill("Images", FilterMode.Images);

        _countText.Margin = new Thickness(8, 0, 0, 0);
        var filterRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(0, 0, 0, 10),
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _filterAllBtn, _filterTextBtn, _filterImagesBtn, _countText }
        };
        if (!_enhancement.ImageGenerationOn) // IMG-43: without images there is one type; earlier image rows stay in the list
        {
            filterRow.Children.Clear();
            _countText.Margin = new Thickness(0);
            filterRow.Children.Add(_countText);
        }
        UpdateFilterVisuals();

        // HIS-8: the list above or beside the preview; hidden while the page is too narrow for both.
        var layoutBtn = AppTheme.CreateIconButton("\uE90D", "Show preview on the right", (_, _) => { }, glyphSize: 14); // DockRight
        layoutBtn.HorizontalAlignment = HorizontalAlignment.Right;
        layoutBtn.Margin = new Thickness(0, -6, 0, 4); // centred on filterRow, whose bottom margin is 10, without making the line taller
        layoutBtn.Visibility = Visibility.Collapsed;

        // ── Transcription list ───────────────────────────────────────
        _listPanel = new StackPanel { Spacing = 4 };

        var listScroll = new ScrollViewer
        {
            Content = _listPanel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = AppTheme.TransparentBrush
        };
        _listScroll = listScroll;

        var listCard = AppTheme.CreateCard(listScroll, 12);

        // ── Detail panel ─────────────────────────────────────────────
        _detailMeta = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12)
        };

        _detailText = new TextBlock
        {
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            LineHeight = 22
        };

        // Original text label (shown only when enhancement differs from original)
        _originalLabel = new TextBlock
        {
            Text = "Original",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 12, 0, 4),
            Visibility = Visibility.Collapsed
        };

        _originalText = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true,
            LineHeight = 20,
            Visibility = Visibility.Collapsed
        };

        foreach (var block in new[] { _detailText, _originalText })
            block.SelectionChanged += (_, _) => { if (block.SelectedText.Length > 0) _selectedText = block.SelectedText; };
        _correctBtn = AppTheme.CreateSecondaryButton(CorrectWordDialog.TitleText, async (_, _) =>
        {
            if (_shownDictation is { } text)
                await CorrectWordDialog.OpenAsync(XamlRoot, text, _selectedText, _dictionary, _clipboard.SetClipboardAsync);
        });
        _correctBtn.HorizontalAlignment = HorizontalAlignment.Left;
        _correctBtn.Margin = new Thickness(0, 12, 0, 0);
        _correctBtn.Visibility = Visibility.Collapsed;

        // "Enhanced" badge shown above the enhanced text when enhancement is present
        _enhancedBadge = new Border
        {
            Background = AppTheme.Brush(ColorHelper.FromArgb(51, 48, 209, 88)), // AccentGreen at 20%
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 0, 8),
            HorizontalAlignment = HorizontalAlignment.Left,
            Visibility = Visibility.Collapsed,
            Child = new TextBlock
            {
                Text = "Enhanced",
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = AppTheme.Brush(AppTheme.AccentGreenText)
            }
        };

        // Placeholder shown when no transcription is selected
        _detailPlaceholder = new TextBlock
        {
            Text = "Select a transcription to view its full text.",
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(32, 0, 32, 0)
        };

        // Image preview for generated images (hidden for text items)
        _detailImage = new Microsoft.UI.Xaml.Controls.Image
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
            Margin = new Thickness(0, 8, 0, 8),
            Visibility = Visibility.Collapsed
        };
        ToolTipService.SetToolTip(_detailImage, "Double-click to open");
        async void OpenDetailImage()
        {
            var item = _viewModel.SelectedTranscription;
            if (TryResolveHistoryImagePath(item?.ImageFilePath, out var safePath))
            {
                try
                {
                    // Off the UI thread, for the reason ShellLink.TryOpenAsync gives.
                    await Task.Run(() => global::System.Diagnostics.Process.Start(new global::System.Diagnostics.ProcessStartInfo
                    {
                        FileName = safePath,
                        UseShellExecute = true
                    }));
                }
                catch (Exception ex)
                {
                    Logger.Warning(ex, "Failed to open image file");
                }
            }
        }
        _detailImage.DoubleTapped += (_, _) => OpenDetailImage();

        // The keyboard's way to what a double-click does (A11Y-8).
        var openImageBtn = AppTheme.CreateSecondaryButton("Open image", (_, _) => OpenDetailImage());
        var copyImageBtn = AppTheme.CreateSecondaryButton("Copy image to clipboard", async (_, _) =>
        {
            var item = _viewModel.SelectedTranscription;
            if (TryResolveHistoryImagePath(item?.ImageFilePath, out var safePath))
            {
                try
                {
                    var imageBytes = await Task.Run(() => File.ReadAllBytes(safePath));
                    // BRANCH on the result. This used to log success unconditionally, which was
                    // nearly harmless while every payload was a decodable PNG — but the decoder now
                    // has a pixel bound and `.img` files can be undecodable, so an unchecked "copied"
                    // is a log that lies and a user who thinks the clipboard holds their image.
                    if (await _clipboard.SetClipboardImageAsync(imageBytes))
                    {
                        Logger.Information("Image copied to clipboard from history");
                    }
                    else
                    {
                        Logger.Warning("Image copy from history failed — clipboard not set");
                        await ShowCopyFailedAsync();
                    }
                }
                catch (Exception ex)
                {
                    Logger.Warning(ex, "Failed to copy image from history");
                    await ShowCopyFailedAsync();
                }
            }
        });
        _imageButtons = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 0, 0, 8),
            Visibility = Visibility.Collapsed,
            Children = { openImageBtn, copyImageBtn }
        };

        // Copy is a deliberate user action, so a silent failure is the wrong answer — the user would
        // paste stale clipboard content believing it was their image. Uses the page's existing
        // ContentDialog idiom rather than introducing a second messaging surface.
        async Task ShowCopyFailedAsync()
        {
            try
            {
                await AppTheme.ShowMessageAsync(this.XamlRoot, "Couldn't copy image",
                    "This image couldn't be placed on the clipboard. You can still open it from the Images folder.");
            }
            catch (Exception ex)
            {
                // A dialog that cannot open (no XamlRoot, one already showing) must not turn a copy
                // failure into a crash — the Warning above is already recorded.
                Logger.Warning(ex, "Could not show the copy-failed dialog");
            }
        }

        // HIS-1: explains an EMPTY preview slot — a successful image row whose file
        // was deleted from the Images folder previously looked identical to a text row
        // apart from the badge (owner report 2026-07-15).
        _detailImageNote = new TextBlock
        {
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 8),
            Visibility = Visibility.Collapsed
        };

        var detailContentStack = new StackPanel
        {
            Children = { _detailMeta, _enhancedBadge, _detailImage, _detailImageNote, _imageButtons, _detailText, _originalLabel, _originalText, _correctBtn }
        };

        var detailGrid = new Grid();
        detailGrid.Children.Add(detailContentStack);
        detailGrid.Children.Add(_detailPlaceholder);

        var detailScroll = new ScrollViewer
        {
            Content = detailGrid,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AppTheme.LetKeyboardScroll(detailScroll, "Transcription");

        var detailCard = AppTheme.CreateCard(detailScroll);

        // ── Assemble page (Grid with draggable splitter between list and detail) ──
        var headerPanel = new StackPanel
        {
            Children = { header, enableToggle, toolBar, new Grid { Children = { filterRow, layoutBtn } } }
        };

        // ── Splitter grip ─────────────────────────────────────────────
        var gripLine = new Border
        {
            Width = 40,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            Background = AppTheme.Brush(AppTheme.CardBorderColor),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var splitter = new Border
        {
            Background = AppTheme.TransparentBrush,
            Child = gripLine
        };
        // Both layouts share one grid: rows header / list / splitter / preview, columns list / splitter / preview (HIS-8).
        var listRow = new RowDefinition { MinHeight = 100 };
        var detailRow = new RowDefinition();
        var listColumn = new ColumnDefinition();
        var detailColumn = new ColumnDefinition();
        var listHeight = new GridLength(200);
        var listShare = 0.4; // of the width, beside the preview

        var layout = new Grid { Margin = new Thickness(AppTheme.PagePadding) };
        // UI-74: once the window is too short for the header and both panes, the page scrolls instead of losing the detail pane.
        var pageScroll = new ScrollViewer
        {
            Content = layout,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        // Drag logic
        bool dragging = false;
        double dragStart = 0;
        double listStart = 0;
        var defaultCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.Arrow);
        var resizeHeightCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth);
        var resizeWidthCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast);
        double Along(PointerRoutedEventArgs e)
        {
            var position = e.GetCurrentPoint(null).Position;
            return _sideBySide ? position.X : position.Y;
        }

        splitter.PointerEntered += (_, _) =>
        {
            gripLine.Background = AppTheme.Brush(AppTheme.AccentBlue);
            if (!dragging) ProtectedCursor = _sideBySide ? resizeWidthCursor : resizeHeightCursor;
        };
        splitter.PointerExited += (_, _) =>
        {
            gripLine.Background = AppTheme.Brush(AppTheme.CardBorderColor);
            if (!dragging) ProtectedCursor = defaultCursor;
        };
        splitter.PointerPressed += (s, e) =>
        {
            dragging = true;
            dragStart = Along(e);
            listStart = _sideBySide ? listCard.ActualWidth : listCard.ActualHeight;
            splitter.CapturePointer(e.Pointer);
            ProtectedCursor = _sideBySide ? resizeWidthCursor : resizeHeightCursor;
            e.Handled = true;
        };
        splitter.PointerMoved += (s, e) =>
        {
            if (!dragging) return;
            var delta = Along(e) - dragStart;
            if (_sideBySide)
            {
                listShare = (listStart + delta) / (listCard.ActualWidth + detailCard.ActualWidth);
                FitWidth();
            }
            else
            {
                // Clamp: respect list min and reserve space for splitter + detail min
                var maxListHeight = layout.ActualHeight - headerPanel.ActualHeight - HistoryLayout.SplitterSize - detailRow.MinHeight;
                listRow.Height = listHeight = new GridLength(
                    Math.Clamp(listStart + delta, listRow.MinHeight, Math.Max(listRow.MinHeight, maxListHeight)));
            }
            e.Handled = true;
        };
        splitter.PointerReleased += (s, e) =>
        {
            if (!dragging) return;
            dragging = false;
            splitter.ReleasePointerCapture(e.Pointer);
            ProtectedCursor = defaultCursor;
            e.Handled = true;
        };
        splitter.PointerCaptureLost += (_, _) =>
        {
            dragging = false;
            ProtectedCursor = defaultCursor;
        };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(listRow);
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(detailRow);
        layout.ColumnDefinitions.Add(listColumn);
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(detailColumn);

        Grid.SetColumnSpan(headerPanel, 3);
        Grid.SetRow(listCard, 1);
        listCard.Margin = new Thickness(0, 0, 0, 0);
        detailCard.Margin = new Thickness(0);

        layout.Children.Add(headerPanel);
        layout.Children.Add(listCard);
        layout.Children.Add(splitter);
        layout.Children.Add(detailCard);

        // HIS-8: moves the panes and the rows that are there; nothing is rebuilt.
        void Arrange(bool sideBySide)
        {
            KeepListPlace();
            _sideBySide = sideBySide;

            listRow.Height = sideBySide ? new GridLength(1, GridUnitType.Star) : listHeight;
            detailRow.Height = sideBySide ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            detailRow.MinHeight = sideBySide ? 0 : 120;
            detailColumn.Width = sideBySide ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            FitWidth();

            Grid.SetColumnSpan(listCard, sideBySide ? 1 : 3);
            Grid.SetRow(splitter, sideBySide ? 1 : 2);
            Grid.SetColumn(splitter, sideBySide ? 1 : 0);
            Grid.SetColumnSpan(splitter, sideBySide ? 1 : 3);
            Grid.SetRow(detailCard, sideBySide ? 1 : 3);
            Grid.SetColumn(detailCard, sideBySide ? 2 : 0);
            Grid.SetColumnSpan(detailCard, sideBySide ? 1 : 3);

            splitter.Width = sideBySide ? HistoryLayout.SplitterSize : double.NaN;
            splitter.Height = sideBySide ? double.NaN : HistoryLayout.SplitterSize;
            (gripLine.Width, gripLine.Height) = sideBySide ? (4, 40) : (40, 4);
            FitImage();
            foreach (var row in _rowBorders.Values)
                PlaceRowActions(((Grid)row.Child).Children.OfType<StackPanel>().Single());

            AppTheme.SetIconLabel(layoutBtn, sideBySide ? "Show preview below" : "Show preview on the right");
            FitHeight();
        }
        // In pixels: two star columns overflow the page when one of them is held at a minimum.
        void FitWidth() => listColumn.Width = _sideBySide
            ? new GridLength(HistoryLayout.ListWidth(listShare, PageWidth()))
            : new GridLength(1, GridUnitType.Star);
        double PageWidth() => pageScroll.ActualWidth - 2 * AppTheme.PagePadding;
        void FitImage() => _detailImage!.MaxHeight = HistoryLayout.ImageMaxHeight(_sideBySide, detailScroll.ActualHeight);
        void ChooseLayout()
        {
            var fits = HistoryLayout.FitsSideBySide(PageWidth());
            if (!fits && layoutBtn.FocusState != FocusState.Unfocused)
                _searchBox!.Focus(layoutBtn.FocusState);
            layoutBtn.Visibility = fits ? Visibility.Visible : Visibility.Collapsed;
            var sideBySide = fits && settings.GetBool(AppDefaults.HistorySideBySide, false);
            if (sideBySide != _sideBySide) Arrange(sideBySide);
            else FitWidth();
        }
        layoutBtn.Click += (_, _) =>
        {
            settings.SetBool(AppDefaults.HistorySideBySide, !_sideBySide);
            ChooseLayout();
        };
        Arrange(sideBySide: false);
        void FitHeight() => layout.Height = Math.Max(pageScroll.ActualHeight - 2 * AppTheme.PagePadding,
            headerPanel.ActualHeight + (_sideBySide
                ? HistoryLayout.SideBySideMinHeight
                : listRow.Height.Value + HistoryLayout.SplitterSize + detailRow.MinHeight));
        detailScroll.SizeChanged += (_, _) => FitImage();
        pageScroll.SizeChanged += (_, _) => ChooseLayout();
        pageScroll.SizeChanged += (_, _) => FitHeight();
        headerPanel.SizeChanged += (_, _) => FitHeight();

        Content = pageScroll;
        UndoLine.AttachTo(this, _viewModel.Undo); // HIS-26
    }

    private const int PageSize = 20;

    /// <summary>How many additional rows a single "Load more" click renders.</summary>
    private const int LoadMoreBatchSize = 100;

    /// <summary>HIS-7: the most rows an EXTERNAL refresh will re-render to preserve the viewport.
    /// <para>Bounds a regression this fix would otherwise introduce. HistoryChanged fires once PER
    /// SAVED ROW — an image batch commits incrementally, one event per version — and each event now
    /// rebuilds the rendered list synchronously on the UI thread. Before this change that was always
    /// <see cref="PageSize"/> rows; unbounded it becomes however many the user has materialised. A
    /// user who accepted the "Load all" warning on a few thousand rows and then dictates would pay a
    /// full multi-thousand-row teardown-and-rebuild per version — the one-time cost that dialog
    /// gates on, recurring per row with no dialog.</para>
    /// <para>Set to <see cref="LoadAllConfirmThreshold"/>'s value deliberately: that is already this
    /// page's stated boundary between "fine" and "warn the user first". Above it the list falls back
    /// to one page, i.e. the pre-HIS-7 behaviour, which is a real residual for very heavy users and
    /// is carded as HIS-9 rather than hidden.</para></summary>
    private const int PreserveRenderCeiling = LoadAllConfirmThreshold;

    /// <summary>Above this many remaining rows, "Load all" confirms before materializing them.</summary>
    private const int LoadAllConfirmThreshold = 500;

    private void UpdateCountText()
    {
        if (_countText == null) return;
        var label = _filterMode switch
        {
            FilterMode.Text => "text transcriptions",
            FilterMode.Images => "images",
            _ => IsSearchActive ? "results" : "transcriptions"
        };
        _countText.Text = $"{_viewModel.TotalCount} {label}";
    }

    /// <summary>Rebuild the rendered rows from <c>_viewModel.Transcriptions</c>.
    /// <para>HIS-7: <paramref name="preserveViewport"/> is for an EXTERNAL refresh — a new
    /// transcription arriving while the user is reading. Without it, one new row collapsed the
    /// list back to a single page and threw the user to the top: the ViewModel's
    /// <c>RefreshAsync</c> correctly reloads every page that was loaded (it passes
    /// <c>loadedPages * PageSize</c>), but this method then rendered only the first
    /// <c>PageSize</c> of them and reset <c>_renderedCount</c>, so the DB paging survived and
    /// the RENDER paging did not. Clearing the panel is also what dropped the scroll offset.
    /// A search, a filter change or a fresh page load pass false: those genuinely produce a
    /// different result set, where starting at the top is correct.</para></summary>
    private void RefreshList(bool preserveViewport = false)
    {
        if (_listPanel == null) return;

        // `previousFirstId` is what lets the scroll offset survive rows inserted ABOVE the user's
        // position: holding the raw offset would slide the view down by exactly the height of the
        // new rows, which is the "loses their place" complaint in a second form. It comes from the
        // FIELD, never from _viewModel.Transcriptions -- by the time this runs the collection has
        // already been replaced in place by RefreshAsync (see the field's comment).
        var previousRenderedCount = preserveViewport ? _renderedCount : 0;
        var previousOffset = preserveViewport ? _listScroll?.VerticalOffset ?? 0 : 0;
        var previousFirstId = preserveViewport ? _firstRenderedId : null;

        // HIS-6: an external refresh keeps keyboard focus on the same row (else the selected one), so Delete never falls to row 1 (HIS-5).
        var focusedRow = preserveViewport
            ? _rowBorders.FirstOrDefault(r => FocusWithin(r.Value) != FocusState.Unfocused)
            : default;
        var focusState = focusedRow.Value is { } focusedBorder ? FocusWithin(focusedBorder) : FocusState.Unfocused;

        _renderGeneration++; // invalidate any in-flight RenderMoreAsync loop
        _listPanel.Children.Clear();
        _rowBorders.Clear();
        _renderedCount = 0;
        _keptPlace = null;

        var items = _viewModel.Transcriptions;
        var renderTarget = HistoryViewportRestore.RenderTarget(
            PageSize, previousRenderedCount, items.Count, PreserveRenderCeiling);
        var batch = items.Take(renderTarget).ToList();
        foreach (var item in batch)
            AddRow(item);

        _renderedCount = batch.Count;
        _firstRenderedId = batch.Count > 0 ? batch[0].Id : null;
        _selectedId = _viewModel.SelectedTranscription?.Id;

        UpdateLoadMoreButton(_viewModel.TotalCount);

        if (preserveViewport)
            RestoreViewport(previousOffset, previousFirstId);
        else
            // HIS-13: a new result set starts at the top. Clearing the panel did not reset the
            // offset, so a search after Load more and a scroll left the first match off screen.
            _listScroll?.ChangeView(null, 0, null, disableAnimation: true);

        // HIS-26: focus follows an undo to its row, or the next Delete would take the row that had focus.
        if (_viewModel.RestoredRowId is { } restoredId && _rowBorders.TryGetValue(restoredId, out var restoredRow))
        {
            _viewModel.RestoredRowId = null;
            restoredRow.Focus(focusState == FocusState.Unfocused ? FocusState.Programmatic : focusState);
        }
        else if (focusState != FocusState.Unfocused
            && (_rowBorders.TryGetValue(focusedRow.Key, out var refocus)
                || (_selectedId.HasValue && _rowBorders.TryGetValue(_selectedId.Value, out refocus))))
            refocus.Focus(focusState);
    }

    /// <summary>HIS-7: put the user back where they were after an external refresh. Rows added
    /// above the previous top row shift everything down, so the offset has to grow by exactly
    /// their height — otherwise "restoring" the offset still moves the content under the user.
    /// <para>Fail-soft by design: if the previously-top row is gone (it was deleted, or fell off
    /// the end of the reloaded window) there is no meaningful anchor, so the raw offset is
    /// restored and the ScrollViewer clamps it. A wrong-by-a-few-pixels restore is strictly
    /// better than the jump to top this replaces.</para></summary>
    private void RestoreViewport(double previousOffset, int? previousFirstId)
    {
        if (_listScroll == null || _listPanel == null) return;
        // HIS-12: at the top the rebuilt list already starts at offset 0 with any new row first,
        // which is where it belongs.
        if (!HistoryViewportRestore.KeepsReadingPosition(previousOffset)) return;

        var insertedAbove = HistoryViewportRestore.InsertedAbove(
            _viewModel.Transcriptions.Select(t => t.Id).ToList(), previousFirstId, _renderedCount);

        // Force layout BEFORE measuring and before ChangeView. Two separate reasons, and the
        // second one bites even when insertedAbove is 0: ActualHeight is meaningless until the
        // rows just added have been laid out, AND ChangeView silently clamps to the ScrollViewer's
        // ScrollableHeight, which is stale until it re-measures its content. Layout is forced on
        // the SCROLLVIEWER (not just the panel) for that second reason — the same pattern
        // LogViewerPage already uses when scrolling to newly appended content. ChangeView's return
        // value is deliberately not consulted: there is no better fallback than the clamp.
        _listScroll.UpdateLayout();

        double delta = 0;
        for (var i = 0; i < insertedAbove && i < _listPanel.Children.Count; i++)
        {
            // Rows are variable height (wrapped text of arbitrary length), so a constant would be
            // wrong per row.
            if (_listPanel.Children[i] is FrameworkElement fe)
                delta += fe.ActualHeight + _listPanel.Spacing;
        }

        _listScroll.ChangeView(null, previousOffset + delta, null, disableAnimation: true);
    }

    private async void LoadMoreRows() => await RenderMoreAsync(LoadMoreBatchSize);

    private async void LoadAllRows()
    {
        // Materializing a very large history at once (non-virtualized list, full-text rows)
        // can briefly freeze the window — confirm first past a threshold.
        var remaining = _viewModel.TotalCount - _renderedCount;
        if (remaining > LoadAllConfirmThreshold)
        {
            try
            {
                var dialog = AppDialog.Confirm("Load all history?",
                    $"Showing all {remaining:N0} remaining entries at once may make the window briefly unresponsive.",
                    "Load all", destructive: false, this.XamlRoot);
                // A warning: Enter cancels, as before.
                dialog.DefaultButton = ContentDialogButton.Close;
                if (await DialogLease.MainWindow.ShowAsync(dialog, "Load all history") != ContentDialogResult.Primary)
                    return;
            }
            catch (Exception ex)
            {
                // Couldn't confirm — fail safe by not materializing everything unprompted.
                Logger.Error(ex, "Load-all confirmation dialog failed");
                return;
            }
        }

        await RenderMoreAsync(int.MaxValue);
    }

    /// <summary>
    /// Render up to <paramref name="count"/> additional rows, fetching further DB pages
    /// as needed. Pass <see cref="int.MaxValue"/> to render everything ("Load all").
    /// </summary>
    private async Task RenderMoreAsync(int count)
    {
        if (_listPanel == null || _isLoadingMore) return;
        _isLoadingMore = true;
        try
        {
            // Snapshot the list generation. If a RefreshList() (search / filter / external
            // refresh) rebuilds the list while we're awaiting a DB page, this loop's state is
            // stale — bail rather than render old rows into the new list.
            var generation = _renderGeneration;

            // Saturating target so int.MaxValue ("Load all") can't overflow.
            var target = count >= int.MaxValue - _renderedCount
                ? int.MaxValue
                : _renderedCount + count;

            while (_renderedCount < target)
            {
                var items = _viewModel.Transcriptions;

                // All loaded items already rendered — fetch the next page from DB.
                if (_renderedCount >= items.Count)
                {
                    if (!_viewModel.HasMore) break;
                    await WithCollectionRefreshSuppressedAsync(_viewModel.LoadMoreAsync);
                    if (generation != _renderGeneration) return; // list rebuilt mid-load — abort
                    items = _viewModel.Transcriptions; // re-read after async load
                    if (_renderedCount >= items.Count) break; // no progress — avoid spinning
                }

                var take = Math.Min(target - _renderedCount, items.Count - _renderedCount);
                var batch = items.Skip(_renderedCount).Take(take).ToList();
                foreach (var item in batch)
                    AddRow(item);
                _renderedCount += batch.Count;
            }

            UpdateLoadMoreButton(_viewModel.TotalCount);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "RenderMoreAsync failed");
            // Footer remains visible so user can retry
        }
        finally
        {
            _isLoadingMore = false;
        }
    }

    private void UpdateLoadMoreButton(int totalCount)
    {
        if (_listPanel == null) return;

        // Remove existing footer if present
        if (_loadMoreFooter != null && _listPanel.Children.Contains(_loadMoreFooter))
            _listPanel.Children.Remove(_loadMoreFooter);

        if (_renderedCount < totalCount)
        {
            var remaining = totalCount - _renderedCount;

            var footer = new FlowPanel
            {
                HorizontalSpacing = 8,
                VerticalSpacing = 8,
                CenterRows = true,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center
            };
            footer.Children.Add(AppTheme.CreateSecondaryButton(
                $"Load {Math.Min(LoadMoreBatchSize, remaining)} more ({remaining} remaining)",
                (_, _) => LoadMoreRows()));
            footer.Children.Add(AppTheme.CreateSecondaryButton(
                $"Load all ({remaining})",
                (_, _) => LoadAllRows()));

            _loadMoreFooter = footer;
            _listPanel.Children.Add(footer);
        }
        else
        {
            _loadMoreFooter = null;
        }
    }

    /// <summary>HIS-8: a row's time and buttons stand beside its text, or under it when the list is a narrow column.</summary>
    private void PlaceRowActions(StackPanel actions)
    {
        Grid.SetRow(actions, _sideBySide ? 1 : 0);
        Grid.SetColumn(actions, _sideBySide ? 0 : 2);
        Grid.SetColumnSpan(actions, _sideBySide ? 3 : 1);
        actions.HorizontalAlignment = _sideBySide ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        actions.Margin = new Thickness(0, _sideBySide ? 6 : 0, 0, 0);
    }

    /// <summary>HIS-8: called before a layout switch; puts the row now at the top back there once the rows have their new heights.</summary>
    private void KeepListPlace()
    {
        if (_listScroll is not { } scroll || _listPanel is not { } panel) return;
        double[] Heights() => panel.Children.Select(row => ((FrameworkElement)row).ActualHeight).ToArray();
        // Not scrolled since the last switch: keep that place, which the taller list may not have been able to scroll to.
        var place = _keptPlace is { } kept && Math.Abs(kept.Offset - scroll.VerticalOffset) < 1
            ? kept.Place
            : HistoryLayout.TopRow(Heights(), panel.Spacing, scroll.VerticalOffset);
        var generation = _renderGeneration;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (generation != _renderGeneration) return; // a rebuilt list has its own place
            scroll.UpdateLayout();
            var offset = Math.Min(HistoryLayout.OffsetOf(place, Heights(), panel.Spacing), scroll.ScrollableHeight);
            _keptPlace = (place, offset);
            scroll.ChangeView(null, offset, null, disableAnimation: true);
        });
    }

    private void AddRow(TranscriptionRecord item)
    {
        if (_listPanel == null) return;

        var normalBg = AppTheme.Brush(AppTheme.CardBg);
        var selectedBg = AppTheme.Brush(ColorHelper.FromArgb(25, 0, 122, 255));
        var hoverBg = AppTheme.Brush(AppTheme.HoverBg);
        var isSelected = _viewModel.SelectedTranscription?.Id == item.Id;

        var isImageItem = IsImageHistoryItem(item);
        var isFailedImage = item.EnhancedText == TranscriptionRecord.ImageFailedMarker;
        var isFailedEnhancement = !isImageItem && item.EnhancedText == "[Enhancement failed]";
        var isFailed = isFailedImage || isFailedEnhancement;
        var hasEnhancement = !isImageItem && !isFailedEnhancement
            && item.WasEnhanced && !string.IsNullOrEmpty(item.EnhancedText);
        var displayText = isImageItem || isFailedEnhancement
            ? (item.Text ?? "")
            : (hasEnhancement ? item.EnhancedText! : (item.Text ?? ""));
        var preview = displayText;
        if (isFailed)
            preview = "\u26A0 " + preview;

        // Visual indicator: image (blue), enhanced (green), failed (red), plain (subtle)
        var typeIcon = new FontIcon
        {
            Glyph = isImageItem ? "\uE8B9" : "\uE8D2", // Photo : Page
            FontSize = 12,
            Foreground = AppTheme.Brush(isFailed ? AppTheme.FailureText
                : isImageItem ? AppTheme.AccentBlueText
                : hasEnhancement ? AppTheme.AccentGreenText
                : AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 8, 0)
        };
        // The colour carries the meaning; the tooltip says it.
        ToolTipService.SetToolTip(typeIcon, isFailed ? "Failed"
            : isImageItem ? "Image"
            : hasEnhancement ? "AI-enhanced"
            : "Transcript");

        var previewBlock = new TextBlock
        {
            Text = preview,
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap
        };

        var time = FormatRelativeTimestamp(item.Timestamp);
        var timeBlock = new TextBlock
        {
            Text = time,
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        var capturedItem = item;

        // ── Copy button ────────────────────────────────────────────
        // HIS-1: say WHAT was copied — this button is a TEXT affordance (the image copy lives on the
        // detail pane), and for image rows it yields the PROMPT; with a missing image that silence
        // read as a wrong copy (owner report). For image/failed items, the original text, not the marker.
        var isImageRow = IsImageHistoryItem(capturedItem);
        var copyBtn = AppTheme.CreateCopyButton(
            isImageRow ? "Copy prompt" : "Copy text",
            HistoryImagePresentation.CopyFeedbackLabel(isImageRow),
            () => (isImageRow || capturedItem.EnhancedText == "[Enhancement failed]"
                ? capturedItem.Text
                : (capturedItem.WasEnhanced && !string.IsNullOrEmpty(capturedItem.EnhancedText)
                    ? capturedItem.EnhancedText
                    : capturedItem.Text)) ?? "",
            _clipboard.SetClipboardAsync);
        copyBtn.Margin = new Thickness(8, 0, 0, 0);

        // ── Redo enhancement button ────────────────────────────────
        // The same words as the pill's "Run again" choice, which opens the same form.
        var redoBtn = AppTheme.CreateIconButton("\uE72C", IsImageHistoryItem(capturedItem) // Refresh/Redo
            ? "Generate again"
            : "Run AI again", (_, _) =>
        {
            // Construct a RedoContext from the history item and use the shared model picker
            // (same dialog as MiniRecorder redo button and redo hotkey).
            // Parse "Provider/Model" from EnhancementModelName to pre-select in dialog.
            bool isImage = IsImageHistoryItem(capturedItem);
            // The row's image options are authoritative, Auto included — see PromptForHistoryRedo.
            var prompt = RedoRetryController.PromptForHistoryRedo(
                ResolvePromptForItem(capturedItem) ?? _enhancement.GetActivePrompt(),
                isImage, capturedItem);
            var (prevProvider, prevModel) = ProviderModelLabel.Parse(capturedItem.EnhancementModelName);
            var ctx = new RedoContext(
                RawText: capturedItem.Text ?? "",
                EnhancedText: capturedItem.EnhancedText,
                Prompt: prompt,
                WasImageGeneration: isImage,
                TargetWindow: IntPtr.Zero,
                WasPushToTalk: false,
                TranscriptionModelName: capturedItem.ModelName ?? "unknown",
                // The row's OWN language, not the live setting. A History redo re-runs enhancement
                // on a record that may be weeks old; re-reading Settings would stamp it with
                // whatever the user has selected today.
                TranscriptionLanguage: capturedItem.Language,
                PreviousProvider: prevProvider,
                PreviousModel: prevModel,
                PreviousImageAspect: capturedItem.ImageAspect,
                PreviousImageSizeTier: capturedItem.ImageSizeTier,
                PreviousImageQuality: capturedItem.ImageQuality,
                // Redo repeats THIS request, so it restores the version count too
                // (owner, 2026-07-29). Null on rows written before the column existed →
                // SeedCount maps it to 1, exactly the previous behaviour.
                PreviousImageCount: capturedItem.ImageVersionCount,
                // ENH-6b/6f: seed the row's persisted reference copies RAW — the encoded
                // column value decodes to one AppReferences selection per path; the
                // dialog is authoritative and re-validates per origin, per item (a
                // swept/missing copy degrades with a note there, never a dead path here).
                References: DecodeRowReferences(capturedItem.ReferenceImagePath),
                PreviousImageThinking: capturedItem.ImageThinking,
                PreviousImageFormat: capturedItem.ImageFormat,
                RawTextIsUnprocessed: true
            );

            _mainViewModel.RequestModelPickerWithContext(ctx);
        }, hoverBackground: ColorHelper.FromArgb(30, 48, 209, 88), hoverForeground: AppTheme.AccentGreenText);
        redoBtn.Margin = new Thickness(2, 0, 0, 0);

        // ── Iterate button (ENH-6, successful image rows only) ─────
        // Opens the text-first image dialog pre-seeded with THIS row's image as the
        // reference — "make another one like this". Presence-gated on the success
        // marker + a stored path; deep validation (containment, existence) happens in
        // RequestNewImageGenerationWithReference, which degrades to a no-reference
        // dialog when the file is gone.
        //
        // 2026-08-03: also gated on the extension being a type we can actually SEND. Generated
        // files are now named for what they are, so a GIF/BMP/HEIF/.img row would otherwise show a
        // button that always fails at the read gate. The check is the EXTENSION half only — pure,
        // no per-row file I/O — because this runs synchronously for every rendered row and the deep
        // validation deliberately lives downstream (see the comment above).
        //
        // Scope, honestly: this hides the button for extension-VISIBLE kinds, which is all a name
        // can express. A row written by an older build that holds GIF bytes in a `.png` name still
        // shows Iterate and still fails — but now with the typed, rewritten message instead of a
        // provider 400. Accepted residual.
        Button? iterateBtn = null;
        if (_enhancement.ImageGenerationOn
            && capturedItem.EnhancedText == TranscriptionRecord.ImageGeneratedMarker
            && !string.IsNullOrEmpty(capturedItem.ImageFilePath)
            && ReferenceImagePolicy.MimeFromExtension(capturedItem.ImageFilePath) != null)
        {
            iterateBtn = AppTheme.CreateIconButton("\uE8B9", "New image from this one", (_, _) => // Picture
            {
                // ENH-6d: hand over the EXACT settings that generated this image —
                // "another one like this" starts from this row's provider/model/
                // aspect/size/quality, not the current defaults.
                // DELIBERATELY NOT the version count (owner, 2026-07-29): unlike Redo,
                // which repeats that request, Iterate branches a NEW image off this one
                // — you clicked one picture, so one comes back. A hidden 4 here would
                // quadruple provider spend from a button labelled "New image from this
                // one". The dialog's Versions picker is right there if you want more.
                var (iterProvider, iterModel) = ProviderModelLabel.Parse(capturedItem.EnhancementModelName);
                _mainViewModel.RequestNewImageGenerationWithReference(
                    capturedItem.ImageFilePath!,
                    iterProvider,
                    iterModel,
                    capturedItem.ImageAspect,
                    capturedItem.ImageSizeTier,
                    capturedItem.ImageQuality,
                    capturedItem.ImageThinking,
                    capturedItem.ImageFormat);
            }, hoverBackground: ColorHelper.FromArgb(30, 0, 122, 255), hoverForeground: AppTheme.AccentBlueText);
            iterateBtn.Margin = new Thickness(2, 0, 0, 0);
        }

        // ── Delete button ──────────────────────────────────────────
        var deleteIcon = new FontIcon
        {
            Glyph = "\uE74D",
            FontSize = 11,
            Foreground = AppTheme.Brush(AppTheme.SubtleText)
        };
        var deleteBtn = new Border
        {
            Width = 24,
            Height = 24,
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0, 0, 0),
            Background = AppTheme.TransparentBrush,
            Child = new Viewbox { Width = 12, Height = 12, Child = deleteIcon }
        };
        AppTheme.SetIconLabel(deleteBtn, "Delete");
        deleteBtn.PointerEntered += (_, _) =>
        {
            deleteBtn.Background = AppTheme.Brush(ColorHelper.FromArgb(30, 255, 69, 58));
            deleteIcon.Foreground = AppTheme.Brush(AppTheme.FailureText);
        };
        deleteBtn.PointerExited += (_, _) =>
        {
            deleteBtn.Background = AppTheme.TransparentBrush;
            deleteIcon.Foreground = AppTheme.Brush(AppTheme.SubtleText);
        };
        deleteBtn.PointerPressed += (_, pe) => pe.Handled = true;
        Border? rowBorder = null;
        deleteBtn.Tapped += async (_, e) =>
        {
            e.Handled = true;
            // HIS-6: focus follows the click, so the row taking this one's place gets it and Delete acts on it (HIS-5).
            rowBorder?.Focus(FocusState.Pointer);
            await _viewModel.DeleteCommand.ExecuteAsync(capturedItem);
        };

        var rightStack = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { timeBlock, copyBtn, redoBtn, deleteBtn }
        };
        if (IsImageHistoryItem(capturedItem) && !_enhancement.ImageGenerationOn) // IMG-43: open, copy and delete stay
            rightStack.Children.Remove(redoBtn);
        // ENH-6: Iterate sits between redo and delete on successful image rows.
        if (iterateBtn != null)
            rightStack.Children.Insert(3, iterateBtn);

        var rowGrid = new Grid();
        rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rowGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(typeIcon, 0);
        Grid.SetColumn(previewBlock, 1);
        PlaceRowActions(rightStack);
        rowGrid.Children.Add(typeIcon);
        rowGrid.Children.Add(previewBlock);
        rowGrid.Children.Add(rightStack);

        var border = new Border
        {
            Background = isSelected ? selectedBg : normalBg,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 10, 14, 10),
            BorderThickness = isSelected
                ? new Thickness(3, 0, 0, 0)
                : new Thickness(0),
            BorderBrush = isSelected
                ? AppTheme.Brush(AppTheme.AccentBlue)
                : null,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
            Child = rowGrid
        };
        rowBorder = border;

        border.PointerEntered += (_, _) =>
        {
            if (_selectedId != capturedItem.Id)
                border.Background = hoverBg;
        };
        border.PointerExited += (_, _) =>
        {
            if (_selectedId != capturedItem.Id)
                border.Background = normalBg;
        };

        // Focus styling (keyboard navigation)
        border.GotFocus += (_, _) =>
        {
            if (_selectedId != capturedItem.Id)
                border.Background = hoverBg;
        };
        border.LostFocus += (_, _) =>
        {
            if (_selectedId != capturedItem.Id)
                border.Background = normalBg;
        };

        // Keyboard navigation: Enter to select, Delete to remove
        border.KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                _viewModel.SelectedTranscription = capturedItem;
                UpdateSelection(capturedItem.Id);
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Delete)
            {
                e.Handled = true;
                await _viewModel.DeleteCommand.ExecuteAsync(capturedItem);
            }
        };

        border.PointerPressed += (_, _) =>
        {
            _viewModel.SelectedTranscription = capturedItem;
            UpdateSelection(capturedItem.Id);
            // Focus MUST follow the click. The Enter/Delete handlers above are per-row KeyDown
            // subscriptions, so they act on the row holding KEYBOARD FOCUS — and clicking used to
            // move SELECTION only. Focus stayed wherever WinUI first put it (the first row, being
            // the first tab stop), so a user who clicked row N and pressed Delete destroyed row 1
            // while row N sat highlighted (owner report 2026-08-03). Selection and focus are two
            // different things here; this is what keeps them from disagreeing.
            //
            // FocusState.Pointer, not Programmatic: the row is already marked by the selection
            // background + accent bar, and Programmatic would additionally draw the system focus
            // rectangle on an ordinary mouse click. Routing is identical either way — KeyDown goes
            // to the focused element regardless of how it was focused.
            //
            // The return value is CHECKED rather than discarded (Kimi diff review): a failed focus
            // silently restores the exact bug this line exists to fix — selection on row N, focus
            // still on row 1, Delete destroying row 1 — and nothing else in the UI would reveal it.
            // A row that stops being focusable (IsTabStop cleared, an ancestor made hit-test
            // invisible) is the realistic cause, so the log names the row. Failure is not otherwise
            // actionable here, and Focus() does not throw, so this stays a warning rather than a
            // guard; in practice it never fires.
            if (!border.Focus(FocusState.Pointer))
            {
                Logger.Warning(
                    "History row {RowId} could not take focus; Delete may act on another row",
                    capturedItem.Id);
            }
        };

        _rowBorders[item.Id] = border;

        // Insert before the load-more footer if it exists
        if (_loadMoreFooter != null && _listPanel.Children.Contains(_loadMoreFooter))
            _listPanel.Children.Insert(_listPanel.Children.Count - 1, border);
        else
            _listPanel.Children.Add(border);
    }

    /// <summary>The focus a row holds itself or through a button inside it, whose own state the row does not show (A11Y-8).</summary>
    private static FocusState FocusWithin(Border row)
    {
        if (row.XamlRoot is null) return FocusState.Unfocused;
        var focused = FocusManager.GetFocusedElement(row.XamlRoot) as DependencyObject;
        for (var at = focused; at != null; at = VisualTreeHelper.GetParent(at))
            if (ReferenceEquals(at, row))
                return (focused as UIElement)?.FocusState ?? FocusState.Unfocused;
        return FocusState.Unfocused;
    }

    /// <summary>HIS-6: highlight the row the view model selected after a delete, render it if it was the next unrendered row, and hand it the removed row's focus so Delete never lands on another row (HIS-5).</summary>
    private void ShowSelectionAfterRemove(FocusState removedFocus)
    {
        var selected = _viewModel.SelectedTranscription;
        if (selected != null && !_rowBorders.ContainsKey(selected.Id))
        {
            var items = _viewModel.Transcriptions;
            if (_renderedCount < items.Count && items[_renderedCount].Id == selected.Id)
            {
                AddRow(items[_renderedCount]);
                _renderedCount++;
                UpdateLoadMoreButton(_viewModel.TotalCount);
            }
        }

        UpdateSelection(selected?.Id);

        if (removedFocus != FocusState.Unfocused && selected != null
            && _rowBorders.TryGetValue(selected.Id, out var next))
            next.Focus(removedFocus);
    }

    private void UpdateSelection(int? newSelectedId)
    {
        var normalBg = AppTheme.Brush(AppTheme.CardBg);
        var selectedBg = AppTheme.Brush(ColorHelper.FromArgb(25, 0, 122, 255));

        // Deselect previous
        if (_selectedId.HasValue && _rowBorders.TryGetValue(_selectedId.Value, out var prevBorder))
        {
            prevBorder.Background = normalBg;
            prevBorder.BorderThickness = new Thickness(0);
            prevBorder.BorderBrush = null;
        }

        // Select new
        if (newSelectedId.HasValue && _rowBorders.TryGetValue(newSelectedId.Value, out var newBorder))
        {
            newBorder.Background = selectedBg;
            newBorder.BorderThickness = new Thickness(3, 0, 0, 0);
            newBorder.BorderBrush = AppTheme.Brush(AppTheme.AccentBlue);
        }

        _selectedId = newSelectedId;
    }

    private void RefreshDetail()
    {
        if (_detailText == null || _detailMeta == null) return;

        // HIS-1: retire any in-flight preview decode from the previous selection —
        // its ImageOpened/ImageFailed callbacks check this before touching the pane.
        _detailImageLoadGeneration++;

        var t = _viewModel.SelectedTranscription;
        ShowCorrection(null);
        if (t == null)
        {
            _detailMeta!.Text = "";
            _detailText!.Text = "";
            _enhancedBadge!.Visibility = Visibility.Collapsed;
            _originalLabel!.Visibility = Visibility.Collapsed;
            _originalText!.Visibility = Visibility.Collapsed;
            _detailImage!.Visibility = Visibility.Collapsed;
            _detailImage.Source = null;
            _imageButtons!.Visibility = Visibility.Collapsed;
            _detailImageNote!.Visibility = Visibility.Collapsed;
            _detailPlaceholder!.Visibility = Visibility.Visible;
            return;
        }

        _detailPlaceholder!.Visibility = Visibility.Collapsed;
        _detailImage!.Visibility = Visibility.Collapsed;
        _detailImage.Source = null;
        _imageButtons!.Visibility = Visibility.Collapsed;
        _detailImageNote!.Visibility = Visibility.Collapsed;
        var modelInfo = ModelDisplayName.ResolveForHistory(t.ModelName);
        if (!string.IsNullOrEmpty(t.EnhancementModelName))
            modelInfo += $"  \u2192  {EngineModelLabel.ForHistory(t.EnhancementModelName)}";
        if (t.MadeOnThisPc == true)
            modelInfo += $"  \u2022  {OnThisPcLabel.Text}";
        // HIS-25: image options get their own line — every option the model offers, the ask
        // beside a value the app changed, versions, references, pixel and file size.
        var imageDetails = "";
        if (IsImageHistoryItem(t))
        {
            var (provider, model) = ProviderModelLabel.Parse(t.EnhancementModelName);
            var (pixels, fileSize) = ReadImageFileFacts(t.ImageFilePath);
            var line = HistoryImageDetails.Describe(
                provider, model,
                provider is { } p ? _enhancement.ImageCapabilitiesFor(p, model) : null,
                t.ImageAspect, t.ImageSizeTier, t.ImageQuality, t.ImageThinking, t.ImageFormat,
                t.ImageAsked, t.ImageVersionCount, ReferencePathList.Decode(t.ReferenceImagePath).Count,
                pixels, fileSize);
            if (line.Length > 0) imageDetails = "\n" + line;
        }
        var microphone = HistoryMicrophoneLabel.Describe(t.CaptureDeviceName, t.CaptureDeviceTag);
        var microphoneDetails = microphone is null ? "" : $"  \u2022  {microphone}";
        _detailMeta!.Text = $"{t.Timestamp.ToLocalTime():MMM dd yyyy, HH:mm:ss}  \u2022  {modelInfo}{microphoneDetails}{imageDetails}";

        var isImage = IsImageHistoryItem(t);
        var isFailedEnhancement = !isImage && t.WasEnhanced && t.EnhancedText == "[Enhancement failed]";
        var hasEnhancement = !isImage && t.WasEnhanced && !string.IsNullOrEmpty(t.EnhancedText) && !isFailedEnhancement;
        if (isImage)
        {
            // Image generation: show status badge + description (not the marker)
            var isFailed = t.EnhancedText == TranscriptionRecord.ImageFailedMarker;
            _enhancedBadge!.Visibility = Visibility.Visible;
            _enhancedBadge.Background = AppTheme.Brush(isFailed
                ? ColorHelper.FromArgb(51, 255, 69, 58)   // AccentRed at 20%
                : ColorHelper.FromArgb(51, 0, 122, 255)); // AccentBlue at 20%
            if (_enhancedBadge.Child is TextBlock imgBadgeText)
            {
                imgBadgeText.Text = isFailed ? "\u26A0 Image generation failed" : "\U0001F5BC Image generated";
                imgBadgeText.Foreground = AppTheme.Brush(isFailed ? AppTheme.FailureText : AppTheme.AccentBlueText);
            }
            _detailText!.Text = t.Text; // the image description/prompt
            _originalLabel!.Visibility = Visibility.Collapsed;
            _originalText!.Visibility = Visibility.Collapsed;

            // Show the image preview if the file exists and is contained in the Images
            // dir; otherwise say WHY the slot is empty (HIS-1 — a successful row's
            // deleted file previously showed nothing at all). BitmapImage DECODES
            // ASYNCHRONOUSLY — a sync try/catch only sees URI errors, so corrupt
            // files previously left an empty preview too (Codex diff review): the
            // preview and Copy-Image button stay HIDDEN until ImageOpened, and
            // ImageFailed re-decides through the pinned helper with a FRESH
            // resolution probe (deleted-during-load → missing note; undecodable
            // content → undisplayable note). The generation fence keeps a stale
            // selection's callbacks out of the current detail view.
            var fileResolvable = TryResolveHistoryImagePath(t.ImageFilePath, out var previewPath);
            void ShowDetailImageNote()
            {
                _detailImage!.Visibility = Visibility.Collapsed;
                _imageButtons!.Visibility = Visibility.Collapsed;
                var stillResolvable = TryResolveHistoryImagePath(t.ImageFilePath, out _);
                _detailImageNote!.Text = HistoryImagePresentation.DecidePreview(
                        isImageItem: true, isFailedGeneration: false, stillResolvable, decodeFailed: true)
                    == HistoryImagePreview.MissingNote
                        ? HistoryImagePresentation.MissingImageNote
                        : HistoryImagePresentation.UndisplayableImageNote;
                _detailImageNote.Visibility = Visibility.Visible;
            }
            switch (HistoryImagePresentation.DecidePreview(
                isImageItem: true, isFailed, fileResolvable, decodeFailed: false))
            {
                case HistoryImagePreview.Preview:
                    var loadGeneration = _detailImageLoadGeneration;
                    var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
                    bitmap.ImageOpened += (_, _) =>
                    {
                        if (loadGeneration != _detailImageLoadGeneration) return;
                        _detailImage!.Visibility = Visibility.Visible;
                        _imageButtons!.Visibility = Visibility.Visible;
                    };
                    bitmap.ImageFailed += (_, _) =>
                    {
                        if (loadGeneration != _detailImageLoadGeneration) return;
                        ShowDetailImageNote();
                    };
                    try
                    {
                        bitmap.UriSource = new Uri(previewPath);
                        _detailImage!.Source = bitmap;
                    }
                    catch
                    {
                        ShowDetailImageNote();
                    }
                    break;
                case HistoryImagePreview.MissingNote:
                    _detailImageNote!.Text = HistoryImagePresentation.MissingImageNote;
                    _detailImageNote.Visibility = Visibility.Visible;
                    break;
            }
        }
        else if (isFailedEnhancement)
        {
            // Show failed enhancement badge (same visual as failed image generation)
            _enhancedBadge!.Visibility = Visibility.Visible;
            _enhancedBadge.Background = AppTheme.Brush(ColorHelper.FromArgb(51, 255, 69, 58)); // AccentRed at 20%
            if (_enhancedBadge.Child is TextBlock failBadgeText)
            {
                var promptTitle = ResolvePromptTitle(t.PromptUsed);
                failBadgeText.Text = promptTitle != null
                    ? $"\u26A0 Enhancement failed \u2022 {promptTitle}"
                    : "\u26A0 Enhancement failed";
                failBadgeText.Foreground = AppTheme.Brush(AppTheme.FailureText);
            }
            _detailText!.Text = t.Text;
            _originalLabel!.Visibility = Visibility.Collapsed;
            _originalText!.Visibility = Visibility.Collapsed;
            ShowCorrection(new DictationText(t.Text, null));
        }
        else if (hasEnhancement)
        {
            // Show "Enhanced" badge + enhanced text, then "Original" label + raw text below
            _enhancedBadge!.Visibility = Visibility.Visible;
            _enhancedBadge.Background = AppTheme.Brush(ColorHelper.FromArgb(51, 48, 209, 88)); // AccentGreen at 20%
            if (_enhancedBadge.Child is TextBlock enhBadgeText)
            {
                // Show which enhancement was used (resolve prompt ID → title)
                var promptTitle = ResolvePromptTitle(t.PromptUsed);
                enhBadgeText.Text = promptTitle != null ? $"Enhanced \u2022 {promptTitle}" : "Enhanced";
                enhBadgeText.Foreground = AppTheme.Brush(AppTheme.AccentGreenText);
            }
            if (ResolvePromptForItem(t) is { } usedPrompt
                && ChangedNumbers.Between(usedPrompt, t.Text, t.EnhancedText) is { } changed)
            {
                _detailImageNote!.Text = changed.HistoryNote;
                _detailImageNote.Visibility = Visibility.Visible;
            }
            _detailText!.Text = t.EnhancedText!;
            _originalLabel!.Visibility = Visibility.Visible;
            _originalText!.Text = t.Text;
            _originalText.Visibility = Visibility.Visible;
            ShowCorrection(DictationText.Create(t.Text, t.EnhancedText!));
        }
        else
        {
            _enhancedBadge!.Visibility = Visibility.Collapsed;
            _detailText!.Text = t.Text;
            _originalLabel!.Visibility = Visibility.Collapsed;
            _originalText!.Visibility = Visibility.Collapsed;
            ShowCorrection(new DictationText(t.Text, null));
        }
    }

    /// <summary>DCT-13: the texts "Correct a word" works on; null (nothing selected, an image) hides it.</summary>
    private void ShowCorrection(DictationText? text)
    {
        // shortcut: a redo's row is already processed and a row keeps the effective language, so a preview can rarely differ; store both with the row if a user reports one.
        _shownDictation = text is null ? null : text with { IsUnprocessed = true, Language = _viewModel.SelectedTranscription?.Language };
        _selectedText = null;
        _correctBtn!.Visibility = string.IsNullOrWhiteSpace(text?.Shown) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Formats a UTC timestamp as a relative date: "Today HH:mm", "Yesterday HH:mm",
    /// or "MMM dd, HH:mm" for older dates.
    /// </summary>
    private static string FormatRelativeTimestamp(DateTime utcTimestamp)
    {
        var local = utcTimestamp.ToLocalTime();
        var today = DateTime.Today;
        if (local.Date == today)
            return $"Today {local:HH:mm}";
        if (local.Date == today.AddDays(-1))
            return $"Yesterday {local:HH:mm}";
        return local.ToString("MMM dd, HH:mm");
    }

    private async Task DebounceSearchAsync(string query, CancellationToken ct)
    {
        try
        {
            await Task.Delay(300, ct);
            _viewModel.SearchQuery = query;
            // HIS-14: ReloadAsync keeps the selected tab; LoadAsync() reset it to All under an "images" label.
            await WithCollectionRefreshSuppressedAsync(_viewModel.ReloadAsync);
            DispatcherQueue.TryEnqueue(() =>
            {
                RefreshList();
                UpdateCountText();
            });
        }
        catch (TaskCanceledException) { }
    }

    /// <summary>Resolve a prompt ID/title to its display title, or null if not found.</summary>
    private string? ResolvePromptTitle(string? promptUsed)
    {
        if (string.IsNullOrWhiteSpace(promptUsed)) return null;
        var prompts = _enhancement.GetPrompts();
        var match = prompts.FirstOrDefault(p => p.Id == promptUsed)
                    ?? prompts.FirstOrDefault(p => p.Title == promptUsed);
        return match?.Title;
    }

    /// <summary>
    /// Look up the CustomPrompt that was used for a history item.
    /// PromptUsed stores either the prompt Id or Title.
    /// </summary>
    private CustomPrompt? ResolvePromptForItem(TranscriptionRecord item)
    {
        if (string.IsNullOrWhiteSpace(item.PromptUsed))
            return null;

        var prompts = _enhancement.GetPrompts();
        // Try by Id first (MainViewModel stores Id), then by Title (older records)
        return prompts.FirstOrDefault(p => p.Id == item.PromptUsed)
            ?? prompts.FirstOrDefault(p => p.Title == item.PromptUsed);
    }

    /// <summary>
    /// Detect whether a history item represents an image generation (successful or failed).
    /// </summary>
    private static bool IsImageHistoryItem(TranscriptionRecord item)
        => item.WasEnhanced && (item.EnhancedText == TranscriptionRecord.ImageGeneratedMarker || item.EnhancedText == TranscriptionRecord.ImageFailedMarker);

    /// <summary>
    /// Human file size. KB below 1 MB, MB above.
    /// <para>Everything used to render as MB with one decimal, so riverflow's 17–61 KB WebP images
    /// all displayed as "0.0 MB" — which reads as data loss when the file is perfectly intact.
    /// Pure so the boundaries are pinned by tests.</para>
    /// </summary>
    internal static string FormatFileSize(long bytes)
    {
        const long OneKb = 1024;
        const long OneMb = 1024 * 1024;
        if (bytes < OneKb) return $"{bytes} bytes";
        if (bytes < OneMb) return $"{bytes / (double)OneKb:0.#} KB";
        return $"{bytes / (double)OneMb:0.0} MB";
    }

    // HIS-25: enough of the file for a header with a large EXIF block before the JPEG frame header.
    private const int PixelHeaderBytes = 256 * 1024;

    /// <summary>HIS-25: pixel and file size through the F25 containment gate (a stored path is free-form text); nulls when unreadable, never a throw.</summary>
    private static (PixelSize? Pixels, string? FileSize) ReadImageFileFacts(string? imageFilePath)
    {
        try
        {
            // Read from the SAME verified handle the gate opened — a separate
            // FileInfo lookup on the returned path would re-resolve it (small TOCTOU).
            using var stream = ReferenceImagePolicy.TryOpenVerifiedAppImage(imageFilePath, AppPaths.ImagesDir);
            if (stream == null || stream.Length <= 0) return (null, null);
            var fileSize = FormatFileSize(stream.Length);
            var header = new byte[(int)Math.Min(stream.Length, PixelHeaderBytes)];
            stream.ReadExactly(header);
            return (ImagePixelSize.TryRead(header), fileSize);
        }
        catch
        {
            return (null, null);
        }
    }
}

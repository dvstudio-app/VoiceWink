using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Serilog;
using Windows.ApplicationModel.DataTransfer;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Audio;
using VoiceWink.Services.Data;
using VoiceWink.Services.Licensing;
using VoiceWink.Services.System;
using VoiceWink.Services.TextProcessing;
using VoiceWink.Services.Transcription;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Audio file transcription page — polished dark drop zone + transcription result.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class AudioTranscribePage : Page
{
    private static ILogger Logger => Log.ForContext<AudioTranscribePage>();

    private readonly AudioFileProcessor _processor;
    private readonly TranscriptionServiceRegistry _registry;
    private readonly LocalModelPreparer _localModels;
    private readonly CustomVocabularyService _customVocabulary;
    private readonly SettingsService _settings;
    private readonly ClipboardService _clipboard;
    private readonly TextPipelineRunner _textPipeline;
    // TRN-100: the globally active prompt; its language override applies to a file while AI enhancement is on.
    private readonly Func<CustomPrompt?> _activePrompt;
    // LIC-43: file transcription passes the same licence gate as dictation; the refusal links to the License page.
    private readonly LicenseService _license;
    private readonly Action _openLicensePage;
    private readonly TranscriptionHistoryWriter _historyWriter;
    private readonly FileTranscriptEnhancer _enhancer;
    private readonly Func<string, string, string?> _installedModelInsteadOf;
    private TextBlock? _resultText;
    private ProgressRing? _progress;
    private TextBlock? _statusText;
    // LIC-43: only the licence refusal ends in a link; any Text write replaces it, so this cannot go stale.
    private bool IsLicenseRefusalVisible => _statusText?.Inlines.LastOrDefault() is Hyperlink;
    private TextBlock? _modelText;

    /// <summary>UI-3: the Select/Cancel toggle. Its face is driven from the same places that used to
    /// show and hide the old separate Cancel button, including RefreshFromStaticState — a transcription survives page
    /// recreation (F27), so a re-attached page must show the right face, not the default one.</summary>
    private AppTheme.ActionToggleButton? _actionButton;

    private Button? _copyButton;
    private const string CopyButtonLabel = "Copy to clipboard";
    private Button? _historyButton;
    private TextBlock? _sourceText;
    // TRN-120: shown only when the engine returned no text for part of the audio.
    private StackPanel? _lostPartsArea;
    private TextBlock? _lostPartsText;
    private Button? _transcribeAgainButton;

    // TRN-115: the enhancement row and its result, the transcript's second text.
    private IReadOnlyList<CustomPrompt> _enhancements = [];
    private ComboBox? _enhancementBox;
    private AppTheme.ActionToggleButton? _enhanceButton;
    private TextBlock? _destinationText;
    private StackPanel? _enhancedArea;
    private TextBlock? _enhancedTitle;
    private TextBlock? _enhancedText;
    private Button? _copyEnhancedButton;
    private static long _enhanceStartedTicks;

    internal static readonly string UnsupportedFormatMessage =
        $"Unsupported file type. Use {AudioFileProcessor.SupportedFormatsText}.";
    // A rapid re-tap must not let an older flip's revert land under a newer one (the History
    // copy glyph's generation guard, same reason).
    private int _copyFeedbackGeneration;

    // Static so transcription survives page recreation when navigating away.
    // Only the Cancel button should cancel — not page navigation.
    private static CancellationTokenSource? _cts;
    // volatile: MaintenanceSourcesWiring's probe exposes this field to
    // IMaintenanceGate.Check() callers, which may run on any thread (e.g. the
    // ApplyAndRestartAsync path). Without volatile, a non-UI thread
    // could read a stale `false` after the UI thread set it `true`, defeating
    // the gate's purpose.
    private static volatile bool _isTranscribing;
    private static string? _lastStatus;
    // TRN-73: the running job's model/language line, so a page recreated mid-job shows what it decodes in.
    private static string? _activeJobLine;

    // TRN-72: the live status line's inputs, static so a page recreated mid-job renders the same line.
    private static long _jobStartedTicks;
    private static string _phase = "";
    private static double? _decodedFraction;
    private static int _jobId;
    private static long _statusHoldUntilTicks;
    private DispatcherTimer? _elapsedTimer;

    // Raised after the static snapshot above is updated at transcription completion, so the
    // CURRENTLY-DISPLAYED page instance (possibly a different one than started the job —
    // pages are recreated per navigation) refreshes live instead of showing "Transcription
    // in progress..." until the next navigation (F27). Static event: every subscriber MUST
    // unsubscribe in Unloaded or the page instance leaks (the F13 bug class).
    private static event Action? TranscriptionStateChanged;

    // Exposed for MaintenanceSourcesWiring (UPD-1 / IMaintenanceGate): the
    // gate consults this to block ApplyAndRestartAsync / Reset-all-data while a
    // file transcription is in flight. internal so App.xaml.cs can wire
    // its probe lambda without going through reflection.
    internal static bool IsTranscribing => _isTranscribing;

    public AudioTranscribePage(Func<CustomPrompt?> activePrompt, LicenseService license, Action openLicensePage,
        TranscriptionHistoryWriter historyWriter, FileTranscriptEnhancer enhancer,
        Func<string, string, string?> installedModelInsteadOf)
    {
        _installedModelInsteadOf = installedModelInsteadOf;
        _enhancer = enhancer;
        _activePrompt = activePrompt;
        _license = license;
        _openLicensePage = openLicensePage;
        _historyWriter = historyWriter;
        RequestedTheme = AppTheme.ElementTheme;
        _processor = App.Services.GetRequiredService<AudioFileProcessor>();
        _registry = App.Services.GetRequiredService<TranscriptionServiceRegistry>();
        _localModels = App.Services.GetRequiredService<LocalModelPreparer>();
        _customVocabulary = App.Services.GetRequiredService<CustomVocabularyService>();
        _settings = App.Services.GetRequiredService<SettingsService>();
        _clipboard = App.Services.GetRequiredService<ClipboardService>();
        _textPipeline = App.Services.GetRequiredService<TextPipelineRunner>();
        BuildUI();
        Loaded += (_, _) =>
        {
            _isUnloaded = false;
            // Detach-before-attach: Loaded can refire without a paired Unloaded, and a
            // duplicate STATIC subscription would permanently retain the page (Codex R1).
            TranscriptionStateChanged -= OnTranscriptionStateChanged;
            TranscriptionStateChanged += OnTranscriptionStateChanged;
            RefreshFromStaticState();
        };
        Unloaded += (_, _) => Detach();
    }

    // The one flag that says this page was left; a missed Unloaded sets it through Detach on the next event or tick (HIS-30).
    private bool _isUnloaded;

    private void Detach()
    {
        _isUnloaded = true;
        _elapsedTimer?.Stop();
        // Balanced unsubscribe — a static event otherwise pins every past page instance.
        TranscriptionStateChanged -= OnTranscriptionStateChanged;
    }

    private void OnTranscriptionStateChanged()
    {
        // The raiser runs on the shared UI thread, but marshal defensively — the handler
        // touches this instance's controls.
        this.EnqueueWhileLoaded(Detach, RefreshFromStaticState);
    }

    // Shared by Loaded (restore after navigating back) and the completion event (live update
    // of whichever instance is currently displayed). The what-to-render decision is the pure,
    // matrix-tested AudioTranscribeRestoreState (F27, Codex R1+R2) — including the both-ways
    // result-card rule (visible IFF a transcript is kept, never a blank card that reads as success).
    /// <summary>
    /// Put the action button on the face that matches the current work (UI-3).
    ///
    /// <para>The single place that used to set the old Cancel button's visibility, so the toggle cannot
    /// drift from the state — including from <see cref="RefreshFromStaticState"/>, which matters
    /// because a transcription survives page recreation (F27) and a re-attached page would otherwise
    /// show "Select Audio File" while work was still running.</para>
    /// </summary>
    private void SetTranscribing(bool transcribing)
    {
        if (_actionButton is null) return;

        if (transcribing) _actionButton.ShowCancel();
        else _actionButton.ShowPrimary();
    }

    private void RefreshFromStaticState()
    {
        UpdateModelDisplay();
        var plan = AudioTranscribeRestoreState.Decide(_isTranscribing, FileTranscript.Current?.Text, _lastStatus);

        _progress!.IsActive = plan.ProgressActive;
        SetTranscribing(plan.CancelVisible);
        if (plan.StatusText != null)
            _statusText!.Text = plan.StatusText;
        if (plan.ResultText != null)
            _resultText!.Text = plan.ResultText;
        // Names the file: after a failed or cancelled run the card holds the previous transcript.
        _sourceText!.Text = FileTranscript.Current?.SourceName ?? "";
        var lostChunks = FileTranscript.Current?.LostChunks ?? 0;
        _lostPartsText!.Text = lostChunks > 0 ? PartialDecodeNotice.FileMessage(lostChunks) : "";
        _lostPartsArea!.Visibility = lostChunks > 0 ? Visibility.Visible : Visibility.Collapsed;
        var history = FileTranscript.Current?.History ?? FileTranscript.HistoryState.None;
        AppTheme.SetButtonEnabled(_historyButton!, history == FileTranscript.HistoryState.None,
            history == FileTranscript.HistoryState.Saved ? "Saved to History" : "Save to History");
        ShowEnhancement();
        if (plan.ResultCardVisible is { } cardVisible)
            _resultCard!.Visibility = cardVisible ? Visibility.Visible : Visibility.Collapsed;

        if (_isTranscribing)
            StartElapsedTimer();
        else
            _elapsedTimer?.Stop();
    }

    /// <summary>TRN-115: the enhancement row and the result, from the transcript on show.</summary>
    private void ShowEnhancement()
    {
        var enhancing = FileTranscript.Current is { IsEnhancing: true };
        if (enhancing) _enhanceButton!.ShowCancel();
        else _enhanceButton!.ShowPrimary();
        _enhancementBox!.IsEnabled = !enhancing;
        ShowDestination();

        var enhanced = FileTranscript.Current?.Enhanced;
        if (_enhancedText!.Text != (enhanced?.Text ?? ""))
        {
            // A copy verdict belongs to the result it was clicked for.
            ++_copyFeedbackGeneration;
            RestoreCopyButtonFaces();
        }
        _enhancedTitle!.Text = enhanced?.Title ?? "";
        _enhancedText.Text = enhanced?.Text ?? "";
        _enhancedArea!.Visibility = enhanced is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowDestination()
    {
        if (SelectedEnhancement is { } prompt) _destinationText!.Text = _enhancer.Destination(prompt);
    }

    private CustomPrompt? SelectedEnhancement =>
        _enhancementBox!.SelectedIndex is var index && index >= 0 && index < _enhancements.Count ? _enhancements[index] : null;

    /// <summary>TRN-72: re-renders the phase, the decoded share and the elapsed time once a second while a job runs.</summary>
    private void StartElapsedTimer()
    {
        if (_elapsedTimer is null)
        {
            _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _elapsedTimer.Tick += (_, _) => { if (IsLoaded) RenderLiveStatus(); else Detach(); };
        }
        RenderLiveStatus();
        _elapsedTimer.Start();
    }

    private void RenderLiveStatus()
    {
        // The job's own terminal text is written synchronously before the flag clears, so a tick never overwrites it.
        if (!_isTranscribing)
        {
            _elapsedTimer?.Stop();
            return;
        }
        if (_isUnloaded || _statusText is null || global::System.Diagnostics.Stopwatch.GetTimestamp() < _statusHoldUntilTicks)
            return;
        _statusText.Text = Helpers.FileTranscriptionStatus.Format(_phase,
            global::System.Diagnostics.Stopwatch.GetElapsedTime(_jobStartedTicks), _decodedFraction);
    }

    private void SetPhase(string phase)
    {
        _phase = phase;
        _decodedFraction = null;
        RenderLiveStatus();
    }

    private void BuildUI()
    {
        // ── Drop zone icon ──────────────────────────────────────────
        var dropIcon = new FontIcon
        {
            Glyph = "\uE896",
            FontSize = 48,
            Foreground = AppTheme.Brush(AppTheme.SubtleText)
        };

        // ── "Drop audio file here" text ─────────────────────────────
        var dropText = new TextBlock
        {
            Text = "Drop audio file here",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 0)
        };

        // ── "or" separator ──────────────────────────────────────────
        var orText = new TextBlock
        {
            Text = "or",
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 12, 0, 12)
        };

        // ── Select file / Cancel — ONE button (UI-3) ────────────────
        //
        // The owner's §91.5 rule is universal, and this surface qualified: during a transcription
        // "Select Audio File" stayed ACTIVE, opened the picker, and then discarded the chosen file
        // on the _isTranscribing guard with only a Warning log. An active control that throws away
        // input is worse than one that has become the action you actually want.
        _actionButton = AppTheme.CreateActionToggleButton("Select audio file", "Cancel transcription");
        _actionButton.Element.HorizontalAlignment = HorizontalAlignment.Center;
        _actionButton.Element.Padding = new Thickness(24, 10, 24, 10);
        _actionButton.Element.Click += async (_, _) =>
        {
            if (_actionButton.IsCancelling)
            {
                // NO arming guard here, deliberately. The onboarding download button morphs to
                // Cancel INSTANTLY under the cursor, which is the accident the guard exists for.
                // This page has no such window: every route to the cancel face goes through a file
                // picker, a drag-and-drop, a size-warning dialog, or a page restore — none of which
                // is a click on THIS button. Guarding here suppressed the user's FIRST deliberate
                // Cancel while a cloud upload was already starting (Codex diff review r4).
                CancelTranscription();
                return;
            }
            await SelectAndTranscribeAsync();
        };
        var selectBtn = _actionButton.Element;

        // ── Supported formats text ──────────────────────────────────
        var formatsText = new TextBlock
        {
            Text = "Supported formats: " + AudioFileProcessor.SupportedFormatsText,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 0)
        };

        // ── Drop zone inner content ─────────────────────────────────
        var dropZoneContent = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { dropIcon, dropText, orText, selectBtn, formatsText }
        };

        // ── Dashed-style drop zone border ───────────────────────────
        // WinUI 3 doesn't support dashed borders natively, so we emulate with
        // a thicker border + larger corner radius on a transparent card look.
        var dropZoneBorder = new Border
        {
            Background = AppTheme.Brush(AppTheme.CardBg),
            BorderBrush = AppTheme.Brush(AppTheme.CardBorderColor),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(48, 56, 48, 56),
            MinHeight = 320,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            AllowDrop = true,
            Child = dropZoneContent
        };

        // Hover highlight brushes for drag-over visual feedback
        var defaultBorderBrush = AppTheme.Brush(AppTheme.CardBorderColor);
        var defaultBackground = AppTheme.Brush(AppTheme.CardBg);
        var highlightBorderBrush = AppTheme.Brush(AppTheme.AccentBlue);
        var highlightBackground = AppTheme.Brush(ColorHelper.FromArgb(20, 0, 122, 255));

        // DragOver: show cursor feedback, highlight the drop zone, clear stale errors
        dropZoneBorder.DragOver += (s, e) =>
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Drop to transcribe";
            e.DragUIOverride.IsCaptionVisible = true;
            dropZoneBorder.BorderBrush = highlightBorderBrush;
            dropZoneBorder.Background = highlightBackground;
            if (!IsLicenseRefusalVisible)
                _statusText!.Text = "";
        };

        // DragLeave: restore default appearance when drag exits the zone
        dropZoneBorder.DragLeave += (s, e) =>
        {
            dropZoneBorder.BorderBrush = defaultBorderBrush;
            dropZoneBorder.Background = defaultBackground;
        };

        // Drop: restore appearance and transcribe the dropped file
        dropZoneBorder.Drop += async (s, e) =>
        {
            dropZoneBorder.BorderBrush = defaultBorderBrush;
            dropZoneBorder.Background = defaultBackground;

            if (e.DataView.Contains(StandardDataFormats.StorageItems))
            {
                var items = await e.DataView.GetStorageItemsAsync();
                var file = items.OfType<Windows.Storage.StorageFile>().FirstOrDefault();
                // TranscribeFileAsync refuses an unsupported type itself (TRN-76).
                if (file != null)
                    await TranscribeFileAsync(file.Path);
            }
        };

        // ── Model display text ──────────────────────────────────────
        _modelText = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 0)
        };

        // ── Progress ring (centered, hidden by default) ─────────────
        _progress = new ProgressRing
        {
            IsActive = false,
            Width = 36,
            Height = 36,
            Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 0)
        };

        // The old separate Cancel button is gone (UI-3) — the action button above carries both
        // faces. Nothing else referenced it, so removing it removes a second source of truth.

        // ── Status text ─────────────────────────────────────────────
        _statusText = new TextBlock
        {
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center,
            // A provider's own error text can be longer than the page is wide.
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        // SET-6: on its own line, because the licence refusal is told apart by the link in the status text.
        var statusLinkHost = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        _statusText.RegisterPropertyChangedCallback(TextBlock.TextProperty, (_, _) =>
        {
            statusLinkHost.Children.Clear();
            if (StatusLink(_statusText.Text) is { } link) statusLinkHost.Children.Add(AppTheme.CreateActionLink(link.Text, link.Open));
        });

        // ── Result text inside a card ───────────────────────────────
        _resultText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            IsTextSelectionEnabled = true
        };

        _sourceText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        _lostPartsText = new TextBlock
        {
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap
        };
        _transcribeAgainButton = AppTheme.CreateSecondaryButton("Transcribe again", async (_, _) => await TranscribeAgainAsync());
        _lostPartsArea = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(0, 12, 0, 0),
            Visibility = Visibility.Collapsed,
            Children = { _lostPartsText, _transcribeAgainButton }
        };

        // What can be done with the transcript; above the text, so a long one does not push it off screen.
        _copyButton = AppTheme.CreateSecondaryButton(CopyButtonLabel, async (_, _) =>
        {
            if (FileTranscript.Current is { } transcript)
                await CopyToClipboardAsync(_copyButton, transcript.Text, transcript.MarkSaved);
        });
        var saveButton = AppTheme.CreateSecondaryButton("Save as text", async (_, _) =>
        {
            if (FileTranscript.Current is { } transcript)
                await SaveAsTextAsync(transcript, transcript.SuggestedFileName, transcript.SaveTextAsync);
        });
        _historyButton = AppTheme.CreateSecondaryButton("Save to History", async (_, _) => await SaveToHistoryAsync());
        var discardButton = AppTheme.CreateSecondaryButton("Discard", async (_, _) => await DiscardAsync());
        var actions = new Controls.FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(0, 12, 0, 12),
            Children = { _copyButton, saveButton, _historyButton, discardButton }
        };

        var resultCardContent = new StackPanel
        {
            Children = { _sourceText, _lostPartsArea, actions, BuildEnhancementRow(), _destinationText!, BuildEnhancedArea(), _resultText }
        };

        var resultCard = AppTheme.CreateCard(resultCardContent);
        resultCard.Visibility = Visibility.Collapsed;
        resultCard.Margin = new Thickness(0, 16, 0, 0);

        // Keep a reference so we can show/hide the card
        _resultCard = resultCard;

        // ── Speaker Diarization toggle (only for file transcription) ──
        var diarizationToggle = AppTheme.CreateToggleSetting(
            "Label speakers",
            "Adds a speaker number before each person's text (Deepgram and ElevenLabs only)",
            _settings.GetBool(AppDefaults.IsDiarizationEnabled, false),
            v => _settings.SetBool(AppDefaults.IsDiarizationEnabled, v));
        diarizationToggle.Margin = new Thickness(0, 16, 0, 0);

        var autoCopyToggle = AppTheme.CreateToggleSetting(
            "Copy automatically",
            "Copies the transcript to the clipboard when it's ready",
            _settings.GetBoolDefaulted(AppDefaults.AutoCopyFileTranscript),
            v => _settings.SetBool(AppDefaults.AutoCopyFileTranscript, v));
        autoCopyToggle.Margin = new Thickness(0, 16, 0, 0);

        // ── Page layout ─────────────────────────────────────────────
        var pageContent = new StackPanel
        {
            MaxWidth = 640,
            HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                AppTheme.CreatePageHeader("Transcribe File", centered: true),
                dropZoneBorder,
                diarizationToggle,
                autoCopyToggle,
                _modelText,
                _progress,
                _statusText,
                statusLinkHost,
                resultCard
            }
        };

        AppTheme.SetPageScrollContent(this, pageContent);
    }

    /// <summary>SET-6: where a status that names a page or a switch leads; null for every other text.</summary>
    internal static (string Text, Action Open)? StatusLink(string status) => PillPageLink.ActionFor(status) switch
    {
        _ when status == FileTranscript.HistoryStatus(RowWriteDisposition.Disabled, null) =>
            ("Open the setting", () => App.MainWindowInstance?.NavigateToSetting(SettingsIndex.EnableHistory)),
        Models.Enums.PillMessageAction.OpenModelsPage => ("Open Models", () => App.MainWindowInstance?.NavigateToPage("models")),
        Models.Enums.PillMessageAction.OpenEnhancementPage => ("Open AI Enhancement", () => App.MainWindowInstance?.NavigateToPage("enhancement")),
        _ => null,
    };

    private Border? _resultCard;

    private Controls.FlowPanel BuildEnhancementRow()
    {
        (_enhancements, var selected) = _enhancer.Rows(FileTranscript.Current);
        _enhancementBox = new ComboBox { MinWidth = 220 };
        AutomationProperties.SetName(_enhancementBox, "Enhancement");
        AppTheme.AllowParentScroll(_enhancementBox);
        foreach (var prompt in _enhancements)
            _enhancementBox.Items.Add(new ComboBoxItem { Content = prompt.Title });
        _enhancementBox.SelectedIndex = selected;
        _enhancementBox.SelectionChanged += (_, _) => ShowDestination();

        _enhanceButton = AppTheme.CreateActionToggleButton("Run enhancement", "Cancel");
        _enhanceButton.Element.Click += async (_, _) => await EnhanceAsync();

        _destinationText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 12)
        };
        return new Controls.FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8, Children = { _enhancementBox, _enhanceButton.Element } };
    }

    private StackPanel BuildEnhancedArea()
    {
        _enhancedTitle = SectionTitle("");
        _copyEnhancedButton = AppTheme.CreateSecondaryButton(CopyButtonLabel, async (_, _) =>
        {
            if (FileTranscript.Current?.Enhanced is { } enhanced)
                await CopyToClipboardAsync(_copyEnhancedButton, enhanced.Text, enhanced.MarkSaved);
        });
        AutomationProperties.SetName(_copyEnhancedButton, "Copy the enhanced text to the clipboard");
        var saveButton = AppTheme.CreateSecondaryButton("Save as text", async (_, _) =>
        {
            if (FileTranscript.Current is { Enhanced: { } enhanced } transcript)
                await SaveAsTextAsync(transcript, transcript.SuggestedNameFor(enhanced), enhanced.SaveTextAsync);
        });
        AutomationProperties.SetName(saveButton, "Save the enhanced text as text");
        _enhancedText = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            IsTextSelectionEnabled = true,
            Margin = new Thickness(0, 0, 0, 16)
        };
        return _enhancedArea = new StackPanel
        {
            Visibility = Visibility.Collapsed,
            Children =
            {
                _enhancedTitle,
                new Controls.FlowPanel
                {
                    HorizontalSpacing = 8,
                    VerticalSpacing = 8,
                    Margin = new Thickness(0, 8, 0, 12),
                    Children = { _copyEnhancedButton, saveButton }
                },
                _enhancedText,
                SectionTitle("Transcript")
            }
        };

        static TextBlock SectionTitle(string text) => new()
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap
        };
    }

    /// <summary>TRN-115: runs the chosen enhancement on the transcript, or stops the one running.</summary>
    private async Task EnhanceAsync()
    {
        if (FileTranscript.Current is not { } transcript) return;
        if (transcript.StopEnhancing is { } stop)
        {
            // The second half of a double click on "Run enhancement" is not a cancel.
            if (ActionToggleCore.CancelTapIsArmed(TimeSpan.FromMilliseconds(Environment.TickCount64 - _enhanceStartedTicks),
                    ActionToggleCore.ArmingWindow(NativeInterop.GetDoubleClickTime())))
                stop();
            return;
        }
        if (SelectedEnhancement is not { } prompt) return;
        if (!LicenseGate.Allows(_license, out var blockedMessage, out _))
        {
            ShowLicenseRefusal(blockedMessage);
            return;
        }
        if (transcript.Enhanced is { IsSaved: false }
            && !await ConfirmDiscardingAsync("Discard the enhanced text?", "It hasn't been saved.")) return;
        // The question waits without bound.
        if (_isTranscribing || transcript.IsEnhancing || !ReferenceEquals(FileTranscript.Current, transcript)) return;

        _enhanceStartedTicks = Environment.TickCount64;
        var run = _enhancer.RunAsync(transcript, prompt);
        ReportOn(transcript, $"Enhancing with {prompt.Title}...");
        ReportOn(transcript, await run);
    }

    /// <summary>Refresh the model line: the running job's line, else current settings (via RefreshFromStaticState).</summary>
    internal void UpdateModelDisplay()
    {
        var selectedModel = _settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel);
        var enhancementOn = _settings.GetBool(AppDefaults.AiEnhancementEnabled, false);
        _modelText!.Text = AudioTranscribeLanguage.ShownLine(
            _activeJobLine, selectedModel, enhancementOn, _activePrompt(), _settings.GetString(AppDefaults.SelectedLanguage, "auto"));
    }

    /// <summary>TRN-117: a lookup that fails offers no local model; it never ends the job.</summary>
    private string? FindLocalModelInsteadOf(string cloudModel, string language)
    {
        try
        {
            return _installedModelInsteadOf(cloudModel, language);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Could not look up an installed model for a file too large for the cloud");
            return null;
        }
    }

    /// <summary>
    /// Cancel the in-flight transcription. Does NOT reset UI directly --
    /// the OperationCanceledException catch block and finally block in
    /// TranscribeFileAsync handle all UI cleanup.
    /// </summary>
    private void CancelTranscription()
    {
        Logger.Information("User requested transcription cancellation");
        _cts?.Cancel();
    }

    /// <summary>
    /// Copy the transcript or its enhanced text to the clipboard.
    /// Uses the Win32 clipboard API via ClipboardService for consistency
    /// with the rest of the app.
    /// </summary>
    private async Task CopyToClipboardAsync(Button? button, string text, Action markSaved)
    {
        // Claimed BEFORE the first await: SetClipboardAsync can wait on the clipboard write lease
        // (a background image copy holds it), and a transcription started meanwhile owns the
        // status line and the button — a copy that resumes after that must not stamp its verdict
        // on a result it was never clicked for (Codex diff r2).
        var generation = ++_copyFeedbackGeneration;
        var copied = await _clipboard.SetClipboardAsync(text);
        if (copied)
        {
            markSaved();
            Logger.Information("Transcription result copied to clipboard ({Length} chars)", text.Length);
        }
        else
            Logger.Warning("Failed to copy transcription result to clipboard");
        if (_isUnloaded || generation != _copyFeedbackGeneration) return;
        // LIC-43: the button's own face reports the copy, so a licence refusal keeps the line.
        if (!IsLicenseRefusalVisible)
        {
            // Kept too, or a failed save's message comes back after a page change.
            _statusText!.Text = _lastStatus = copied
                ? "Copied to clipboard."
                : "Could not copy to clipboard. Try selecting the text below and copying it manually.";
        }

        // The button's own face carries the verdict (owner, 2026-09-21), and it
        // branches on the RESULT for the reason History's copy glyph does: "Copied" on a failed
        // copy is a silent lie. The width is held across the swap so the button does not shift.
        RestoreCopyButtonFaces();
        if (button?.Content is not TextBlock label) return;
        button.MinWidth = button.ActualWidth;
        label.Text = copied ? "✓ Copied" : "Couldn't copy";
        label.Foreground = AppTheme.Brush(copied ? AppTheme.AccentGreenText : AppTheme.FailureText);
        await Task.Delay(1200);
        if (_isUnloaded || generation != _copyFeedbackGeneration) return;
        RestoreCopyButtonFaces();
    }

    /// <summary>The Copy buttons' resting face — label, colour, and no held width.</summary>
    private void RestoreCopyButtonFaces()
    {
        foreach (var button in new[] { _copyButton, _copyEnhancedButton })
        {
            if (button?.Content is not TextBlock label) continue;
            label.Text = CopyButtonLabel;
            label.Foreground = AppTheme.Brush(AppTheme.TextSecondary);
            button.MinWidth = 0;
        }
    }

    private async Task SaveAsTextAsync(FileTranscript transcript, string suggestedName, Func<string, Task> save)
    {
        try
        {
            var path = await FilePickers.PickSaveFileAsync(suggestedName, "Text file", ".txt");
            if (path is null) return;
            await save(path);
            ReportOn(transcript, "Saved as text.");
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "File transcript save");
            ReportOn(transcript, "Couldn't save the file. Try another folder.");
        }
    }

    private async Task SaveToHistoryAsync()
    {
        if (FileTranscript.Current is not { } transcript) return;
        if (await transcript.SaveToHistoryAsync(_historyWriter) is not { } disposition) return;
        ReportOn(transcript, FileTranscript.HistoryStatus(disposition, FileTranscript.RetentionMinutes(_settings)));
    }

    /// <summary>The outcome of a save on whichever page instance is showing; dropped once another file runs or replaced the transcript.</summary>
    private static void ReportOn(FileTranscript transcript, string message)
    {
        if (_isTranscribing || !ReferenceEquals(FileTranscript.Current, transcript)) return;
        _lastStatus = message;
        TranscriptionStateChanged?.Invoke();
    }

    private async Task DiscardAsync()
    {
        var transcript = FileTranscript.Current;
        if (!await ConfirmDiscardAsync() || !ReferenceEquals(FileTranscript.Current, transcript)) return;
        FileTranscript.Current = null;
        ++_copyFeedbackGeneration;
        RestoreCopyButtonFaces();
        _resultText!.Text = "";
        _lastStatus = "";
        TranscriptionStateChanged?.Invoke();
    }

    /// <summary>TRN-104b: the page's own root, or the window's once the user has left the page.</summary>
    private XamlRoot? DialogRoot => this.XamlRoot ?? App.MainWindowInstance?.Content?.XamlRoot;

    /// <summary>True when no unsaved transcript would be lost, or the user agreed to lose it; Escape keeps it.</summary>
    private async Task<bool> ConfirmDiscardAsync()
    {
        if (!FileTranscript.HasUnsaved) return true;
        return await ConfirmDiscardingAsync("Discard this transcript?", FileTranscript.UnsavedWarning);
    }

    private async Task<bool> ConfirmDiscardingAsync(string title, string warning)
    {
        if (DialogRoot is not { } root) return false;
        var dialog = AppDialog.Confirm(title, warning, "Discard", destructive: true, root);
        // Waits for an open dialog instead of skipping, which would drop the picked file without a word.
        return await DialogLease.MainWindow.ShowAsync(dialog, title, wait: true) == ContentDialogResult.Primary;
    }

    private async Task SelectAndTranscribeAsync()
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        foreach (var ext in AudioFileProcessor.SupportedExtensions)
            picker.FileTypeFilter.Add(ext);
        picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.MusicLibrary;

        var mainWindow = App.MainWindow;
        if (mainWindow == null) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(mainWindow);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file == null) return;

        await TranscribeFileAsync(file.Path);
    }

    /// <summary>TRN-120: runs the shown transcript's file again, on the speech model selected now.</summary>
    private async Task TranscribeAgainAsync()
    {
        if (FileTranscript.Current is not { SourcePath: { } path } transcript) return;
        var jobId = _jobId;
        AppTheme.SetButtonEnabled(_transcribeAgainButton!, false);
        try
        {
            // Checked before the discard question, so a moved file never costs the transcript; off the UI thread because a network path can hang.
            var found = await Task.Run(() => global::System.IO.File.Exists(path));
            // The user may have left the page, started another file, or discarded or replaced the transcript, during the check.
            if (_isUnloaded || jobId != _jobId || !ReferenceEquals(FileTranscript.Current, transcript)) return;
            if (!found)
            {
                _statusText!.Text = "Couldn't find the audio file.";
                return;
            }
            await TranscribeFileAsync(path);
        }
        finally
        {
            AppTheme.SetButtonEnabled(_transcribeAgainButton!, true);
        }
    }

    private async Task TranscribeFileAsync(string filePath, bool discardAgreed = false)
    {
        // Prevent concurrent transcriptions (e.g. rapid double-drop)
        if (_isTranscribing)
        {
            Logger.Warning("Transcription already in progress, ignoring drop");
            // UI-3 review: the refusal used to be LOG-ONLY, so "Select Audio File" stayed active
            // during a transcription, opened the picker, took the user's choice — and dropped it
            // silently. An active control that discards input is worse than a disabled one; say so.
            if (_statusText is not null)
            {
                // TRN-72: held for a few seconds so the next timer tick does not replace it at once.
                _statusHoldUntilTicks = global::System.Diagnostics.Stopwatch.GetTimestamp()
                    + 4 * global::System.Diagnostics.Stopwatch.Frequency;
                _statusText.Text = "Already transcribing — cancel the current file first.";
            }
            return;
        }

        // LIC-43: the dictation gate, before any state changes, for the picker and the drop zone alike.
        if (!LicenseGate.Allows(_license, out var blockedMessage, out _))
        {
            Logger.Information("File transcription blocked by license gate: {Message}", blockedMessage);
            ShowLicenseRefusal(blockedMessage);
            return;
        }

        // TRN-76: refused here, before any state changes, for every entry point — the drop zone and
        // the picker (whose filter a typed file name gets past). The converter keeps its own guard as
        // the backstop; this check is what keeps the refusal out of the failure log.
        if (!AudioFileProcessor.IsSupportedFormat(filePath))
        {
            Logger.Information("File transcription refused: unsupported file type {Extension}",
                global::System.IO.Path.GetExtension(filePath));
            _statusText!.Text = UnsupportedFormatMessage;
            return;
        }

        // PRV-7: refused before the conversion; LocalOnlyHandler checks again at the upload.
        if (LocalOnlyMode.IsOn(_settings)
            && Models.CloudModels.IsCloudModel(_settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel)))
        {
            Logger.Information("File transcription refused: Local only is on and the speech model is a cloud model");
            _statusText!.Text = LocalOnlyMode.PickModelMessage;
            return;
        }

        // Update-apply gate (UPD-1 Phase 3): refuse a new file transcription while an update is being
        // applied — it would be interrupted by the restart.
        if (App.IsExclusiveMaintenanceActive())
        {
            Logger.Information("File transcription blocked: an update is being applied.");
            _statusText!.Text = "Update in progress — please wait before transcribing";
            return;
        }

        // TRN-104b: asked only for a file that would start; a yes runs every check above again, because the question waits without bound.
        if (!discardAgreed && FileTranscript.HasUnsaved)
        {
            // TRN-120: the yes covers only the transcript asked about; one that arrived while the question waited gets its own.
            var asked = FileTranscript.Current;
            if (await ConfirmDiscardAsync()) await TranscribeFileAsync(filePath, discardAgreed: ReferenceEquals(FileTranscript.Current, asked));
            return;
        }

        // TRN-49: file transcription is real work too — without this, a first-launch file
        // transcribe queues behind the Whisper warm decode's model lock (up to the full compile)
        // and shares CPU/RAM with the warm Parakeet child (self-review, regression lens). Same
        // session-permanent cancel recording admission uses.
        GpuWarmup.Instance.Cancel(GpuWarmupCancelReason.AudioTranscribe);
        Services.Transcription.SpeechSpeedCheck.Current?.CancelForUserWork();

        // Create a fresh CTS for this transcription
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _isTranscribing = true;
        // TRN-104b: still unsaved here means the user agreed to discard it; a saved one stays until this job has a new one.
        if (FileTranscript.HasUnsaved) FileTranscript.Current = null;
        _lastStatus = null;
        var ct = _cts.Token;
        var jobId = ++_jobId;
        _jobStartedTicks = global::System.Diagnostics.Stopwatch.GetTimestamp();
        _statusHoldUntilTicks = 0;

        _progress!.IsActive = true;
        SetTranscribing(true);
        _phase = "Converting audio...";
        _decodedFraction = null;
        _statusText!.Text = Helpers.FileTranscriptionStatus.Format(_phase, TimeSpan.Zero, null);
        StartElapsedTimer();
        _resultText!.Text = "";
        _resultCard!.Visibility = Visibility.Collapsed;
        // The copy verdict belongs to the result it was clicked for: a transcription started
        // inside the 1.2 s flip must not re-show the button still reading "✓ Copied" for a
        // result nobody copied (Codex diff r1). Bumping the generation retires the pending
        // revert; restoring here puts the resting face back before the button can reappear.
        ++_copyFeedbackGeneration;
        RestoreCopyButtonFaces();

        // Phase 1: Transcription — errors here are file/model problems.
        string? transcribedText = null;
        string? wavPath = null;
        var licenseRefused = false;
        try
        {
            // TRN-118: the model and language are read before the conversion, so a change made during it does not reach this job.
            // Canonicalize (PRM-3): a retired or oddly-cased persisted name must
            // classify as its cloud successor — an exact lookup would treat it as a
            // local model and refuse with "not downloaded" (Codex diff review).
            var selectedModel = Models.CloudModels.Canonicalize(
                _settings.GetString(AppDefaults.SelectedModelName, AppDefaults.DefaultWhisperModel));
            var cloudModel = Models.CloudModels.Models.FirstOrDefault(m => m.Name == selectedModel);
            var isCloudModel = cloudModel != null;

            // Resolved ONCE, before preparation, and used for BOTH prepare and transcribe below.
            //
            // It was previously resolved here and then the RAW setting was re-read at the transcribe
            // call — so an English-only model prepared as `en` and then transcribed as `nl`, making
            // WhisperTranscriptionService rebuild its processor under the language the prepare step
            // had already ruled out, and rebuild again on the next recording. That is precisely the
            // prepare-vs-transcribe disagreement this helper exists to prevent, reintroduced one
            // file over; a diff reviewer caught it twice, in two different places.
            // The REQUESTED language is kept beside the effective one: the filler stage below gates
            // on what the user asked for (Parakeet's effective language is always `auto`, which
            // would re-apply the English list to a German file — the live-dictation site has the
            // same split, and this page mirrors it).
            // TRN-73: the same resolution the page's "Language:" line shows.
            var enhancementOn = _settings.GetBool(AppDefaults.AiEnhancementEnabled, false);
            var (requestedLanguage, effectiveLanguage) = AudioTranscribeLanguage.Resolve(
                selectedModel, enhancementOn, _activePrompt(), _settings.GetString(AppDefaults.SelectedLanguage, "auto"));
            _activeJobLine = AudioTranscribeLanguage.DisplayLine(selectedModel, requestedLanguage);

            // Convert to WAV. The token IS threaded (AUD-9): the decode checks it every second of
            // output (TRN-80), the normalization after it too, and a cancelled call deletes its
            // conversion rather than stranding it in the recordings root.
            wavPath = await _processor.ConvertToWavAsync(filePath, ct);

            ct.ThrowIfCancellationRequested();

            // Warn if the upload exceeds the cloud provider's known file size limit
            if (isCloudModel)
            {
                var uploadSize = await CloudUploadLimit.UploadBytesAsync(cloudModel!.Provider, wavPath, ct);
                if (CloudUploadLimit.Exceeds(cloudModel.Provider, uploadSize))
                {
                    var limitMB = CloudUploadLimit.LimitMB(cloudModel.Provider);
                    _progress!.IsActive = false;
                    SetTranscribing(false);
                    // TRN-72: the line stays still while the dialog waits for the user.
                    _statusHoldUntilTicks = long.MaxValue;
                    var sizeMB = uploadSize / (1024.0 * 1024.0);
                    // TRN-117: asked with this job's language, which a prompt can set apart from the app's.
                    var localModel = FindLocalModelInsteadOf(selectedModel, requestedLanguage);
                    var dialog = AppDialog.Confirm("File may be too large",
                        $"The converted audio is {sizeMB:F0} MB; {cloudModel.Provider} accepts up to {limitMB} MB, so this will likely fail. " +
                        (localModel == null
                            ? "Deepgram and ElevenLabs accept larger files."
                            : $"{ModelDisplayName.Resolve(localModel)} runs on this PC and has no size limit."),
                        "Try anyway", destructive: false, DialogRoot!);
                    if (localModel == null)
                    {
                        // A warning: Enter cancels, as before.
                        dialog.DefaultButton = ContentDialogButton.Close;
                    }
                    else
                    {
                        dialog.PrimaryButtonText = "Use local model";
                        dialog.SecondaryButtonText = "Try anyway";
                    }
                    ContentDialogResult choice;
                    try
                    {
                        choice = await DialogLease.MainWindow.ShowAsync(dialog, "File may be too large");
                    }
                    finally
                    {
                        _statusHoldUntilTicks = 0;
                    }
                    if (choice == ContentDialogResult.None)
                    {
                        _statusText!.Text = "";
                        return;
                    }
                    // LIC-43: the dialog waits without bound, so the licence is checked again before the upload.
                    if (!LicenseGate.Allows(_license, out var blockedAfterWarning, out _))
                    {
                        Logger.Information("File transcription blocked by license gate: {Message}", blockedAfterWarning);
                        licenseRefused = true;
                        ShowLicenseRefusal(blockedAfterWarning);
                        return;
                    }
                    if (localModel != null && choice == ContentDialogResult.Primary)
                    {
                        // TRN-117: this job only; the selected model in the settings stays as it is.
                        selectedModel = localModel;
                        cloudModel = null;
                        isCloudModel = false;
                        effectiveLanguage = AudioTranscribeLanguage.EffectiveFor(selectedModel, requestedLanguage);
                        _activeJobLine = AudioTranscribeLanguage.DisplayLine(selectedModel, requestedLanguage);
                        TranscriptionStateChanged?.Invoke();
                    }
                    _progress!.IsActive = true;
                    SetTranscribing(true);
                }
            }

            var prepareLanguage = effectiveLanguage == "auto" ? null : effectiveLanguage;
            if (!isCloudModel)
            {
                SetPhase("Loading model...");
                // Same model constraint the recording path applies: an English-only model cannot
                // honour another language, and preparing it with one costs a rebuild for nothing.
                var prepared = await _localModels.PrepareWithReportAsync(selectedModel, prepareLanguage, ct);
                var outcome = prepared.Outcome;
                if (outcome == PrepareOutcome.NotDownloaded)
                {
                    _statusText.Text = $"Model '{ModelDisplayName.Resolve(selectedModel)}' is not downloaded. Please download it from the Models page.";
                    return;
                }
                if (outcome == PrepareOutcome.UnknownModel)
                {
                    // New outcome (Parakeet 1/3): a selected model no runtime serves. Deliberately
                    // does not interpolate the stored name — settings import validates that field
                    // only as a string, so it can carry control or bidi characters, and this is a
                    // page the user reads to decide what to do next. ONB-6: the shared message.
                    Logger.Warning("Audio file transcription failed, selected speech model unknown");
                    _statusText.Text = Helpers.UnusableModelSelection.PillMessage;
                    return;
                }
                if (outcome == PrepareOutcome.Unavailable)
                {
                    // Parakeet 3/3: the runtime owns this model but cannot run it here — compiled
                    // out, or unsupported on this CPU. Handled explicitly because everything past
                    // these guards falls through to transcription, which would then fail inside the
                    // engine rather than saying so here. Worded per cause since 2026-10-17 — the
                    // same sentence the recording pill shows (EngineUnavailableMessage).
                    _statusText.Text = EngineUnavailableMessage.For(prepared.Report?.Cause);
                    return;
                }
            }

            ct.ThrowIfCancellationRequested();

            SetPhase("Transcribing...");

            // Transcribe — pass vocabulary hints, language, and diarization to all providers.
            // The EXACT model prepared above is passed in: GetService() with no argument re-reads
            // Settings, which could route to a different model than the one just loaded.
            var transcriber = _registry.GetService(selectedModel);
            var language = effectiveLanguage;      // the SAME value the model was prepared with
            var vocabContext = await _customVocabulary.GetVocabularyContextAsync(ct);
            var hints = Models.TranscriptionHints.FromTerms(vocabContext.Terms);
            var diarize = _settings.GetBool(AppDefaults.IsDiarizationEnabled, false)
                && isCloudModel
                && (cloudModel!.Provider is Models.Enums.ModelProvider.Deepgram
                    or Models.Enums.ModelProvider.ElevenLabs);
            // NET-1: one automatic retry on a connect-phase failure (nothing uploaded, so a
            // replay is provably safe). The notice is THIS page's status line, not the recorder
            // pill — a shared notice route would surface a recording pill for file work.
            // TRN-72: a local engine reports the share of the audio it has decoded; a cloud request has no such figure.
            var decodedProgress = new Progress<double>(fraction =>
            {
                if (jobId == _jobId && _isTranscribing) _decodedFraction = fraction;
            });
            var lostChunks = 0;
            // TRN-120: the ordinary decode, also saying how many parts came back empty; a repeated decode replaces the count.
            async Task<string> DecodeNotingLossAsync(Services.Transcription.IDecodeLossReportingTranscriber engine, CancellationToken token)
            {
                var decode = await engine.TranscribeReportingLossAsync(wavPath, token, decodedProgress);
                lostChunks = decode.LostChunks;
                return decode.Text;
            }
            transcribedText = await Helpers.OperationTiming.TimeTranscriptionAsync(selectedModel, wavPath,
                () => Services.Transcription.TranscriptionConnectRetry.ExecuteAsync(
                    token => transcriber is Services.Transcription.IDecodeLossReportingTranscriber lossReporting
                        ? _localModels.TranscribePreparedAsync(selectedModel, prepareLanguage,
                            t => DecodeNotingLossAsync(lossReporting, t), token)
                        : transcriber is Services.Transcription.IProgressReportingTranscriber reporting
                        ? _localModels.TranscribePreparedAsync(selectedModel, prepareLanguage,
                            t => reporting.TranscribeAsync(wavPath, language, hints, diarize, selectedModel, decodedProgress, t), token)
                        : transcriber.TranscribeAsync(wavPath, language, hints, diarize, token),
                    onRetrying: () =>
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (jobId != _jobId || !_isTranscribing) return;
                            SetPhase("Poor connection — retrying...");
                        });
                        return Task.CompletedTask;
                    },
                    ct),
                ct);
            ct.ThrowIfCancellationRequested(); // TRN-130: a cancel that lands after the decode ended still drops its text
            // Same raw-output trace as the live pipeline (MainViewModel) — "(file)"
            // marks the Audio Transcribe page's file mode.
            Helpers.PromptTraceLog.WriteOutput(Helpers.PromptTraceOp.FileTranscriptionOutput,
                new Helpers.TraceMeta(Model: selectedModel),
                $"transcription output (file) · {selectedModel}", transcribedText);

            // Phase 2: the same text pipeline as a dictation (TRN-74).
            var text = _textPipeline.Run(transcribedText ?? "", requestedLanguage);

            // Phase 3: keep the result, before the clipboard can fail. The page shows it once the job has
            // ended (RefreshFromStaticState), so no button acts on it while the job still runs.
            var audioSeconds = Helpers.OperationTiming.TryReadWavSeconds(wavPath);
            if (!string.IsNullOrEmpty(text))
            {
                FileTranscript.Current = new FileTranscript
                {
                    Text = text,
                    RawText = transcribedText ?? text,
                    SourceName = global::System.IO.Path.GetFileName(filePath),
                    ModelName = selectedModel,
                    Language = requestedLanguage,
                    AudioSeconds = audioSeconds ?? 0,
                    LostChunks = lostChunks,
                    SourcePath = filePath,
                };
                if (lostChunks > 0)
                    Logger.Warning("File transcription finished with {LostChunks} chunk(s) decoded empty (TRN-120)", lostChunks);
            }

            // Phase 5: Copy to clipboard — don't auto-paste because VoiceWink itself has focus.
            // The user can Ctrl+V into their target app, or use the "Copy" button above the result.
            //
            // NOTHING TO COPY MEANS DON'T TOUCH THE CLIPBOARD. SetClipboardAsync calls
            // EmptyClipboard() first, so passing "" does not write nothing — it ERASES whatever the
            // user had, and then reports "0 characters (copied to clipboard)". The content
            // guard in TextPipelineRunner made this reachable where it previously was not: it converts a
            // punctuation-only result to empty, so a near-silent file would have destroyed the
            // user's clipboard as a side effect of the fix that was meant to protect it (Codex diff
            // review r3). Guarding a destructive call is the point of the guard, not an extra.
            // TRN-118: the job's own model; the "Model:" line above previews the next file.
            var done = $"Done with {ModelDisplayName.Resolve(selectedModel)}";
            if (string.IsNullOrEmpty(text))
            {
                _statusText.Text = $"{done} — no speech detected";
                Logger.Information("File transcription produced no content; clipboard left untouched");
            }
            else if (!_settings.GetBoolDefaulted(AppDefaults.AutoCopyFileTranscript))
            {
                _statusText.Text = $"{done} — {text.Length} characters";
            }
            // Copied on completion without a click, so marked like a paste (A42 D4, Codex plan r1 A1).
            else if (await _clipboard.SetClipboardForPasteAsync(text))
            {
                _statusText.Text = $"{done} — {text.Length} characters (copied to clipboard)";
            }
            else
            {
                _statusText.Text = $"{done} — {text.Length} characters";
                Logger.Warning("Failed to copy audio transcription result to clipboard");
            }

            // TRN-72: the whole job's wait, conversion and model load included; never the text.
            Logger.Information(
                "File transcription finished: {AudioSeconds:l} of audio, {Provider:l} {Model}, {ElapsedMs} ms in all",
                audioSeconds is { } seconds
                    ? seconds.ToString("F1", global::System.Globalization.CultureInfo.InvariantCulture) + "s"
                    : "unknown length",
                cloudModel?.Provider.ToString() ?? "local", selectedModel,
                (long)global::System.Diagnostics.Stopwatch.GetElapsedTime(_jobStartedTicks).TotalMilliseconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Logger.Information("Audio file transcription cancelled by user");
            _statusText.Text = "Transcription cancelled.";
        }
        catch (OperationCanceledException ex)
        {
            // HttpClient timeout throws TaskCanceledException (subclass of OperationCanceledException)
            // when the request exceeds the configured timeout.
            //
            // LOG-1 shape (NET-6). This catch is UNFILTERED, but what actually reaches it is one
            // thing: the cloud transcription client's HttpClient.Timeout, a TaskCanceledException.
            // A first draft claimed the parakeet-local deadline and the CPU-fallback chunk budget
            // land here too; they do not — both are swallowed into typed failure results well
            // before this frame (opus self-review, traced). So {ErrorType} is a constant today and
            // is kept for LOG-1's house shape, and because an unfiltered arm can gain a source
            // later without anyone revisiting this line. LogFileTranscriptionFailure 80-odd lines
            // below already logs this exact shape for HttpRequestException and TimeoutException;
            // the two arms of one failure surface disagreed until now.
            Logger.Warning("Audio file transcription timed out: {ErrorType}: {ErrorMessage}",
                ex.GetType().Name, ex.Message);
            _statusText.Text = "Transcription timed out. The file may be too large for the selected provider.";
        }
        catch (Exception ex)
        {
            LogFileTranscriptionFailure(ex);

            // TRN-70: this fallback used to name a cause it does not know — "Please check the file
            // format and try again." for EVERY failure it had no arm for, including a network drop,
            // a provider 5xx and a 401. Two unrelated slices had already paid one `catch` each just
            // to get past that sentence (ENH-15's malformed-key arm and TRN-64's GPU refusal, whose
            // structured log fields now live in LogFileTranscriptionFailure); the network case was
            // the third and still landed on it. A fourth arm would have been guard N+1, so the
            // fallback stops diagnosing instead.
            //
            // `wavPath` is assigned ONLY by a COMPLETED ConvertToWavAsync, so null here means the
            // conversion did not complete — almost always the READ of the file (a failed write of the
            // converted copy, e.g. a full disk, lands here too), so it gets a file-shaped message. Everything
            // past the conversion is a transcription failure and takes the pipeline's own copy.
            // TRN-71: the read message names no cause — a moved file, a denied open or an offline cloud file land here as well as a bad one.
            //
            // DescribeTranscriptionFailure is the repo's SINGLE definition of that copy — pure,
            // internal, and test-pinned (MainViewModelGateTests), including the SEC-1 rule that a
            // provider's 401 body never reaches a user-visible surface. Reused rather than copied:
            // a local switch here would be a second definition to keep in step, and the duplicate
            // is what would drift. Deliberately NOT extracted out of MainViewModel — that move is a
            // refactor this card does not need, and the method is already pure and internal.
            _statusText.Text = wavPath is null
                ? "Couldn't read this audio file."
                : ViewModels.MainViewModel.DescribeTranscriptionFailure(ex);
        }
        finally
        {
            _isTranscribing = false;
            _activeJobLine = null;
            // LIC-43: a licence refusal stays off the snapshot, so a page rebuilt after activation never shows it.
            _lastStatus = licenseRefused ? null : _statusText?.Text;
            _progress.IsActive = false;
            SetTranscribing(false);
            _cts?.Dispose();
            _cts = null;
            // Snapshot updated — let the currently-displayed instance (which may not be
            // this one) refresh its UI now instead of at its next navigation (F27).
            TranscriptionStateChanged?.Invoke();

            // Clean up converted WAV temp file
            if (wavPath != null)
            {
                try { File.Delete(wavPath); }
                catch { /* file in use or already gone */ }
            }
        }
    }

    /// <summary>LIC-43: the refusal on the status line, its "open the License page" tail a link; any later Text write replaces it.</summary>
    private void ShowLicenseRefusal(string message)
    {
        if (_statusText is null) return;
        // LIC-43: a copy still waiting on the clipboard must not overwrite the refusal when it resumes.
        ++_copyFeedbackGeneration;
        RestoreCopyButtonFaces();
        var (lead, linkText) = LicenseGate.SplitForLink(message);
        _statusText.Text = ""; // SET-6: also takes away the link of the status before it
        _statusText.Inlines.Clear();
        _statusText.Inlines.Add(new Run { Text = lead });
        if (linkText is null) return;
        var link = new Hyperlink { Foreground = AppTheme.Brush(AppTheme.AccentBlueText) };
        link.Inlines.Add(new Run { Text = linkText });
        link.Click += (_, _) => _openLicensePage();
        _statusText.Inlines.Add(link);
    }

    /// <summary>
    /// Log level and detail for a failed file transcription (TRN-70).
    /// </summary>
    /// <remarks>
    /// <para><b>This is the half of the deleted catch arms that was never about copy.</b> ENH-15's
    /// and TRN-64's arms each did two jobs: dodge a fallback sentence that blamed the file format,
    /// and log their own structured fields at Warning so Sentry does not take one event per attempt
    /// (a malformed stored key repeats until it is re-entered; a GPU refusal repeats until a
    /// restart). The copy half is gone — the fallback no longer needs dodging — and the log half
    /// lives here, fields intact.</para>
    ///
    /// <para><b>Warning vs Error is "environment" vs "our defect", the same split
    /// <c>MainViewModel.HandleTranscribePipelineFailure</c> makes on the dictation path.</b>
    /// <see cref="Helpers.ProviderApiException"/> and <c>ConnectTimeoutException</c> both subclass
    /// <see cref="global::System.Net.Http.HttpRequestException"/>, so a provider error, a DNS
    /// failure and a connect-phase timeout all land in that arm — none of them is an app defect,
    /// and at Error each would ship a Sentry event for a dropped Wi-Fi connection. Everything
    /// unrecognised stays Error WITH the stack, including a conversion failure: a corrupt source
    /// file and a bug in our own resampler arrive as the same exception types, and silencing the
    /// second to quieten the first is the wrong trade.</para>
    /// </remarks>
    private static void LogFileTranscriptionFailure(Exception ex)
    {
        switch (ex)
        {
            case Helpers.InvalidApiKeyFormatException invalid:
                Logger.Warning("Stored transcription API key for {Provider} has an invalid format: {Verdict}",
                    invalid.Provider, invalid.Verdict);
                break;
            case LocalOnlyException:
                Logger.Warning("Audio file transcription refused: Local only is on");
                break;
            case Helpers.GpuSelfTestRefusedException refused:
                Logger.Warning("Audio file transcription refused: {Reason} (TRN-64)", refused.Kind);
                break;
            case UnsupportedAudioFormatException unsupported:
                // TRN-76 backstop: TranscribeFileAsync refuses these before conversion, so this arm
                // is reached only if that check is bypassed. A user's file choice, never our defect.
                Logger.Warning("Audio file transcription refused: unsupported file type {Extension}",
                    unsupported.Extension);
                break;
            case Services.Transcription.LocalEngineUnavailableException unavailable:
                // Its cause-bearing event was sent once per session by ParakeetUnavailableReporter.
                Logger.Warning("Audio file transcription failed, speech engine unavailable: {Cause}",
                    unavailable.Cause?.ToString() ?? "unknown");
                break;
            case Services.Transcription.UnknownTranscriptionModelException:
                // ONB-6: a stored setting the user fixes on Models, not a defect of ours.
                Logger.Warning("Audio file transcription failed, selected speech model unknown");
                break;
            case Services.Transcription.SpeechModelNotReadyException notReady:
                Logger.Warning("Audio file transcription refused: {Reason} (TRN-118)", notReady.Reason);
                break;
            case global::System.Net.Http.HttpRequestException or TimeoutException:
                Logger.Warning("Audio file transcription failed: {ErrorType}: {ErrorMessage}",
                    ex.GetType().Name, ex.Message);
                break;
            default:
                Logger.Error(ex, "Audio file transcription failed");
                break;
        }
    }
}

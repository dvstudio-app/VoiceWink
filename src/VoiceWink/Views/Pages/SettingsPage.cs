using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Serilog;
using SharpHook.Native;
using VoiceWink.Controls;
using VoiceWink.Helpers;
using VoiceWink.Services.Data;
using VoiceWink.Services.Privacy;
using VoiceWink.Services.System;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Pages;

/// <summary>
/// Settings page with grouped dark cards.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class SettingsPage : Page
{
    private static ILogger Logger => Log.ForContext<SettingsPage>();

    private readonly SettingsViewModel _viewModel;
    private Border _shortcutsCard = null!;
    private Border _historyCleanupCard = null!;

    /// <param name="scrollToShortcuts">Open scrolled to the Keyboard shortcuts card — the target of
    /// Home's hotkey link (<c>MainWindow.NavigateToHotkeySettings</c>).</param>
    /// <param name="openMicrophones">Open at the Microphone drop-down with its list open (UI-55).</param>
    /// <param name="scrollToHistoryCleanup">Open scrolled to the History cleanup card (HIS-27).</param>
    public SettingsPage(bool scrollToShortcuts = false, bool openMicrophones = false, bool scrollToHistoryCleanup = false)
    {
        RequestedTheme = AppTheme.ElementTheme;
        Background = AppTheme.Brush(AppTheme.ContentBg);
        _viewModel = App.Services.GetRequiredService<SettingsViewModel>();
        BuildUI();
        if (scrollToShortcuts) AppTheme.ScrollToOnLoad(this, () => _shortcutsCard);
        // Focus lands on the card's last control, the period: a stray key on the switch would turn deletion on.
        if (scrollToHistoryCleanup) AppTheme.ScrollToOnLoad(this, () => _historyCleanupCard, () =>
            (FocusManager.FindLastFocusableElement(_historyCleanupCard) as Control)?.Focus(FocusState.Programmatic));
        if (openMicrophones) AppTheme.ScrollToOnLoad(this, () => _microphoneRow, () => _ = OpenMicrophonesAsync());
        Loaded += (_, _) => StartDeviceWatcher();
        Unloaded += (_, _) => StopDeviceWatcher();
    }

    // AUD-20: live row's refresh (replaced on rebuild); 500 ms trailing debounce so one plug's burst is one enumeration.
    private Action? _refreshMicrophoneRow;
    private Services.Audio.CaptureDeviceChangeWatcher? _deviceWatcher;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _deviceChangeDebounce;

    private void StartDeviceWatcher()
    {
        if (_deviceWatcher is not null || _pageUnloaded) return; // a Loaded after Unloaded would never be stopped
        var queue = DispatcherQueue;
        _deviceWatcher = Services.Audio.CaptureDeviceChangeWatcher.Start(
            () => queue.TryEnqueue(RestartDeviceChangeDebounce));
    }

    private void StopDeviceWatcher()
    {
        _deviceWatcher?.Dispose();
        _deviceWatcher = null;
        _deviceChangeDebounce?.Stop();
    }

    private void RestartDeviceChangeDebounce()
    {
        if (_pageUnloaded) return;
        if (_deviceChangeDebounce is null)
        {
            _deviceChangeDebounce = DispatcherQueue.CreateTimer();
            _deviceChangeDebounce.Interval = TimeSpan.FromMilliseconds(500);
            _deviceChangeDebounce.IsRepeating = false;
            _deviceChangeDebounce.Tick += (_, _) => { if (!_pageUnloaded) _refreshMicrophoneRow?.Invoke(); };
        }
        _deviceChangeDebounce.Stop();
        _deviceChangeDebounce.Start();
    }

    private FrameworkElement _microphoneRow = null!;
    private ComboBox _microphoneCombo = null!;
    private Task _microphonesListed = Task.CompletedTask;
    private static readonly TimeSpan MicrophoneListWait = TimeSpan.FromSeconds(1);

    /// <summary>UI-55: opened before the devices are listed, the drop-down would show only the stored choice until it closed.</summary>
    private async Task OpenMicrophonesAsync()
    {
        var listed = _microphonesListed;
        await Task.WhenAny(listed, Task.Delay(MicrophoneListWait));
        if (!_pageUnloaded && listed.IsCompleted) AppTheme.OpenPicker(_microphoneCombo);
    }

    private void BuildUI()
    {
        // ── Page header ───────────────────────────────────────────────
        var header = AppTheme.CreatePageHeader("Settings", "Configure VoiceWink to your preferences.");

        // Resolved ONCE here and passed to the cards added in the 2026-08-04 grouping pass.
        // AGENTS.md forbids adding new App.Services lookups; this page already carries thirteen
        // of them (each Build*Card resolves its own), and those are left alone — the rule is about
        // not adding more. BuildUI is the page's composition point, so resolving here and passing
        // down is the "existing seam" the rule points at, and it is one lookup rather than the two
        // the new cards would otherwise have taken (Codex diff review).
        var settings = App.Services.GetRequiredService<Services.System.SettingsService>();

        // ── Keyboard Shortcuts card ───────────────────────────────────
        var shortcutsCard = BuildKeyboardShortcutsCard();
        _shortcutsCard = shortcutsCard; // Home's hotkey link scrolls here (AppTheme.ScrollToOnLoad)

        // ── Audio card ────────────────────────────────────────────────
        var audioCard = BuildAudioCard();

        // ── Recorder card (PILL-4) ────────────────────────────────────
        var recorderCard = BuildRecorderCard();

        // ── Text Processing card (now includes the filler-word list) ──
        var textProcessingCard = BuildTextProcessingCard();

        // ── Clipboard card ────────────────────────────────────────────
        var clipboardCard = BuildClipboardCard();

        // ── History cleanup / Your data / Settings backup ─────────────
        // Three cards where "Data Management" used to be one holding three topics.
        var historyCleanupCard = BuildHistoryCleanupCard();
        _historyCleanupCard = historyCleanupCard; // the History page's auto-delete link scrolls here
        var yourDataCard = BuildYourDataCard();
        var settingsBackupCard = BuildSettingsBackupCard();

        // ── Diagnostics card ────────────────────────────────────────────
        var diagnosticsCard = BuildDiagnosticsCard(settings);

        // (About / Legal / Support moved to the dedicated About sidebar page — AboutPage.cs)

        // ── General card ─────────────────────────────────────────────────
        // Theme + the startup behaviours. These were LOOSE cards leading the
        // page while everything after them was grouped, so a reader got no orientation until the
        // sixth row (owner asked for a grouping pass, 2026-08-04). "Send Crash Reports" used to
        // sit here too and moved to Diagnostics, where it belongs — it is a privacy consent, and
        // it was only here because this is where it was added.
        var generalCard = BuildGeneralCard(settings);

        // ── Relaunch Wizard button ──────────────────────────────────────
        var wizardButton = AppTheme.CreateSecondaryButton("Relaunch setup wizard", (_, _) =>
        {
            if (App.MainWindow is Views.MainWindow mainWindow)
            {
                var settings = App.Services.GetRequiredService<Services.System.SettingsService>();
                settings.SetBool(AppDefaults.HasCompletedOnboarding, false);
                mainWindow.ShowOnboarding();
            }
        });

        // ── Reset All button ────────────────────────────────────────────
        var resetAllButton = AppTheme.CreateSecondaryButton("Reset all settings to defaults", async (_, _) =>
        {
            // Says what the reset KEEPS (2026-09-13): the button's label promises "all settings",
            // but ResetAllSettings restores a deliberate subset and preserves everything that is
            // content or identity rather than a preference. A dialog that only asks "are you sure"
            // lets the user expect a factory state and find their prompts still there — or, worse,
            // fear their license and keys are about to go. The AI Enhancement switch and its
            // provider/model choices are NAMED among the kept items (Codex diff round 1, PR #914):
            // "every preference" read as "enhancement back to its shipped OFF", and a user acting
            // on that would dictate straight into an AI provider they believed was reset off.
            // SettingsViewModelResetTests pins the sentence to the behaviour.
            var dialog = AppDialog.Confirm("Reset all settings?",
                "This resets these preferences to their defaults: hotkeys, audio, text " +
                "processing, clipboard, appearance, startup, mini recorder, history " +
                "recording and its cleanup, the Dictionary switches, speaker labels, GPU, " +
                "built-in model thinking, updates and diagnostics.\n\n" +
                "It keeps your license, API keys, " +
                "the AI Enhancement switch and its provider and model choices, " +
                "enhancements, App Modes, dictionary words, replacements and snippets, history entries, " +
                "the selected speech model and language, the Local only and Image generation switches, and your crash-report choice. " +
                "Enhancement hotkeys that conflict with the default recording hotkey are cleared.",
                "Reset", destructive: true, this.XamlRoot);

            if (await DialogLease.MainWindow.ShowAsync(dialog, "Reset all settings") == ContentDialogResult.Primary)
            {
                _viewModel.ResetAllSettingsCommand.Execute(null);
                // HKY-18: the restored recording hotkey wins over a prompt hotkey on the same key, as a Settings conflict does.
                ClearConflictingHotkey(_viewModel.HotkeyModifier, HotkeyRole.Recording);
                // Rebuild UI to reflect new values
                BuildUI();
            }
        });

        // Relaunch Wizard + Reset All share a row while both fit.
        var actionButtons = new FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(0, 8, 0, 0),
            Children = { wizardButton, resetAllButton },
        };

        // ── Version label ──────────────────────────────────────────────
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        var versionLabel = new TextBlock
        {
            Text = $"VoiceWink v{version?.ToString(3) ?? "0.0.0"}",
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 24, 0, 8)
        };

        // ── Assemble page ─────────────────────────────────────────────
        var pageContent = new StackPanel
        {
            Children =
            {
                // Order (owner grouping pass, 2026-08-04): what the app looks like and when it
                // runs → how you invoke it → capture → the recording UI → what happens to the
                // text → what is kept → troubleshooting → destructive/global actions last.
                // Roughly descending frequency, and the two cards that can delete user data sit
                // next to each other instead of one being buried mid-page.
                header,
                BuildSearch(),
                generalCard,
                shortcutsCard,
                audioCard,
                recorderCard,
                textProcessingCard,
                clipboardCard,
                historyCleanupCard,
                yourDataCard,
                settingsBackupCard,
                diagnosticsCard,
                BuildAdvancedGroup(settings),
                actionButtons,
                versionLabel
            }
        };

        AppTheme.SetPageScrollContent(this, pageContent);
    }

    /// <summary>Keyboard shortcuts section — the five role hotkey rows (HKY-3: each is a
    /// modifier picker plus a key picker).</summary>
    private Border BuildKeyboardShortcutsCard()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Keyboard shortcuts");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12); // No top margin for first card

        // Conflict warning (shared across all five hotkeys)
        var warningText = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 4)
        };
        UpdateHotkeyWarning(warningText, _viewModel.HotkeyModifier);

        // HKY-3: each row is a HotkeyBindingEditor (modifier picker + key picker presented as one
        // value). The rows previously recovered their control by walking the child Grid and
        // taking the first ComboBox — which a second dropdown would have silently broken.
        //
        // The rows are built by iterating HotkeyRole rather than being listed one by one, so a new
        // role gets a row, a conflict check and a reset target without anyone remembering to add
        // it in four places. That is the same reason HotkeyConflictScan exists: every hand-written
        // enumeration of the hotkey roles in this app has turned out to be missing something.
        var editors = new Dictionary<HotkeyRole, HotkeyBindingEditor>();
        HotkeyBindingEditor? EditorForRole(HotkeyRole role)
            => editors.TryGetValue(role, out var editor) ? editor : null;

        foreach (var role in HotkeyBindingSnapshot.AllRoles)
        {
            editors[role] = BuildHotkeyRow(
                RowTitleFor(role),
                // The recording hotkey must always exist, so its row offers no "None".
                includeNone: role != HotkeyRole.Recording,
                role,
                warningText,
                EditorForRole);
        }

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(sectionHeader);
        content.Children.Add(editors[HotkeyRole.Recording].Root);
        content.Children.Add(warningText);   // sits under the recording row, which is what it describes
        foreach (var role in HotkeyBindingSnapshot.AllRoles)
        {
            if (role == HotkeyRole.Recording) continue;
            if (role == HotkeyRole.GenerateImage && !ImageHotkeyShown) continue;
            content.Children.Add(editors[role].Root);
        }

        return AppTheme.CreateCard(content);
    }

    // IMG-43, shortcut: a set image key stays listed while images are off, because the hook still takes that key; hide it once HotkeyService frees the key.
    private bool ImageHotkeyShown => _viewModel.ImageGenerationOn || !string.IsNullOrEmpty(_viewModel.HotkeyFor(HotkeyRole.GenerateImage));

    /// <summary>The Settings row label for a role. Total, so a new role cannot render untitled.</summary>
    private static string RowTitleFor(HotkeyRole role) => role switch
    {
        HotkeyRole.Recording => "Recording hotkey",
        HotkeyRole.PasteLast => "Paste last hotkey",
        HotkeyRole.RedoLast => "Redo last hotkey",
        HotkeyRole.GenerateImage => "Generate image hotkey",
        HotkeyRole.SwitchLanguage => "Switch language hotkey",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Untitled hotkey role"),
    };

    /// <summary>
    /// One hotkey row. All five behave identically apart from which settings property they read
    /// and write, so the conflict flow lives here once rather than in five near-copies.
    /// </summary>
    private HotkeyBindingEditor BuildHotkeyRow(
        string title,
        bool includeNone,
        HotkeyRole role,
        TextBlock warningText,
        Func<HotkeyRole, HotkeyBindingEditor?> editorForRole)
    {
        var editor = new HotkeyBindingEditor(title, includeNone, _viewModel.HotkeyFor(role));
        StripCardBorder(editor.Root);

        // HKY-10: a modifier change that strands the key publishes nothing, so before this the
        // advisory below the card was never recomputed and went on describing the stored binding
        // while the pickers showed a blank key. Recording ONLY, because this page renders a warning
        // line for that role alone — every other row's UpdateHotkeyWarning call is already gated the
        // same way, so an unconditional handler here would write the recording row's warning block
        // from an edit to a different row.
        if (role == HotkeyRole.Recording)
        {
            editor.IncompleteChanged += () =>
            {
                var stored = _viewModel.HotkeyFor(role);
                UpdateHotkeyWarning(
                    warningText,
                    stored,
                    editor.IsIncomplete ? HotkeyWarnings.IncompleteBindingNote(title, stored) : null);
            };
        }

        editor.ValueChanged += async value =>
        {
            // Read BEFORE writing: this is the value to restore if the user cancels.
            var previousValue = _viewModel.HotkeyFor(role);

            // Every rejection path goes through here. The warning is updated OPTIMISTICALLY below
            // so it tracks the picker as the user moves through it, which means a rejection has to
            // put it back too — otherwise the card keeps describing a binding that was refused.
            void Revert()
            {
                editor.SetValue(previousValue);
                if (role == HotkeyRole.Recording) UpdateHotkeyWarning(warningText, previousValue);
            }

            if (role == HotkeyRole.Recording) UpdateHotkeyWarning(warningText, value);

            if (string.IsNullOrEmpty(value))
            {
                _viewModel.SetHotkey(role, value);
                return;
            }

            // The recording hotkey cannot be taken over by another role — it is the one hotkey
            // that must always exist, so this is a hard block rather than an override prompt.
            if (role != HotkeyRole.Recording
                && HotkeyBinding.Conflicts(value, _viewModel.HotkeyFor(HotkeyRole.Recording)))
            {
                await ShowBlockedHotkeyDialogAsync(value, "recording");
                Revert();
                return;
            }

            // A binding that shadows a near-universal application shortcut (Ctrl+C, Ctrl+V, …) is
            // CONFIRMED, never refused: "universal" is a claim about other people's apps, and a
            // user who wants Ctrl+P for dictation is entitled to it. But the hook will suppress
            // that chord everywhere, so it must not happen by accident.
            if (HotkeyBinding.TryParse(value, out var candidate, out _)
                && HotkeyBinding.ShadowsCommonAppShortcut(candidate))
            {
                var accepted = await ShowHotkeyConflictDialogAsync(
                    value,
                    $"{HotkeyKeyDisplay.Describe(value)} is a common application shortcut. " +
                    "While VoiceWink is running it will no longer reach the app you are typing in.");
                if (!accepted)
                {
                    Revert();
                    return;
                }
            }

            var conflict = GetConflictDescription(value, role);
            if (conflict != null)
            {
                var confirmed = await ShowHotkeyConflictDialogAsync(value, conflict);
                if (!confirmed)
                {
                    Revert();
                    return;
                }

                // Capture which ROWS to reset BEFORE clearing — ClearConflictingHotkey resets the
                // view-model properties, so asking afterwards would always answer "no". Both this
                // and the clear read the SAME scan, so a row can never be cleared in settings while
                // still showing its old value on screen.
                var clearedRoles = HotkeyConflictScan
                    .ForRole(_viewModel.HotkeySnapshot(), value, role)
                    .Where(c => c.Role.HasValue)
                    .Select(c => c.Role!.Value)
                    .ToList();

                ClearConflictingHotkey(value, role);

                foreach (var other in clearedRoles)
                    editorForRole(other)?.SetValue(string.Empty);
            }

            _viewModel.SetHotkey(role, value);
        };

        return editor;
    }

    /// <summary>
    /// Shows/hides an amber warning for conflict-prone hotkeys.
    /// Mirrors the logic in OnboardingPage.BuildHotkeyStep.
    /// </summary>
    /// <remarks>
    /// HKY-3 made this parse the binding instead of matching substrings, and that was a fix rather
    /// than a tidy-up. Canonical strings changed what the old tests saw: the Ctrl branch looked for
    /// <c>"Control"</c>, which a canonical binding never contains, so <c>Ctrl+C</c> — the single
    /// most warning-worthy binding available — produced NO warning at all; and
    /// <c>key.Contains("Shift")</c> matched <c>Ctrl+Shift+D</c> and told the user it "may interfere
    /// with capitals", which is true of a bare Shift hotkey and false of a combo.
    ///
    /// <para>The rule itself lives in <see cref="HotkeyWarnings.BindingWarning"/> — the bare-modifier
    /// switch since HKY-4, the two-branch rule around it since HKY-8, when onboarding became a combo
    /// editor and needed the shadow branch this page had kept to itself. What stays here is the
    /// UI-side wrapper: parse, render, collapse when there is nothing to say.</para>
    /// </remarks>
    /// <param name="leadingNote">
    /// HKY-10: the "this row is unfinished" line, or null. Rendered ABOVE the hazard rather than
    /// instead of it — an incomplete row's stored binding is untouched, so its hazard is still live.
    /// The early return on an unparseable key therefore had to go: a row mid-edit still has a note
    /// to show even when <paramref name="key"/> parses to nothing.
    /// </param>
    private static void UpdateHotkeyWarning(TextBlock warningText, string? key, string? leadingNote = null)
    {
        var hazard = HotkeyBinding.TryParse(key, out var binding, out _)
            ? HotkeyWarnings.BindingWarning(
                binding, KeyboardLayoutProfile.AnyInstalledLayoutNeedsAltGrForTyping())
            : null;

        var lines = new[] { leadingNote, hazard }.Where(l => l != null).ToArray();

        warningText.Text = string.Join("\n", lines);
        warningText.Visibility = lines.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Audio section — Sound Feedback + Mute System Audio toggles.</summary>
    private Border BuildAudioCard()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Audio");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var microphoneRow = BuildMicrophoneRow();
        _microphoneRow = microphoneRow;

        // AUD-6: the standing warm capture toggle. The copy is deliberately honest about the
        // mic-in-use indicator — the feature's real cost — and names the one workload it can
        // get in the way of (exclusive-mode audio apps).
        var instantRecording = AppTheme.CreateToggleSetting(
            "Instant recording",
            "Keeps the microphone active so recording starts the moment you press the hotkey. " +
            "Windows shows the microphone-in-use indicator while VoiceWink runs. " +
            "Turn off if another app needs exclusive microphone access.",
            _viewModel.InstantRecordingEnabled,
            v => _viewModel.InstantRecordingEnabled = v);
        StripCardBorder(instantRecording);

        var soundFeedback = AppTheme.CreateToggleSetting(
            "Sound feedback",
            "Plays sounds for start, stop and errors",
            _viewModel.IsSoundFeedbackEnabled,
            v => _viewModel.IsSoundFeedbackEnabled = v);
        StripCardBorder(soundFeedback);

        var muteSystem = AppTheme.CreateToggleSetting(
            "Mute system audio",
            "Mutes PC sound while recording, calls included",
            _viewModel.IsSystemMuteEnabled,
            v => _viewModel.IsSystemMuteEnabled = v);
        StripCardBorder(muteSystem);

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { sectionHeader, microphoneRow, BuildMicrophoneCheckRow(), instantRecording, soundFeedback, muteSystem }
        };

        return AppTheme.CreateCard(content);
    }

    // AUD-1: suppression flag for programmatic Microphone-combo reselects; one-way unload
    // latch fencing async refreshes that land after navigation away; generation counter so a
    // refresh that completes AFTER a user selection cannot visually reselect the old item
    // (diff review r2 — persistence was never at risk, but the combo showed the stale choice).
    private bool _micComboSuppress;
    private bool _pageUnloaded;
    private int _micSelectionGen;

    /// <summary>AUD-1: the Microphone dropdown — "System default" first (the default), then the
    /// active capture devices, plus a synthetic "(unavailable)" entry for a pinned-but-absent
    /// device. Items load ASYNC (enumeration can block behind a wedged audio service — never on
    /// the UI thread) and refresh on every dropdown open, single ItemsSource swap per refresh
    /// (the ENH-7 live-combo rule: never Clear+Add).</summary>
    // AUD-50: the microphone test, the same panel the setup wizard shows, in a dialog.
    private FrameworkElement BuildMicrophoneCheckRow()
    {
        var button = AppTheme.CreateSecondaryButton(MicrophoneCheckText.SettingsRowButton,
            async (_, _) => await ShowMicrophoneCheckAsync());
        AppTheme.SetButtonEnabled(button, _viewModel.MicrophoneCheckFactory != null);
        return BuildButtonRow(MicrophoneCheckText.SettingsRowTitle, MicrophoneCheckText.SettingsRowDescription, button);
    }

    /// <summary>A row inside a card: title over description on the left, one button on the right.</summary>
    private static Grid BuildButtonRow(string title, string description, Button button)
    {
        var text = new StackPanel
        {
            Children =
            {
                new TextBlock
                {
                    Text = title,
                    FontSize = 14,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = AppTheme.Brush(AppTheme.TextPrimary),
                },
                new TextBlock
                {
                    Text = description,
                    FontSize = 12,
                    Foreground = AppTheme.Brush(AppTheme.SubtleText),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0),
                },
            },
        };
        button.VerticalAlignment = VerticalAlignment.Center;

        var row = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 8, 0, 8) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        Grid.SetColumn(button, 1);
        row.Children.Add(button);
        return row;
    }

    private async Task ShowMicrophoneCheckAsync()
    {
        if (_viewModel.MicrophoneCheckFactory is not { } factory || _pageUnloaded) return;
        await Dialogs.MicrophoneCheckDialog.OpenAsync(this.XamlRoot, factory);
    }

    // NET-16: only this button starts the check.
    private Grid BuildConnectionCheckRow()
    {
        var button = AppTheme.CreateSecondaryButton("Check", async (_, _) =>
        {
            if (_viewModel.ConnectionCheck is { } check && !_pageUnloaded)
                await Dialogs.ConnectionCheckDialog.OpenAsync(this.XamlRoot, check, _viewModel.CopyTextAsync);
        });
        AppTheme.SetButtonEnabled(button, _viewModel.ConnectionCheck != null);
        return BuildButtonRow(Dialogs.ConnectionCheckDialog.Title, "Tests whether this PC can reach the addresses VoiceWink uses.", button);
    }

    private FrameworkElement BuildMicrophoneRow()
    {
        var titleBlock = new TextBlock
        {
            Text = "Microphone",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary)
        };
        var descBlock = new TextBlock
        {
            Text = "Which microphone VoiceWink records from. If the selected one is unavailable, the system default is used for that recording.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0)
        };
        // AUD-17: starts collapsed and stays collapsed until an enumeration actually resolves
        // something. The immediate populate below has no device snapshot, so an always-visible
        // block would flash empty (or worse, a placeholder) on every Settings open.
        //
        // Deliberately a LOCAL passed by parameter, never a page field: `BuildUI()` runs again on
        // Reset All, and a field would let a refresh started against the OLD row write its result
        // into the REPLACEMENT row (Codex diff review). Identity by parameter is how `combo`
        // already survives the same rebuild — one idiom, and the hazard becomes unrepresentable
        // rather than fenced.
        var resolvedBlock = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            Visibility = Visibility.Collapsed
        };

        var combo = new ComboBox
        {
            MinWidth = 220,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 8, 0, 0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(combo, titleBlock);
        AppTheme.AllowParentScroll(combo);

        combo.SelectionChanged += (_, _) =>
        {
            if (_micComboSuppress) return;
            if (combo.SelectedItem is MicComboItem item)
            {
                _micSelectionGen++; // supersedes any in-flight refresh's stale snapshot
                _viewModel.SetMicrophoneSelection(item);
                // AUD-17: RETIRE the label first, then recompute. The label is a function of
                // (devices, pin) and the pin just changed, so whatever is on screen now describes
                // the PREVIOUS selection — leaving it up while the async refresh runs shows
                // "Currently: Headset" beside a combo reading "Rode NT-USB", and if the audio
                // service is wedged that contradiction never resolves (Codex diff review). Hiding
                // is never wrong: the worst case is a brief absence, against a persistent lie.
                ApplyResolvedMicrophoneLabel(resolvedBlock, null);
                _ = RefreshMicrophoneComboAsync(combo, resolvedBlock);
            }
        };
        // IMMEDIATE populate from settings alone — "System default" (+ the pinned entry) must
        // show even if the async enumeration below wedges behind a stuck audio service.
        var (immediateItems, immediateSelected, immediateLabel) = _viewModel.BuildMicrophoneListImmediate();
        ApplyResolvedMicrophoneLabel(resolvedBlock, immediateLabel);
        _micComboSuppress = true;
        try
        {
            combo.ItemsSource = immediateItems;
            combo.SelectedIndex = immediateSelected;
        }
        finally
        {
            _micComboSuppress = false;
        }

        // Taken before the refresh-on-open handler so the gate sees every opening: a list the
        // enumeration returns while the dropdown is open is applied once it has closed (AUD-7).
        ComboDropDownGate.For(combo);
        combo.DropDownOpened += async (_, _) => await RefreshMicrophoneComboAsync(combo, resolvedBlock);
        Unloaded += (_, _) => _pageUnloaded = true;
        _microphoneCombo = combo;
        _microphonesListed = RefreshMicrophoneComboAsync(combo, resolvedBlock);
        _refreshMicrophoneRow = () => _ = RefreshMicrophoneComboAsync(combo, resolvedBlock, fresh: true);

        // STACKED, not the label-left/control-right shape the sibling toggle rows use, and the
        // difference is the control: a ToggleSwitch is a fixed width, so it never competes with
        // the description for the row. This combo's width is its longest DEVICE NAME, which is
        // unbounded — Windows friendly names run long, AUD-1 appends a disambiguating suffix to
        // duplicates, and a pinned-but-absent device carries "(unavailable)" on top. In the
        // previous Grid (* description column, Auto combo column) the combo took what it wanted
        // and the description got the remainder: "Microphone Array (Intel® Smart Sound Technology
        // for Digital Microphones)" left it a ~96 px ribbon eleven lines tall (owner, 2026-08-16).
        // Capping the combo instead would truncate the device name — the one string the user is
        // reading to make the choice, and the one that distinguishes two similar mics.
        //
        // This is also the placement AUD-17 already describes ("the line under the Settings
        // Microphone dropdown", "the control above it"): the resolved-device label follows the
        // combo it resolves, which the two-column layout could not express.
        //
        // Inset 0 to match the sibling toggle rows, which StripCardBorder normalizes to
        // Padding(0,8,0,8) + Margin(0). This row carried Margin(4,4,4,4), so its title sat 4 px
        // right of "Sound feedback" with a tighter vertical rhythm (owner UAT 2026-08-03).
        return new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 8),
            Children = { titleBlock, descBlock, combo, resolvedBlock }
        };
    }

    private async Task RefreshMicrophoneComboAsync(ComboBox combo, TextBlock resolvedBlock, bool fresh = false)
    {
        var gen = _micSelectionGen; // snapshot BEFORE the enumeration reads settings
        try
        {
            var (items, selectedIndex, resolvedLabel) = await _viewModel.BuildMicrophoneListAsync(fresh);
            if (_pageUnloaded) return;            // resumed after navigation away — stale UI
            if (gen != _micSelectionGen) return;  // user picked meanwhile — this snapshot is stale

            // AUD-7: never swap under a live popup (it shut the list on refresh-on-open; rows replaced
            // under an open drop-down can also crash WinUI). The gate applies it after the close; both
            // fences are re-checked then, because a pick from the open list closes it AND supersedes
            // this snapshot.
            void Apply()
            {
                if (_pageUnloaded || gen != _micSelectionGen) return;
                ApplyMicrophoneSnapshot(combo, resolvedBlock, items, selectedIndex, resolvedLabel);
            }
            if (ComboDropDownGate.For(combo).TryDefer(Apply)) return;
            Apply();
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Microphone list refresh failed");
        }
    }

    /// <summary>AUD-17: render the resolved-device line on the block the CALLER owns, or hide it.
    /// The block arrives by parameter rather than from a field so a refresh started against a row
    /// that `BuildUI()` has since replaced writes into its own detached block instead of the live
    /// one. Hidden rather than blanked so the row keeps no reserved empty gap — the label is
    /// absent in the common case (a present device is pinned, so the combo already names it) and a
    /// permanently empty line reads as a rendering fault.</summary>
    private static void ApplyResolvedMicrophoneLabel(TextBlock block, string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            block.Text = string.Empty;
            block.Visibility = Visibility.Collapsed;
            return;
        }

        block.Text = label;
        block.Visibility = Visibility.Visible;
    }

    /// <summary>The ONE ItemsSource swap for the Microphone combo (ENH-7: a single snapshot
    /// assignment, never Clear+Add). Callers guarantee the popup is closed.
    ///
    /// <para><b>Identity beats index.</b> The incoming <paramref name="selectedIndex"/> reflects the
    /// persisted pin as it stood when the enumeration ran, which a DEFERRED apply can outlive — the
    /// user may have picked from the very dropdown whose close triggered it. The generation fence
    /// catches that only if <c>SelectionChanged</c> has already fired, and the
    /// SelectionChanged-before-DropDownClosed order is a WinUI contract we depend on rather than
    /// control (Kimi diff review). So if the item the combo is CURRENTLY showing still exists in the
    /// new snapshot, it is re-selected by endpoint id and the index is ignored. That makes the
    /// result independent of event order instead of merely correct under today's order.</para>
    ///
    /// <para>Matching is on <see cref="MicComboItem.Id"/> — the WASAPI endpoint id, typed identity,
    /// with null meaning "System default" — never on the display string, which carries
    /// disambiguating suffixes and the "(unavailable)" annotation. That also makes the pinned
    /// device COMING BACK do the right thing: the synthetic unavailable entry and the real device
    /// share an id, so the real one is selected.</para></summary>
    private void ApplyMicrophoneSnapshot(
        ComboBox combo, TextBlock resolvedBlock,
        IReadOnlyList<MicComboItem> items, int selectedIndex, string? resolvedLabel)
    {
        var current = combo.SelectedItem as MicComboItem;
        _micComboSuppress = true;
        try
        {
            combo.ItemsSource = items; // ONE snapshot swap (ENH-7)
            var preserved = current is null ? -1 : IndexOfDevice(items, current.Id);
            combo.SelectedIndex = preserved >= 0 ? preserved : selectedIndex;
        }
        finally
        {
            _micComboSuppress = false;
        }

        // AUD-17: from the SAME snapshot as the items above, so the label can never describe a
        // different enumeration than the dropdown beside it. Outside the suppress scope because
        // it touches no combo state — and if the swap threw, this is skipped and the caller's
        // catch logs it, which is the right order: a stale label matters less than a failed swap.
        ApplyResolvedMicrophoneLabel(resolvedBlock, resolvedLabel);
    }

    /// <summary>Position of a device in the list by endpoint id, or -1. Null matches null, which is
    /// how the "System default" entry finds itself across a refresh.</summary>
    private static int IndexOfDevice(IReadOnlyList<MicComboItem> items, string? id)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    /// <summary>Recorder section — MiniRecorder pill drag hint + position reset (PILL-4).</summary>
    private Border BuildRecorderCard()
    {
        var settings = App.Services.GetRequiredService<Services.System.SettingsService>();

        // Title row: section header left, Reset Position right-aligned on the SAME line, both
        // vertically centered so the button's box lines up with the header's text (owner
        // 2026-07-31). The row owns the 12px bottom margin the header used to carry — leaving it
        // on the header would offset the button within the row.
        var sectionHeader = AppTheme.CreateSectionHeader("Mini recorder");
        sectionHeader.Margin = new Thickness(0);
        sectionHeader.VerticalAlignment = VerticalAlignment.Center;

        var resetButton = AppTheme.CreateSecondaryButton("Reset position", (_, _) =>
        {
            settings.Remove(AppDefaults.MiniRecorderPosFractionX);
            settings.Remove(AppDefaults.MiniRecorderPosFractionY);
        });
        resetButton.HorizontalAlignment = HorizontalAlignment.Right;
        resetButton.VerticalAlignment = VerticalAlignment.Center;
        resetButton.Margin = new Thickness(12, 0, 0, 0); // never let a long header crowd the button

        var headerRow = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(sectionHeader, 0);
        Grid.SetColumn(resetButton, 1);
        headerRow.Children.Add(sectionHeader);
        headerRow.Children.Add(resetButton);

        var label = new TextBlock
        {
            Text = "Drag the pill to reposition it (remembered per screen). Reset returns it to the top center.",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap
        };

        // Capture exclusion (2026-07-30). Deliberately not an absolute promise: Windows limits
        // WDA_EXCLUDEFROMCAPTURE to supported public capture mechanisms and DWM composition.
        var hideFromCapture = AppTheme.CreateToggleSetting(
            "Hide pill from screenshots",
            "Most screenshot, screen-recording and screen-share tools won't capture the pill. Applies the next time it appears.",
            settings.GetBool(AppDefaults.HidePillFromCapture, true),
            v => settings.SetBool(AppDefaults.HidePillFromCapture, v));
        // A setting INSIDE a card is never itself a card — same rule every other in-card toggle
        // follows (Audio, Text Processing, Clipboard). Missing here, it rendered as a nested box.
        StripCardBorder(hideFromCapture);

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { headerRow, label, hideFromCapture }
        };

        return AppTheme.CreateCard(content);
    }

    /// <summary>
    /// Text processing — formatting, spoken line breaks, trailing space, and filler-word removal WITH its word list.
    ///
    /// <para>The list was its own "Filler Words" card until the 2026-08-04 grouping pass. One topic
    /// in two cards meant the <i>Remove filler words</i> toggle sat in one card and the list it
    /// governs in the next. Merging them is not the mistake being fixed in the old Data Management
    /// card: that was three separate TOPICS behind one header, this is one topic reunited. Total page
    /// height is unchanged — the list was already the very next card — minus one border and header.
    /// Ordering inside the card puts the toggle LAST so the list it controls sits directly beneath
    /// it.</para>
    /// </summary>
    private Border BuildTextProcessingCard()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Text processing");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var textFormatting = AppTheme.CreateToggleSetting(
            "Text formatting",
            "Add paragraph breaks to long transcriptions",
            _viewModel.IsTextFormattingEnabled,
            v => _viewModel.IsTextFormattingEnabled = v);
        StripCardBorder(textFormatting);

        var spokenLineBreaks = AppTheme.CreateToggleSetting(
            "Spoken line breaks",
            "Without AI enhancement, say \"new line\" or \"new paragraph\" to add a break, or \"literal new line\" to type the words.",
            _viewModel.SpokenLineBreaksEnabled,
            v => _viewModel.SpokenLineBreaksEnabled = v);
        StripCardBorder(spokenLineBreaks);

        var removeFillers = AppTheme.CreateToggleSetting(
            "Remove filler words",
            "Remove uh, um and similar sounds.",
            _viewModel.RemoveFillerWords,
            v => _viewModel.RemoveFillerWords = v);
        StripCardBorder(removeFillers);

        var fillerLabel = new TextBlock
        {
            Text = "Comma-separated list of words to remove from transcriptions",
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };

        var fillerBox = new TextBox
        {
            Text = _viewModel.FillerWords,
            TextWrapping = TextWrapping.Wrap,
            AcceptsReturn = false,
            MinHeight = 80,
            PlaceholderText = "uh, um, like, you know..."
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(fillerBox, fillerLabel);
        fillerBox.TextChanged += (s, e) => _viewModel.FillerWords = fillerBox.Text;

        // Reset repopulates the box from the ViewModel — the command mutates the property, and the
        // TextBox is not bound, so without this assignment the box would keep the old text.
        var resetFillersButton = AppTheme.CreateSecondaryButton("Reset to defaults", (_, _) =>
        {
            _viewModel.ResetFillerWordsCommand.Execute(null);
            fillerBox.Text = _viewModel.FillerWords;
        });
        resetFillersButton.HorizontalAlignment = HorizontalAlignment.Left;
        resetFillersButton.Margin = new Thickness(0, 8, 0, 0);

        var content = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                sectionHeader, textFormatting, spokenLineBreaks, removeFillers,
                fillerLabel, fillerBox, resetFillersButton,
            }
        };

        return AppTheme.CreateCard(content);
    }

    /// <summary>Clipboard section — restore clipboard toggle.</summary>
    private Border BuildClipboardCard()
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Clipboard");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var restoreClipboard = AppTheme.CreateToggleSetting(
            "Restore clipboard",
            "Puts back what you had copied once VoiceWink sees your text arrive. In programs where it can't check, your text stays on the clipboard. Some formats, and copies marked as private, are not put back.",
            _viewModel.RestoreClipboardAfterPaste,
            v => _viewModel.RestoreClipboardAfterPaste = v);
        StripCardBorder(restoreClipboard);

        var sendEnter = AppTheme.CreateToggleSetting(
            "Send Enter after paste",
            "Press Enter after pasting in push-to-talk mode — in chat apps this sends the message immediately.",
            _viewModel.SendEnterAfterPaste,
            v => _viewModel.SendEnterAfterPaste = v);
        StripCardBorder(sendEnter);

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { sectionHeader, restoreClipboard, sendEnter }
        };

        return AppTheme.CreateCard(content);
    }

    /// <summary>
    /// History cleanup — the auto-delete toggle and its retention period.
    ///
    /// <para>Split out of the old "Data Management" card in the 2026-08-04 grouping pass. That card
    /// held THREE topics behind two internal sub-headers ("Your data", "Settings backup"), which was
    /// the page asking to be three cards. Named "History cleanup" rather than "History" deliberately:
    /// "Settings → History" would collide with the History sidebar page (Kimi plan review).</para>
    /// </summary>
    private Border BuildHistoryCleanupCard()
    {
        var settings = App.Services.GetRequiredService<SettingsService>();

        var sectionHeader = AppTheme.CreateSectionHeader("History cleanup");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var cleanupToggle = AppTheme.CreateToggleSetting(
            "Auto-delete old transcriptions",
            "Automatically remove transcription history older than the retention period",
            settings.GetBoolDefaulted(AppDefaults.IsTranscriptionCleanupEnabled),
            v => settings.SetBool(AppDefaults.IsTranscriptionCleanupEnabled, v));
        StripCardBorder(cleanupToggle);

        var retentionOptions = new[] { "1 hour", "6 hours", "24 hours", "7 days", "30 days" };
        var retentionValues = new[] { 60, 360, 1440, 10080, 43200 };
        var currentMinutes = settings.GetInt(AppDefaults.TranscriptionRetentionMinutes, 10080);
        var currentIndex = Array.IndexOf(retentionValues, currentMinutes);
        var currentLabel = currentIndex >= 0 ? retentionOptions[currentIndex] : "7 days";

        var retentionCombo = AppTheme.CreateComboSetting(
            "Retention period",
            retentionOptions,
            currentLabel,
            v =>
            {
                var idx = Array.IndexOf(retentionOptions, v);
                if (idx >= 0)
                    settings.SetInt(AppDefaults.TranscriptionRetentionMinutes, retentionValues[idx]);
            });
        StripCardBorder(retentionCombo);

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { sectionHeader, cleanupToggle, retentionCombo },
        };
        return AppTheme.CreateCard(content);
    }

    /// <summary>
    /// Your data (GDPR Art. 15 / 17 / 20) — export, delete history, delete everything, plus the
    /// images-folder shortcut.
    ///
    /// <para>The <c>includeMediaCheck</c> + <c>includeMediaLabel.Tapped</c> + <c>exportButton</c>
    /// trio is COUPLED and moves as a unit: the export lambda reads the checkbox's live state at
    /// click time, and the label's Tapped handler is what makes the text tap-to-toggle. "Images
    /// folder" stays in this card's button row (it opens user data, and its position there is a
    /// recorded owner ordering from 2026-07-31 — export leads, then the folder shortcut, then the
    /// two destructive actions). Its label matches the History page's button for the same action
    /// (owner 2026-08-05 — one action, one name).</para>
    /// </summary>
    private Border BuildYourDataCard()
    {
        var openImagesButton = AppTheme.CreateSecondaryButton("Images folder",
            (_, _) => ShellFolder.Open(AppPaths.ImagesDir));

        var privacyHeader = AppTheme.CreateSectionHeader("Your data");
        privacyHeader.Margin = new Thickness(0, 0, 0, 4);

        var privacyBlurb = new TextBlock
        {
            Text = "Export a copy of your data, or permanently delete it from this device.",
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };

        // Checkbox + label as sibling elements, both vertically centered, so the box lines up with
        // the text. The CheckBox's own box-vs-content template layout doesn't center reliably, so
        // the label lives in a separate TextBlock (tap-to-toggle preserved).
        var includeMediaCheck = new CheckBox
        {
            IsChecked = false,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var includeMediaLabel = new TextBlock
        {
            Text = "Include recordings, images, problem reports and logs",
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Left, // only the words toggle the box, not the space after them
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLabeledBy(includeMediaCheck, includeMediaLabel);
        includeMediaLabel.Tapped += (_, _) => includeMediaCheck.IsChecked = !(includeMediaCheck.IsChecked ?? false);
        var includeMediaRow = AppTheme.CreateStatusLine(includeMediaCheck, includeMediaLabel);
        includeMediaRow.ColumnSpacing = 8;
        includeMediaRow.Margin = new Thickness(0, 0, 0, 4);

        var exportButton = AppTheme.CreateSecondaryButton("Export data");
        exportButton.Click += async (_, _) => await ExportDataAsync(exportButton, includeMediaCheck.IsChecked == true);

        var deleteHistoryButton = AppTheme.CreateSecondaryButton("Delete history",
            async (_, _) => await ShowDeleteHistoryDialogAsync());

        var deleteAllButton = AppTheme.CreateSecondaryButton("Delete all data",
            async (_, _) => await ShowDeleteAllDialogAsync());
        ToolTipService.SetToolTip(deleteAllButton, "Erases your VoiceWink data on this PC, then quits");

        // The images-folder shortcut + the three data buttons flow in a row, wrapping to the next
        // line when the card is too narrow to fit them all (FlowPanel — no built-in WrapPanel).
        var dataButtons = new FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
            // Export leads (owner 2026-07-31 — the primary data action), then the images
            // folder shortcut, then the two destructive actions.
            Children = { exportButton, openImagesButton, deleteHistoryButton, deleteAllButton },
        };

        var localOnlyNotSaved = new TextBlock
        {
            Text = "Couldn't save. The setting lasts until VoiceWink closes.",
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var localOnly = AppTheme.CreateToggleSetting("Local only",
            "Blocks cloud speech, cloud AI, image generation and a Local server on another computer. "
            + "A server on this PC may still forward what it receives. "
            + "License checks, updates, downloads and other connections continue.",
            _viewModel.LocalOnly,
            on => localOnlyNotSaved.Visibility = _viewModel.SetLocalOnly(on) ? Visibility.Collapsed : Visibility.Visible);
        AppTheme.StripCardBorder(localOnly);

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { privacyHeader, localOnly, localOnlyNotSaved, privacyBlurb, includeMediaRow, dataButtons },
        };
        AddLogsRow(content);
        return AppTheme.CreateCard(content);
    }

    /// <summary>PRV-6: what the logs keep, and the Log Viewer's "Clear Logs" here too.</summary>
    private static void AddLogsRow(StackPanel card)
    {
        var result = AppDialog.Note("");
        result.Visibility = Visibility.Collapsed;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(result, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var clearButton = AppTheme.CreateSecondaryButton(LogClear.ButtonText, (_, _) =>
        {
            var cleared = false;
            try
            {
                cleared = LogClear.Run(AppPaths.LogsDir, App.ClearAndReinitializeLogs);
                result.Text = cleared ? "Logs cleared." : "Some log files couldn't be deleted. Another app may be using them.";
            }
            catch (Exception ex)
            {
                Logger.Warning(ex, "Failed to clear log files");
                result.Text = "Couldn't clear the logs.";
            }
            result.Foreground = AppTheme.Brush(cleared ? AppTheme.SubtleText : AppTheme.WarningText);
            result.Visibility = Visibility.Visible;
            AppDialog.AnnounceLiveRegion(result);
        });
        ToolTipService.SetToolTip(clearButton, LogClear.ButtonTooltip);

        card.Children.Add(BuildButtonRow("Logs",
            "Kept for the last 14 days you used VoiceWink. May include provider error replies.", clearButton));
        card.Children.Add(result);
    }

    /// <summary>
    /// Settings backup — preferences and the Dictionary, deliberately a SEPARATE card from "Your
    /// data" above. The distinction is the point: that one exports your dictation content under
    /// GDPR, this one moves a setup to another PC and excludes secrets and device-specific keys.
    /// They were adjacent sub-headers inside one card before the 2026-08-04 grouping pass, which
    /// understated it.
    /// </summary>
    private Border BuildSettingsBackupCard()
    {
        var settingsBackupHeader = AppTheme.CreateSectionHeader("Settings backup");
        settingsBackupHeader.Margin = new Thickness(0, 0, 0, 4);
        var settingsBackupBlurb = new TextBlock
        {
            Text = "Save your preferences and Dictionary to a file, or restore them from one. " +
                   "API keys, the license key and device-specific settings aren't included.",
            Foreground = AppTheme.Brush(AppTheme.TextSecondary),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var exportSettingsButton = AppTheme.CreateSecondaryButton("Export",
            async (_, _) => await ExportSettingsAsync());
        var importSettingsButton = AppTheme.CreateSecondaryButton("Import",
            async (_, _) => await ImportSettingsAsync());
        var settingsBackupButtons = new FlowPanel
        {
            HorizontalSpacing = 8,
            VerticalSpacing = 8,
            Margin = new Thickness(0, 4, 0, 0),
            Children = { exportSettingsButton, importSettingsButton },
        };

        var content = new StackPanel
        {
            Spacing = 4,
            Children = { settingsBackupHeader, settingsBackupBlurb, settingsBackupButtons },
        };

        return AppTheme.CreateCard(content);
    }

    /// <summary>Run the GDPR export to a user-chosen ZIP via FileSavePicker (hwnd-initialized for unpackaged WinUI 3).</summary>
    private async Task ExportDataAsync(Button exportButton, bool includeMedia)
    {
        try
        {
            // LGL-8: same-page re-click guard; the service's gate lease is what refuses a second export.
            AppTheme.SetButtonEnabled(exportButton, false);
            var path = await FilePickers.PickSaveFileAsync($"voicewink-export-{DateTime.Now:yyyy-MM-dd}", "Zip archive", ".zip");
            if (path is null) return; // user cancelled

            var svc = App.Services.GetRequiredService<GdprExportService>();
            var result = await svc.ExportAsync(path, includeMedia);
            if (result.SkippedFileCount > 0)
            {
                await ShowInfoAsync("Export complete (with omissions)",
                    $"Your data was exported to:\n{path}\n\n" +
                    $"{result.SkippedFileCount} file(s) could not be included (in use by another " +
                    "app, unreadable, or damaged). If a file was merely in use, closing other " +
                    "apps and exporting again may capture it.");
            }
            else
            {
                await ShowInfoAsync("Export complete", $"Your data was exported to:\n{path}");
            }
        }
        catch (DataExportRefusedException ex)
        {
            Logger.Information("GDPR export refused: {Reason}", ex.Message);
            await ShowInfoAsync("Export not started", ex.Message);
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "GDPR export"); // REL-56: the user-chosen path stays out of Sentry
            await ShowInfoAsync("Export failed", "The export couldn't be completed.");
        }
        finally
        {
            AppTheme.SetButtonEnabled(exportButton, true);
        }
    }

    /// <summary>Export preferences (sensitive keys stripped) and the Dictionary to one backup file.</summary>
    private async Task ExportSettingsAsync()
    {
        try
        {
            var path = await FilePickers.PickSaveFileAsync($"voicewink-backup-{DateTime.Now:yyyy-MM-dd}", "Backup file", ".json");
            if (path is null) return; // user cancelled

            await App.Services.GetRequiredService<ImportExportService>().ExportAsync(path, BackupParts.All);
            await ShowInfoAsync("Backup exported", $"Your preferences and Dictionary were exported to:\n{path}");
        }
        catch (BackupFileRefusedException ex)
        {
            Logger.Warning("Settings export refused: {Reason}", ex.Message); // REL-57: refused, the app did not fail
            await ShowInfoAsync("Export failed", "The export couldn't be completed.\n\n" + ex.Message);
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "Settings export"); // REL-56: the user-chosen path stays out of Sentry
            await ShowInfoAsync("Export failed", "The export couldn't be completed.");
        }
    }

    /// <summary>Import a backup file: read and validate it once, ask which parts to apply when it
    /// carries both, then apply exactly what was read.</summary>
    private async Task ImportSettingsAsync()
    {
        try
        {
            var path = await FilePickers.PickOpenFileAsync(".json");
            if (path is null) return; // user cancelled

            var service = App.Services.GetRequiredService<ImportExportService>();
            var backup = await service.ReadBackupAsync(path);
            var parts = (backup.HasSettings ? BackupParts.Settings : BackupParts.None)
                      | (backup.HasDictionary ? BackupParts.Dictionary : BackupParts.None);
            if (parts == BackupParts.None)
            {
                await ShowInfoAsync("Nothing to import", "This file has no settings or Dictionary to import.");
                return;
            }
            if (parts == BackupParts.All)
            {
                parts = await AskBackupPartsAsync();
                if (parts == BackupParts.None) return; // cancelled
            }

            var result = await service.ImportAsync(backup, parts);
            // ENH-39: the hook holds a copy of the prompt hotkeys and the import replaced the list; SET-1: a failed import replaced nothing.
            if (parts.HasFlag(BackupParts.Settings)) ((App)App.Current).RegisterPromptHotkeys();
            var importedNothing = BackupImportSummary.ImportedNothing(result);
            await ShowInfoAsync(importedNothing ? "Nothing imported" : "Backup imported", BackupImportSummary.Describe(result, parts,
                imagesHidden: parts.HasFlag(BackupParts.Settings) && _viewModel.HidesImagesFrom(backup)));
            if (parts.HasFlag(BackupParts.Settings) && result.AppliedCount > 0)
            {
                // SET-3: after the dialog, because a theme change rebuilds the window under it.
                _viewModel.ApplyImportedSettings();
                ((App)App.Current).RegisterPromptHotkeys(); // SET-3: prompt hotkeys are checked against the roles just applied.
                if (!_pageUnloaded) BuildUI();
            }
        }
        catch (BackupFileRefusedException ex)
        {
            Logger.Warning("Settings import refused: {Reason}", ex.Message); // REL-56: the file was refused, the app did not fail
            await ShowInfoAsync("Import failed", "The backup couldn't be imported.\n\n" + ex.Message);
        }
        catch (Exception ex)
        {
            UserFileFailureLog.Error(Logger, ex, "Settings import"); // REL-56: the user-chosen path stays out of Sentry
            await ShowInfoAsync("Import failed", "The backup couldn't be imported.");
        }
    }

    /// <summary>Which parts of a backup carrying both to apply; None when cancelled.</summary>
    private async Task<BackupParts> AskBackupPartsAsync()
    {
        if (XamlRoot is null) return BackupParts.None; // the page left while the file was read
        var settingsBox = new CheckBox { Content = "Settings", IsChecked = true };
        var dictionaryBox = new CheckBox { Content = "Dictionary", IsChecked = true };
        var dialog = AppDialog.Form("Import from this file", "Import", XamlRoot);
        AppDialog.SetContent(dialog, new StackPanel { Spacing = 4, Children = { settingsBox, dictionaryBox } });
        void Sync(object _, RoutedEventArgs __) =>
            dialog.IsPrimaryButtonEnabled = settingsBox.IsChecked == true || dictionaryBox.IsChecked == true;
        settingsBox.Checked += Sync; settingsBox.Unchecked += Sync;
        dictionaryBox.Checked += Sync; dictionaryBox.Unchecked += Sync;

        if (await DialogLease.MainWindow.ShowAsync(dialog, "Import from this file") != ContentDialogResult.Primary)
            return BackupParts.None;
        return (settingsBox.IsChecked == true ? BackupParts.Settings : BackupParts.None)
             | (dictionaryBox.IsChecked == true ? BackupParts.Dictionary : BackupParts.None);
    }

    /// <summary>Confirm + delete transcription history (text + image rows and their media files).</summary>
    private async Task ShowDeleteHistoryDialogAsync()
    {
        var dialog = AppDialog.Confirm("Delete transcription history?",
            // Copy review 2026-07-25 (owner scratchpad + two Codex rounds). The old text was wrong
            // twice: generated images go to the RECYCLE BIN (RecycleImageFile, permanent delete only
            // as a fallback), and it never mentioned that VoiceWink's saved reference-image COPIES go
            // too — which is what the owner asked about. It must also not imply the user's ORIGINAL
            // files are touched (TryDeleteIfUnreferencedAsync only ever removes app-owned copies),
            // and "recordings" is scoped to those belonging to deleted entries — an armed Retry's
            // WAV and orphaned recordings are not part of this.
            // Third pass: media cleanup is BEST-EFFORT (containment guards can skip a path, and a
            // failed remaining-reference query deliberately retains every copy for the startup
            // sweep), so the copy must say "tries to clean up" rather than promise deletion — and it
            // must disclose that the Recycle Bin has a permanent-delete fallback.
            "This deletes every text and image entry from VoiceWink's history. VoiceWink also " +
            "tries to clean up the recordings and saved reference-image copies belonging to " +
            "those entries. Generated images are normally sent to the Recycle Bin; if Windows " +
            "can't do that, they may be deleted permanently.\n\n" +
            "Your original image files, settings, license and preferences are kept.",
            "Delete history", destructive: true, this.XamlRoot);

        // UI-5d: the delete runs and reports inside this dialog, so its slot is held throughout and a redo
        // picker waiting behind the confirm is cancelled before it can open.
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                await App.Services.GetRequiredService<TranscriptionHistoryService>().DeleteAllAsync();
                dialog.Title = "History deleted";
                AppDialog.SetBody(dialog, "Your transcription history has been deleted.");
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Delete history failed");
                dialog.Title = "Delete failed";
                AppDialog.SetBody(dialog, "History couldn't be deleted.");
            }
            finally
            {
                dialog.PrimaryButtonText = "";
                dialog.CloseButtonText = AppDialog.CloseText;
                // A default Close would take the dialog's red accent, so Close gets focus instead and Enter still closes.
                AppDialog.FocusClose(dialog);
                deferral.Complete();
            }
        };

        await DialogLease.MainWindow.ShowAsync(dialog, "Delete transcription history");
    }

    /// <summary>
    /// Destructive "delete everything" confirm. A 3-second hold — pointer, or Space or Enter on the
    /// focused hold target (UI-40) — enables the red primary button. On success the app exits via
    /// <see cref="DataErasureService"/>; a partial failure keeps the dialog open with guidance.
    /// </summary>
    private async Task ShowDeleteAllDialogAsync()
    {
        const string holdPrompt = "Press and hold to confirm (3s)";
        var status = new TextBlock
        {
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            FontSize = AppDialog.NoteFontSize,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 8, 0, 0),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);

        var holdLabel = new TextBlock
        {
            Text = holdPrompt,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(holdLabel, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        // UI-40: focusable, so the hold works from the keyboard too; a Border exposes no Invoke, so a
        // screen reader's single activation cannot skip the hold.
        var holdBorder = new Border
        {
            Child = holdLabel,
            Background = AppTheme.Brush(AppTheme.ContentBg),
            BorderBrush = AppTheme.Brush(AppTheme.AccentAmber),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 12, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(holdBorder, "Press and hold Space for 3 seconds to confirm");

        const string bodyText =
            "This permanently deletes your VoiceWink data on this device: settings, " +
            "API keys, license activation, transcription history, recordings, generated images, " +
            "downloaded models, and logs. VoiceWink will close.";
        var dialog = AppDialog.Confirm("Delete all my data?", bodyText, "Delete all data", destructive: true, this.XamlRoot);
        dialog.IsPrimaryButtonEnabled = false;
        AppDialog.SetContent(dialog, new StackPanel { Children = { AppDialog.Body(bodyText), holdBorder, status } });

        // One dialog-owned timer: 100 ms ticks, 30 ticks = 3 s. A second input never starts a second
        // timer, a key hold is re-checked on every tick (its KeyUp can go to another window), and the
        // hold resets on release, pointer exit, cancel, capture loss, focus loss, window deactivation
        // and close. Only a completed hold enables the primary button.
        var holdTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var ticks = 0;
        var confirmed = false;
        Windows.System.VirtualKey? heldKey = null;

        // LiveSetting alone announces nothing in WinUI 3; the peer has to raise the change.
        static void AnnounceLiveRegion(TextBlock target) =>
            (Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.FromElement(target)
                ?? Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(target))
                ?.RaiseAutomationEvent(Microsoft.UI.Xaml.Automation.Peers.AutomationEvents.LiveRegionChanged);

        void SetHoldText(string text)
        {
            if (holdLabel.Text == text) return; // a change only, so Narrator hears each second once
            holdLabel.Text = text;
            AnnounceLiveRegion(holdLabel);
        }

        void SetStatusText(string text)
        {
            status.Text = text;
            status.Visibility = Visibility.Visible;
            AnnounceLiveRegion(status);
        }

        void StopHold()
        {
            holdTimer.Stop();
            ticks = 0;
            heldKey = null;
            if (!confirmed) SetHoldText(holdPrompt);
        }

        void StartHold(Windows.System.VirtualKey? key)
        {
            if (confirmed || holdTimer.IsEnabled) return;
            heldKey = key;
            ticks = 0;
            SetHoldText("Keep holding… 3s");
            holdTimer.Start();
        }

        holdTimer.Tick += (_, _) =>
        {
            if (heldKey is { } key && !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
                    .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down))
            {
                StopHold();
                return;
            }
            if (++ticks >= 30)
            {
                confirmed = true;
                StopHold();
                SetHoldText("Confirmed. Select Delete all data.");
                dialog.IsPrimaryButtonEnabled = true;
                return;
            }
            SetHoldText($"Keep holding… {Math.Max(1, (int)Math.Ceiling((30 - ticks) / 10.0))}s");
        };

        void OnWindowActivated(object _, WindowActivatedEventArgs args)
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated && !confirmed) StopHold();
        }
        // Subscribed on Opened, so a dialog the busy dialog slot never showed leaves no handler behind.
        var mainWindow = App.MainWindowInstance;
        dialog.Opened += (_, _) => { if (mainWindow != null) mainWindow.Activated += OnWindowActivated; };

        holdBorder.PointerPressed += (_, _) => StartHold(null);
        holdBorder.PointerReleased += (_, _) => { if (!confirmed) StopHold(); };
        holdBorder.PointerExited += (_, _) => { if (!confirmed) StopHold(); };
        holdBorder.PointerCanceled += (_, _) => { if (!confirmed) StopHold(); };
        holdBorder.PointerCaptureLost += (_, _) => { if (!confirmed) StopHold(); };
        holdBorder.KeyDown += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)) return;
            e.Handled = true; // repeats too, so they never scroll the dialog or reach its buttons
            if (e.KeyStatus.WasKeyDown) return;
            StartHold(e.Key);
        };
        holdBorder.KeyUp += (_, e) =>
        {
            if (e.Key is not (Windows.System.VirtualKey.Space or Windows.System.VirtualKey.Enter)) return;
            e.Handled = true;
            if (!confirmed && heldKey == e.Key) StopHold();
        };
        holdBorder.LostFocus += (_, _) => { if (!confirmed) StopHold(); };
        dialog.Closed += (_, _) =>
        {
            if (mainWindow != null) mainWindow.Activated -= OnWindowActivated;
            StopHold();
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            // Keep the dialog open while we delete; only a partial failure surfaces back here
            // (on success the erasure service exits the process).
            var deferral = args.GetDeferral();
            args.Cancel = true;
            try
            {
                var result = await App.Services.GetRequiredService<DataErasureService>().DeleteAllAsync();
                SetStatusText(result.Message);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Delete-all failed");
                SetStatusText("Deletion couldn't be completed.");
            }
            finally
            {
                deferral.Complete();
            }
        };

        try
        {
            await DialogLease.MainWindow.ShowAsync(dialog, "Delete all data");
        }
        finally
        {
            // Also when ShowAsync threw after Opened, so Closed never ran.
            if (mainWindow != null) mainWindow.Activated -= OnWindowActivated;
            StopHold();
        }
    }

    /// <summary>Minimal informational dialog (single close button).</summary>
    private Task ShowInfoAsync(string title, string message) => AppTheme.ShowMessageAsync(XamlRoot, title, message);

    /// <summary>
    /// General section — theme plus the two startup behaviours. Created 2026-08-04 in the
    /// grouping pass: these were four ungrouped cards at the head of the page, which is why the
    /// page opened with no orientation. Crash reporting deliberately does NOT live here — it is a
    /// privacy consent and moved to Diagnostics, and GPU acceleration moved to the Models page in
    /// UI-11 — it is an engine setting, and the speed stars it changes are rendered there.
    /// </summary>
    /// <param name="settingsSvc">Resolved once by <c>BuildUI</c> and passed in — AGENTS.md forbids
    /// adding new <c>App.Services</c> locator lookups, and this method is new (Codex diff review).
    /// The thirteen pre-existing lookups in this file are left alone; the rule is about not adding
    /// more.</param>
    private Border BuildGeneralCard(SettingsService settingsSvc)
    {
        var sectionHeader = AppTheme.CreateSectionHeader("General");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var themeCombo = AppTheme.CreateComboSetting("Theme",
            ["Dark", "Light", "System"],
            _viewModel.ThemeMode,
            v => _viewModel.ThemeMode = v);
        StripCardBorder(themeCombo);

        var launchAtLogin = AppTheme.CreateToggleSetting(
            "Launch at login",
            "Start VoiceWink automatically when you sign in to Windows",
            _viewModel.LaunchAtLogin,
            v => _viewModel.LaunchAtLogin = v);
        StripCardBorder(launchAtLogin);

        // UI-11: the GPU acceleration row moved to the Models page, directly above the local model
        // rows whose speed stars it governs. Its whole operation lives in GpuAccelerationPreference,
        // which "Reset all settings" also calls — this VM keeps no cached copy of the key.

        var startMinimized = AppTheme.CreateToggleSetting(
            "Start minimized",
            "Start VoiceWink minimized to the system tray instead of showing the main window",
            settingsSvc.GetBool(AppDefaults.StartMinimized, true),
            v => settingsSvc.SetBool(AppDefaults.StartMinimized, v));
        StripCardBorder(startMinimized);

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(sectionHeader);
        content.Children.Add(themeCombo);
        content.Children.Add(launchAtLogin);
        content.Children.Add(startMinimized);
        return AppTheme.CreateCard(content);
    }

    /// <summary>SET-6: finds a setting on any page by name; a result opens its page at the setting.</summary>
    private StackPanel BuildSearch()
    {
        const string name = "Search all settings";
        var searchBox = new TextBox { PlaceholderText = name, MinHeight = 34, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(searchBox, name);
        var summary = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Margin = new Thickness(0, 8, 0, 8),
            Visibility = Visibility.Collapsed
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(summary, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var results = new StackPanel { Spacing = 4 };

        searchBox.TextChanged += (_, _) =>
        {
            var found = Find();
            results.Children.Clear();
            foreach (var setting in found) results.Children.Add(BuildSearchResult(setting));

            var text = string.IsNullOrWhiteSpace(searchBox.Text) ? ""
                : found.Count switch { 0 => "No settings found", 1 => "1 setting", var count => $"{count} settings" };
            if (summary.Text == text) return;
            summary.Text = text;
            summary.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (text.Length > 0) AppDialog.AnnounceLiveRegion(summary);
        };
        searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Escape && searchBox.Text.Length > 0) searchBox.Text = "";
            else if (e.Key == global::Windows.System.VirtualKey.Enter && Find() is [var first, ..])
                App.MainWindowInstance?.NavigateToSetting(first);
            else return;
            e.Handled = true;
        };
        return new StackPanel { Margin = new Thickness(0, 0, 0, 12), Children = { searchBox, summary, results } };

        List<SettingEntry> Find() => [.. SettingsIndex.Find(searchBox.Text).Where(s => s != SettingsIndex.ImageHotkey || ImageHotkeyShown)];
    }

    private static Button BuildSearchResult(SettingEntry setting)
    {
        var page = SettingsIndex.PageName(setting);
        var label = new TextBlock
        {
            Text = setting.Label,
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var pageText = new TextBlock
        {
            Text = page,
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(pageText, 1);
        var button = AppTheme.CreateCardButton(new Grid
        {
            ColumnSpacing = 12,
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Children = { label, pageText }
        }, (_, _) => App.MainWindowInstance?.NavigateToSetting(setting));
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, $"{setting.Label}, {page}");
        return button;
    }

    // A field, because a reset or an import rebuilds the page.
    private bool _advancedOpen;
    private Action _applyAdvanced = () => { };

    /// <summary>SET-6: opens the Advanced group for a link or a search result inside it.</summary>
    internal void OpenAdvanced()
    {
        _advancedOpen = true;
        _applyAdvanced();
    }

    /// <summary>SET-6: the settings almost nobody changes after the first day, collapsed; never one about privacy, updates or what is kept.</summary>
    private StackPanel BuildAdvancedGroup(SettingsService settingsSvc)
    {
        var minimizeToTray = AppTheme.CreateToggleSetting(
            "Minimize to tray",
            "When you minimize the window, hide it to the system tray instead of the taskbar",
            settingsSvc.GetBool(AppDefaults.MinimizeToTray, true),
            v => settingsSvc.SetBool(AppDefaults.MinimizeToTray, v));
        StripCardBorder(minimizeToTray);

        var trailingSpace = AppTheme.CreateToggleSetting(
            "Trailing space",
            "Append a space after pasted text",
            _viewModel.AppendTrailingSpace,
            v => _viewModel.AppendTrailingSpace = v);
        StripCardBorder(trailingSpace);

        // Audio resumption delay slider
        var resumptionLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Text = $"Unmute delay after recording: {_viewModel.AudioResumptionDelay:F1}s",
            Margin = new Thickness(4, 8, 0, 0)
        };
        var resumptionSlider = new Slider
        {
            Minimum = 0,
            Maximum = 3,
            StepFrequency = 0.1,
            Value = _viewModel.AudioResumptionDelay,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(4, 0, 4, 0)
        };
        // Not LabeledBy: the label carries the value, which Narrator already reads from the slider (A11Y-4).
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(resumptionSlider, "Unmute delay after recording, in seconds");
        resumptionSlider.ValueChanged += (_, e) =>
        {
            _viewModel.AudioResumptionDelay = Math.Round(e.NewValue, 1);
            resumptionLabel.Text = $"Unmute delay after recording: {_viewModel.AudioResumptionDelay:F1}s";
        };

        // Clipboard restore delay slider
        var restoreDelayLabel = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            Text = $"Clipboard restore delay: {_viewModel.ClipboardRestoreDelay:F1}s",
            Margin = new Thickness(4, 8, 0, 0)
        };
        var restoreDelaySlider = new Slider
        {
            Minimum = 0.5,
            Maximum = 5,
            StepFrequency = 0.5,
            Value = _viewModel.ClipboardRestoreDelay,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(4, 0, 4, 0)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(restoreDelaySlider, "Clipboard restore delay, in seconds");
        restoreDelaySlider.ValueChanged += (_, e) =>
        {
            _viewModel.ClipboardRestoreDelay = Math.Round(e.NewValue, 1);
            restoreDelayLabel.Text = $"Clipboard restore delay: {_viewModel.ClipboardRestoreDelay:F1}s";
        };

        var card = AppTheme.CreateCard(new StackPanel
        {
            Spacing = 4,
            Children = { minimizeToTray, trailingSpace, resumptionLabel, resumptionSlider, restoreDelayLabel, restoreDelaySlider }
        });

        var title = new TextBlock
        {
            Text = "Advanced",
            FontSize = 14,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = new FontIcon
        {
            FontSize = 10,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(chevron, 1);
        var row = AppTheme.CreateCardButton(new Grid
        {
            ColumnDefinitions =
            {
                new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) },
                new ColumnDefinition { Width = GridLength.Auto }
            },
            Children = { title, chevron }
        }, (_, _) =>
        {
            _advancedOpen = !_advancedOpen;
            _applyAdvanced();
        });
        row.HorizontalAlignment = HorizontalAlignment.Stretch;
        row.Margin = new Thickness(0, 0, 0, 12);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, "Advanced");

        _applyAdvanced = () =>
        {
            card.Visibility = _advancedOpen ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = _advancedOpen ? "\uE70E" : "\uE70D"; // ChevronUp / ChevronDown
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(row, _advancedOpen ? "Expanded" : "Collapsed");
        };
        _applyAdvanced();
        return new StackPanel { Children = { row, card } };
    }

    /// <summary>
    /// Diagnostics section — the two REL-17 consent toggles (prompt/output trace with its REL-21
    /// image sub-option, and debug audio retention).
    ///
    /// <para><b>Moved here from the Log Viewer page on 2026-08-04 (owner).</b> REL-17 originally put
    /// them there on the reasoning that "the person staring at logs is exactly the person about to
    /// report them" — overridden because four toggle cards plus wrapping descriptions squeezed that
    /// page's actual log pane down to a sliver. Settings is where toggles live; the Log Viewer keeps
    /// only the two that change how the log VIEW behaves.</para>
    ///
    /// <para>The consent apply rule stays <c>DiagnosticsConsent.Apply</c> (a failed persist always
    /// ends OFF in memory — a failed opt-out must never resume collection, a failed opt-in must
    /// never stay active). This page owns the VISIBLE half: revert the actual switch and show an
    /// error line, so a control never displays a state the app is not in. The latch stops the
    /// programmatic revert from re-entering the Toggled callback.</para>
    /// </summary>
    /// <param name="settings">Resolved once by <c>BuildUI</c> and passed in — see
    /// <see cref="BuildGeneralCard"/>.</param>
    private Border BuildDiagnosticsCard(SettingsService settings)
    {
        var sectionHeader = AppTheme.CreateSectionHeader("Diagnostics");
        sectionHeader.Margin = new Thickness(0, 0, 0, 12);

        var consentError = new TextBlock
        {
            Foreground = AppTheme.Brush(AppTheme.WarningText),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 4, 0, 0),
        };
        var consentReverting = false;
        void ApplyDiagnosticsConsent(string key, bool requested, ToggleSwitch toggle)
        {
            if (consentReverting) return;
            ShowConsentResult(Helpers.DiagnosticsConsent.Apply(settings, key, requested), key, toggle);
        }
        // The VISIBLE half of every consent apply on this card (the three DiagnosticsConsent rows
        // and the crash-reporting row, whose apply also drives the SDK and the log sink): revert
        // the switch and show the error line when the write did not land.
        void ShowConsentResult(Helpers.DiagnosticsConsent.ConsentApplyResult result, string key, ToggleSwitch toggle)
        {
            if (result.Persisted)
            {
                consentError.Visibility = Visibility.Collapsed;
                return;
            }
            Serilog.Log.Warning("Failed to persist diagnostics toggle {Key}; forced off", key);
            if (toggle.IsOn != result.Effective)
            {
                consentReverting = true;
                try { toggle.IsOn = result.Effective; }
                finally { consentReverting = false; }
            }
            // Honest copy: the on-disk value could not be updated, so a previously-saved ON may
            // come back at next launch — say so instead of promising "stays off".
            consentError.Text = "This setting couldn't be saved. It's off for now, but it may " +
                "turn back on when VoiceWink restarts — free up disk space and toggle it again.";
            consentError.Visibility = Visibility.Visible;
        }

        // REL-21's image option is a PEER ROW, not a child (owner, 2026-08-04). It shipped three
        // ways before this: a separate card inset 24 px, an indented row with a left hairline, and
        // a flush row with a divider — the indent was rejected each time and the divider with it.
        // So: an ordinary sibling row, renamed to read as one ("Log image generation prompts"
        // parallels "Log prompts and outputs"; "Include…" only made sense while it was a child).
        //
        // CONSTRUCTION ORDER IS LOAD-BEARING (Kimi plan review): the image row must exist before
        // the parent, because the parent's lambda captures its switch. Built parent-first this
        // compiles and then throws on the first toggle.
        ToggleSwitch includeImagePromptsSwitch = null!;
        var includeImagePromptsToggle = AppTheme.CreateToggleSetting(
            "Log image generation prompts",
            // RAW-only since 2026-09-13: the redacted summary line for an image generation is
            // always kept (op, provider, model, size options, the description's length), so this
            // row must say what it alone controls — the prompt's TEXT in prompts-*.log — or a user
            // who leaves it off is told less than the file holds (Codex plan round Blocker).
            "Writes image prompts, in full, to prompts-*.log. A redacted summary (text replaced by its length) is always kept for 7 days.",
            settings.GetBool(AppDefaults.PromptTraceIncludeImagePrompts, false),
            v => ApplyDiagnosticsConsent(AppDefaults.PromptTraceIncludeImagePrompts, v, includeImagePromptsSwitch),
            out includeImagePromptsSwitch);
        StripCardBorder(includeImagePromptsToggle);
        // Still greys out while the parent is off — that is EXISTING behaviour and this change is
        // layout-only. A peer that disables with its neighbour is unusual, but the alternative
        // (always enabled) would let the user set a value that has no effect, and removing the gate
        // is a functional change, not a UI one.
        includeImagePromptsSwitch.IsEnabled = settings.GetBool(AppDefaults.PromptTraceLoggingOptIn, false);

        ToggleSwitch promptTraceSwitch = null!;
        var promptTraceToggle = AppTheme.CreateToggleSetting(
            "Log prompts and outputs",
            // REL-34: this line is the WHOLE consent surface — ApplyDiagnosticsConsent shows no
            // dialog, so it is the only place a user is told what turning this on records. It said
            // "prompts and responses", which reads as an LLM exchange and never says that the words
            // the recogniser produced are written to a file. They are: PromptTraceOp carries
            // TranscriptionOutput, FileTranscriptionOutput and EnhancementOutput, so that text lands
            // here whether or not any AI enhancement ran. Name it.
            //
            // "from dictation and files", not "your speech": FileTranscriptionOutput is written by
            // the Transcribe File page, where the audio is a file the user CHOSE and the words in it
            // may be someone else's — an interview, a meeting recording. A list like this reads as
            // exhaustive, so naming only the user's own speech would be a narrower consent statement
            // than the vague wording it replaces (self-review pass).
            //
            // THE LIST IS COMPLETE, and that is the fix for its exhaustive reading (Codex diff r1
            // Blocker). Two more user-authored things ride the raw file and the first wording named
            // neither:
            //   - the APP MODE NAME, written verbatim under PromptTraceOp.LanguageResolution
            //     (MainViewModel's preflight; the name is free text the user typed into the App
            //     Modes dialog's Name box, so it can be anything).
            //   - the DICTIONARY AND TRIGGER WORDS, which ride the traced query string of the
            //     Deepgram / ElevenLabs / OpenAI transcription entries. the privacy policy (v5 §7 at the time) named both
            //     and the report dialog's own advisory names the Dictionary half, so omitting them
            //     here made this surface NARROWER than the shipped policy — the fail-open direction
            //     for a consent line.
            // Image prompts are deliberately still absent: they need the SIBLING toggle as well
            // (PromptTraceLog.ShouldWriteRaw gates image ops in the raw file; the sidecar is always
            // kept), and that row states its own scope. So this line must not make an unqualified "everything you send" claim either —
            // it enumerates exactly what THIS toggle alone authorises.
            //
            // The LABEL is untouched on purpose — ReportOptionAvailability quotes it back to the user
            // ("\"Log prompts and outputs\" controls whether they are recorded"), pinned by
            // ReportOptionAvailabilityTests.
            "Writes to prompts-*.log, in full: your prompts, transcribed text from dictation and " +
            "files, AI responses, the App Mode name, and the Dictionary and trigger words sent with them. " +
            "A redacted summary (text replaced by its length) is always kept for 7 days.",
            settings.GetBool(AppDefaults.PromptTraceLoggingOptIn, false),
            v =>
            {
                ApplyDiagnosticsConsent(AppDefaults.PromptTraceLoggingOptIn, v, promptTraceSwitch);
                // Read the SWITCH, not v: a failed persist re-enters this lambda through the
                // consent revert (which assigns IsOn under the reverting latch, re-firing
                // Toggled), and at that point v is the value the user asked for, not the value
                // the app is actually in. The image row's persisted value is deliberately left
                // alone — a stored preference must not be rewritten because a different toggle
                // moved, and PromptTraceLog.ShouldWriteRaw short-circuits raw tracing on the parent anyway.
                includeImagePromptsSwitch.IsEnabled = promptTraceSwitch.IsOn;
            },
            out promptTraceSwitch);
        StripCardBorder(promptTraceToggle);

        ToggleSwitch keepRecordingsSwitch = null!;
        var keepRecordingsToggle = AppTheme.CreateToggleSetting(
            "Keep audio recordings",
            // REL-23: quiet recordings get a volume boost before transcription; with this on, the
            // pre-boost original is kept too — the consent copy must count both files.
            "Keeps each recording in Recordings\\Debug for 7 days (plus the pre-boost original when a volume boost was applied).",
            settings.GetBool(AppDefaults.KeepRecordingsForDebug, false),
            v => ApplyDiagnosticsConsent(AppDefaults.KeepRecordingsForDebug, v, keepRecordingsSwitch),
            out keepRecordingsSwitch);
        StripCardBorder(keepRecordingsToggle);

        // Crash reporting joins them (owner, 2026-08-04): it is a privacy/diagnostics consent
        // toggle, and it sat in the window-behaviour cluster at the top of the page only because
        // that is where it was added. Off by default. Since the launch defaults audit
        // (2026-09-13) it takes the SAME durable fail-OFF apply as the three rows above and
        // attaches or detaches the Sentry log sink in this session (CrashReportingConsent) —
        // the copy used to promise the change only after a restart, because the logger was
        // rebuilt only at startup. CrashReportingConsentTests keeps that sentence out.
        ToggleSwitch crashReportingSwitch = null!;
        var crashReporting = AppTheme.CreateToggleSetting(
            "Send crash reports",
            // The consent surface after onboarding: the same text as the onboarding step (A42 D6).
            Helpers.CrashReportingConsent.ConsentText,
            settings.GetBool(AppDefaults.CrashReportingOptIn, false),
            v =>
            {
                if (consentReverting) return;
                ShowConsentResult(
                    Helpers.CrashReportingConsent.Apply(settings, v, App.ReattachLogSinks),
                    AppDefaults.CrashReportingOptIn, crashReportingSwitch);
            },
            out crashReportingSwitch);
        StripCardBorder(crashReporting);

        // UI-25 (owner, 2026-10-13): the Log Viewer opens from here, beside the toggles that decide
        // what the logs hold — and, since 2026-10-14, from its own entry under More in the sidebar.
        var openLogViewerButton = AppTheme.CreateSecondaryButton("Open Log Viewer",
            (_, _) => App.MainWindowInstance?.NavigateToPage("logviewer"));
        openLogViewerButton.HorizontalAlignment = HorizontalAlignment.Left;
        openLogViewerButton.Margin = new Thickness(0, 8, 0, 0);

        var content = new StackPanel { Spacing = 4 };
        content.Children.Add(sectionHeader);
        content.Children.Add(promptTraceToggle);
        content.Children.Add(includeImagePromptsToggle);
        content.Children.Add(keepRecordingsToggle);
        content.Children.Add(crashReporting);
        content.Children.Add(consentError);
        content.Children.Add(openLogViewerButton);
        content.Children.Add(BuildConnectionCheckRow());
        return AppTheme.CreateCard(content);
    }

    /// <summary>
    /// Strips the card-style border/background from a setting row so it can
    /// live inside an outer card without double-boxing.
    /// </summary>
    /// <remarks>A local alias so this file's ~20 call sites stay short. The implementation moved
    /// to <see cref="AppTheme.StripCardBorder"/> in UI-11, when the Models page needed it too.</remarks>
    private static void StripCardBorder(Border border) => AppTheme.StripCardBorder(border);

    /// <summary>
    /// Show an info dialog explaining that a hotkey can't be used because it's
    /// already the recording hotkey (hard block — can't override).
    /// </summary>
    private async Task ShowBlockedHotkeyDialogAsync(string hotkey, string role)
    {
        try
        {
            if (this.XamlRoot == null) return;

            var dialog = AppDialog.Message("Hotkey unavailable",
                $"{HotkeyKeyDisplay.Describe(hotkey)} is your {role} hotkey and cannot be reassigned. Choose a different key.",
                this.XamlRoot);

            await DialogLease.MainWindow.ShowAsync(dialog, "Hotkey unavailable");
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to show blocked hotkey dialog");
        }
    }

    /// <summary>
    /// Describe what the hotkey conflict is (for the confirmation dialog). Null if no conflict.
    /// </summary>
    /// <remarks>
    /// Asks <see cref="HotkeyConflictScan"/> rather than enumerating roles here. This page used to
    /// carry its own list, as did onboarding and the prompt dialog, and each was incomplete in a
    /// different way — five review rounds found four of them. A screen that holds no list cannot
    /// hold an incomplete one.
    /// </remarks>
    private string? GetConflictDescription(string hotkey, HotkeyRole editing)
    {
        var collisions = HotkeyConflictScan.ForRole(_viewModel.HotkeySnapshot(), hotkey, editing);
        if (collisions.Count == 0) return null;

        var first = collisions[0];
        var displayed = HotkeyKeyDisplay.Describe(hotkey);
        return first.IsPrompt
            ? $"{displayed} is assigned to {first.Describe()}. It will be cleared."
            : $"{displayed} is currently {first.Describe()}. It will be reassigned.";
    }

    /// <summary>
    /// Show a confirmation dialog for hotkey conflicts.
    /// Returns true if the user confirms the override.
    /// </summary>
    private async Task<bool> ShowHotkeyConflictDialogAsync(string hotkey, string conflictDescription)
    {
        try
        {
            if (this.XamlRoot == null) return false;

            var dialog = AppDialog.Confirm("Hotkey conflict", conflictDescription, "Override", destructive: false, this.XamlRoot);
            // Overriding clears another binding, so Enter keeps cancelling, as before.
            dialog.DefaultButton = ContentDialogButton.Close;

            var result = await DialogLease.MainWindow.ShowAsync(dialog, "Hotkey conflict");
            return result == ContentDialogResult.Primary;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Failed to show hotkey conflict dialog");
            return false;
        }
    }

    /// <summary>
    /// Clear whatever the confirmed hotkey collides with — every role AND every prompt, from the
    /// one scan, so nothing can be missed by an out-of-date list.
    /// </summary>
    private void ClearConflictingHotkey(string hotkey, HotkeyRole editing)
    {
        var collisions = HotkeyConflictScan.ForRole(_viewModel.HotkeySnapshot(), hotkey, editing);
        if (collisions.Count == 0) return;

        foreach (var collision in collisions)
        {
            if (collision.Role is { } role) _viewModel.SetHotkey(role, "");
        }

        var clearedPromptIds = collisions.Where(c => c.IsPrompt).Select(c => c.PromptId!).ToHashSet(StringComparer.Ordinal);
        if (clearedPromptIds.Count > 0)
        {
            // HKY-17: the service also refreshes the AI Enhancement view model's copy.
            App.Services.GetRequiredService<Services.AIEnhancement.AIEnhancementService>().ClearPromptHotkeys(clearedPromptIds);

            // Re-register prompt hotkeys so the cleared keys leave the hook.
            ((App)App.Current).RegisterPromptHotkeys();
        }

        App.Services.GetRequiredService<Services.Input.HotkeyService>().ReloadHotkeys();
    }
}

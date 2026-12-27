using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Serilog;
using VoiceWink.Controls;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.AppMode;
using VoiceWink.Services.Transcription;
using VoiceWink.ViewModels;
using VoiceWink.Views.Dialogs;

namespace VoiceWink.Views.Pages;

/// <summary>
/// App Mode page — per-app recording configuration.
/// All UI built in code to bypass PRI/XAML resource loading issues.
/// </summary>
public sealed class AppModePage : Page
{
    private static ILogger Logger => Log.ForContext<AppModePage>();

    private readonly AppModeManager _manager;
    private readonly ModelDownloadManager _modelDownloader;
    private readonly AIEnhancementService _enhancement;
    private StackPanel? _configList;
    // APM-6: updated in place, so a recording never rebuilds the cards under the keyboard focus.
    private readonly Dictionary<string, TextBlock> _lastAppliedLines = new();

    public AppModePage()
    {
        RequestedTheme = AppTheme.ElementTheme;
        _manager = App.Services.GetRequiredService<AppModeManager>();
        _modelDownloader = App.Services.GetRequiredService<ModelDownloadManager>();
        _enhancement = App.Services.GetRequiredService<AIEnhancementService>();

        BuildUI();

        Loaded += (_, _) =>
        {
            Detach();
            _manager.RuleApplied += OnRuleApplied;
            foreach (var id in _lastAppliedLines.Keys) ShowLastApplied(id);
        };
        Unloaded += (_, _) => Detach();
    }

    private void Detach() => _manager.RuleApplied -= OnRuleApplied;

    private void OnRuleApplied(string ruleId) => this.EnqueueWhileLoaded(Detach, () => ShowLastApplied(ruleId));

    private void ShowLastApplied(string ruleId)
    {
        if (!_lastAppliedLines.TryGetValue(ruleId, out var line) || _manager.LastApplied(ruleId) is not { } use) return;
        // A date, not "Today": this page can stay open in the tray past midnight.
        line.Text = $"Last applied in {RunningAppList.ShownProcessName(use.ProcessName)}: {use.AppliedUtc.ToLocalTime():MMM dd, HH:mm}";
        line.Visibility = Visibility.Visible;
    }

    private void BuildUI()
    {
        var header = AppTheme.CreatePageHeader(
            "App Mode",
            "Create per-app configurations that auto-activate based on the focused window.");

        var addButton = AppTheme.CreateAccentButton("+ Add configuration", (_, _) =>
        {
            // Open the editor on a fresh (not-yet-persisted) config — mirrors the Enhancement
            // page's "+ Add Prompt". The config is added to the manager ONLY on a valid Save
            // (ShowEditConfigDialog isNew), so a cancelled add leaves no stub "New Config" behind.
            ShowEditConfigDialog(
                new AppModeConfig { Name = "", ProcessPatterns = [], IsEnabled = false },
                isNew: true);
        });
        addButton.HorizontalAlignment = HorizontalAlignment.Left;

        var templateBtn = AppTheme.CreateSecondaryButton("Add from template", (_, _) =>
        {
            ShowTemplateDialog();
        });
        templateBtn.HorizontalAlignment = HorizontalAlignment.Left;

        var buttonRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(0, 0, 0, AppTheme.SectionSpacing),
            Children = { addButton, templateBtn }
        };

        _configList = new StackPanel { Spacing = 12 };
        RefreshList();

        var outerStack = new StackPanel
        {
            Children = { header, buttonRow, _configList }
        };

        AppTheme.SetPageScrollContent(this, outerStack);
    }

    private void RefreshList()
    {
        if (_configList == null) return;
        _configList.Children.Clear();
        _lastAppliedLines.Clear();

        var configs = _manager.GetConfigs();

        if (configs.Count == 0)
        {
            _configList.Children.Add(CreateEmptyState());
            return;
        }

        var overlaps = AppModeOverlap.Lines(configs);

        // Display-only alphabetical sort by name (UAT 2026-07-22). GetConfigs() returns the
        // live cached list used for activation matching — order it for display without mutating it.
        foreach (var config in configs.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase))
            _configList.Children.Add(CreateConfigCard(config, overlaps.GetValueOrDefault(config.Id)));
    }

    private Border CreateEmptyState()
    {
        var icon = new FontIcon
        {
            Glyph = "\uE7AC",
            FontSize = 36,
            Foreground = AppTheme.Brush(AppTheme.DimText),
            Margin = new Thickness(0, 0, 0, 12)
        };

        var title = new TextBlock
        {
            Text = "No configurations yet",
            FontSize = 16,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center
        };

        var desc = new TextBlock
        {
            Text = "Add a configuration to customize transcription and enhancement behavior for specific applications.",
            FontSize = 13,
            Foreground = AppTheme.Brush(AppTheme.SubtleText),
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = Microsoft.UI.Xaml.TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 360,
            Margin = new Thickness(0, 4, 0, 0)
        };

        var content = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Padding = new Thickness(0, 32, 0, 32),
            Children = { icon, title, desc }
        };

        return AppTheme.CreateCard(content);
    }

    // ────────────────────────────────────────────────────────────────
    // Config card — mirrors Enhancement page prompt card pattern
    // ────────────────────────────────────────────────────────────────

    private Border CreateConfigCard(AppModeConfig config, List<string>? overlaps)
    {
        // ── Name ──
        var nameBlock = new TextBlock
        {
            Text = config.Name,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = AppTheme.Brush(AppTheme.TextPrimary),
            TextWrapping = TextWrapping.Wrap
        };

        // ── Process pattern pills ── wrap so many or long patterns never run past a narrow card (UI-48).
        var pillsPanel = new FlowPanel
        {
            HorizontalSpacing = 6,
            VerticalSpacing = 6,
            Margin = new Thickness(0, 8, 0, 0)
        };

        var hasPatterns = config.ProcessPatterns.Length > 0
            && config.ProcessPatterns.Any(p => !string.IsNullOrWhiteSpace(p));

        if (hasPatterns)
        {
            foreach (var pattern in config.ProcessPatterns)
            {
                if (!string.IsNullOrWhiteSpace(pattern))
                    pillsPanel.Children.Add(CreateProcessPill(pattern));
            }
        }
        else
        {
            pillsPanel.Children.Add(CreateWarningPill("No process pattern \u2014 config will never activate"));
        }

        // ── Override info ──
        var overridePanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Spacing = 2 };

        if (!string.IsNullOrEmpty(config.ModelOverride))
        {
            var modelDisplay = ModelDisplayName.Resolve(config.ModelOverride);
            overridePanel.Children.Add(CreateOverrideText($"Model: {modelDisplay}"));
        }
        if (!string.IsNullOrEmpty(config.LanguageOverride))
        {
            var langDisplay = ModelManagementViewModel.GetLanguageDisplayName(config.LanguageOverride);
            overridePanel.Children.Add(CreateOverrideText($"Language: {langDisplay}"));
        }
        if (config.NoEnhancement)
            overridePanel.Children.Add(CreateOverrideText("No enhancement"));
        else if (!string.IsNullOrEmpty(config.LinkedEnhancementId))
        {
            var linked = _enhancement.GetPrompts()
                .FirstOrDefault(p => p.Id == config.LinkedEnhancementId);
            if (linked != null)
                overridePanel.Children.Add(CreateOverrideText($"Enhancement: {TitleOf(linked)}"));
            else
                overridePanel.Children.Add(CreateOverrideText("Enhancement: (deleted)",
                    AppTheme.WarningText));
        }

        if (overridePanel.Children.Count == 0)
            overridePanel.Children.Add(CreateOverrideText("No overrides configured"));

        foreach (var overlap in overlaps ?? [])
            overridePanel.Children.Add(CreateOverrideText(overlap));

        var lastApplied = CreateOverrideText("");
        lastApplied.Visibility = Visibility.Collapsed;
        overridePanel.Children.Add(lastApplied);
        _lastAppliedLines[config.Id] = lastApplied;
        ShowLastApplied(config.Id);

        // ── Active badge ──
        var activeBadge = new TextBlock
        {
            Text = "Active",
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = AppTheme.Brush(AppTheme.AccentGreenText),
            Visibility = config.IsEnabled ? Visibility.Visible : Visibility.Collapsed,
            Margin = new Thickness(0, 6, 0, 0)
        };

        // ── Action buttons (same pattern as Enhancement page) ──
        var buttonsRow = new FlowPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalSpacing = 8,
            VerticalSpacing = 8
        };

        var activateBtn = AppTheme.CreateSecondaryButton(
            config.IsEnabled ? "Deactivate" : "Activate",
            (_, _) =>
            {
                config.IsEnabled = !config.IsEnabled;
                _manager.UpdateConfig(config);
                RefreshList();
            });
        // Not the AI Enhancement page's Activate: several app modes can be on at once.
        ToolTipService.SetToolTip(activateBtn, config.IsEnabled
            ? "Stops applying these settings"
            : "Applies these settings in the apps listed here");
        buttonsRow.Children.Add(activateBtn);

        var editBtn = AppTheme.CreateSecondaryButton("Edit", (_, _) =>
        {
            ShowEditConfigDialog(config);
        });
        buttonsRow.Children.Add(editBtn);

        var deleteBtn = AppTheme.CreateDangerButton("Delete", (_, _) => ConfirmDelete(config));
        buttonsRow.Children.Add(deleteBtn);

        // ── Assemble card ──
        var innerPanel = new StackPanel
        {
            Children = { nameBlock, pillsPanel, overridePanel, activeBadge, buttonsRow }
        };

        // Active card gets a left green accent border (like Enhancement page uses blue)
        if (config.IsEnabled)
        {
            return new Border
            {
                Background = AppTheme.Brush(AppTheme.CardBg),
                BorderBrush = AppTheme.Brush(AppTheme.AccentGreen),
                BorderThickness = new Thickness(3, 1, 1, 1),
                CornerRadius = new CornerRadius(AppTheme.CardCornerRadius),
                Padding = new Thickness(AppTheme.CardPadding),
                Margin = new Thickness(0, 0, 0, 4),
                Child = innerPanel
            };
        }

        return AppTheme.CreateCard(innerPanel);
    }

    private async void ConfirmDelete(AppModeConfig config)
    {
        try
        {
            var dialog = AppDialog.Confirm(
                string.IsNullOrWhiteSpace(config.Name) ? "Delete this configuration?" : $"Delete \"{config.Name}\"?",
                "This can't be undone.", "Delete", destructive: true, this.XamlRoot);
            if (await DialogLease.MainWindow.ShowAsync(dialog, "Delete app mode") != ContentDialogResult.Primary) return;
            _manager.DeleteConfig(config.Id);
            RefreshList();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "ConfirmDelete failed");
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Edit dialog
    // ────────────────────────────────────────────────────────────────

    private async void ShowEditConfigDialog(AppModeConfig config, bool isNew = false)
    {
        try
        {
            var dialog = AppDialog.Form(isNew ? "New configuration" : "Edit configuration",
                isNew ? "Save and enable" : "Save", this.XamlRoot);
            if (isNew) dialog.SecondaryButtonText = "Save disabled";

            var nameBox = new TextBox
            {
                Text = config.Name,
                PlaceholderText = "Configuration name",
                Margin = new Thickness(0, 0, 0, 12)
            };

            // Keep Save disabled until the name has real content, so a blank New Configuration
            // can't be saved into a nameless config (mirrors the Enhancement page). An existing
            // config opens pre-filled, so Save starts enabled and only disables if cleared.
            void UpdateSaveEnabled() =>
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(nameBox.Text);
            nameBox.TextChanged += (_, _) => UpdateSaveEnabled();
            UpdateSaveEnabled();

            // Filter out the placeholder "processname" sentinel from old configs
            var existingPatterns = config.ProcessPatterns
                .Where(p => !string.IsNullOrWhiteSpace(p) && !p.Equals("processname", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var processBox = new TextBox
            {
                Text = string.Join(", ", existingPatterns),
                PlaceholderText = "e.g. chrome, firefox, slack",
                Margin = new Thickness(0, 0, 0, 4)
            };

            var processHint = AppDialog.Hint("Comma-separated process names (without .exe). Matched against the focused window.");

            var appPicker = CreateAppPicker(processBox, nameBox);

            // ── Model override: toggle + two mutually exclusive dropdowns ──
            var useDefaultModel = string.IsNullOrEmpty(config.ModelOverride);
            var isUsingDefaultModel = useDefaultModel;

            var modelOverridePanel = new StackPanel
            {
                Spacing = 4,
                Visibility = useDefaultModel ? Visibility.Collapsed : Visibility.Visible
            };

            var localModelCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "None",
                Margin = new Thickness(0, 0, 0, 4)
            };
            AppTheme.AllowParentScroll(localModelCombo);

            var downloaded = _modelDownloader.GetDownloadedModels();
            var localModels = new List<(string Name, string Display)>();

            // Catalog-claimed only, and identified by CATALOG name — the Tag is persisted as the
            // App Mode override, so tagging the on-disk spelling would write a case variant into
            // settings. Onboarding asks the same helper the same question.
            foreach (var model in InstalledCatalogModels.Known(downloaded))
            {
                localModels.Add((model.Name, model.DisplayName));
                localModelCombo.Items.Add(new ComboBoxItem
                {
                    Content = model.DisplayName,
                    Tag = model.Name
                });
            }

            if (localModels.Count != downloaded.Count)
            {
                Logger.Information(
                    "App Mode: {Skipped} downloaded model file(s) are not in the catalog and were not listed",
                    downloaded.Count - localModels.Count);
            }

            var cloudModelCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                PlaceholderText = "None",
                Margin = new Thickness(0, 0, 0, 4)
            };
            AppTheme.AllowParentScroll(cloudModelCombo);

            foreach (var cloud in CloudModels.Models)
                cloudModelCombo.Items.Add(new ComboBoxItem { Content = cloud.DisplayName, Tag = cloud.Name });

            modelOverridePanel.Children.Add(AppDialog.LabelFor(localModelCombo, "Built-in model"));
            modelOverridePanel.Children.Add(localModelCombo);
            modelOverridePanel.Children.Add(AppDialog.LabelFor(cloudModelCombo, "Cloud model"));
            modelOverridePanel.Children.Add(cloudModelCombo);

            // Pre-select current value in the correct dropdown. Canonicalized
            // (PRM-3): an oddly-cased persisted override must still match its
            // dropdown item — a failed exact preselection could clear the override on
            // Save (Codex diff review).
            bool suppressModelSync = true;
            if (!string.IsNullOrEmpty(config.ModelOverride))
            {
                var canonicalOverride = CloudModels.Canonicalize(config.ModelOverride);
                var isCloud = CloudModels.IsCloudModel(canonicalOverride);
                if (isCloud)
                {
                    foreach (ComboBoxItem item in cloudModelCombo.Items)
                    {
                        if (item.Tag is string tag && tag == canonicalOverride)
                        { cloudModelCombo.SelectedItem = item; break; }
                    }
                }
                else
                {
                    for (int i = 0; i < localModels.Count; i++)
                    {
                        // ModelOverride is a persisted settings value, so its casing is whatever was
                        // written or imported. Ordinal equality silently fails to preselect, and
                        // the dialog then looks like no override is configured.
                        if (ModelDiskReconciliation.IsSameModel(localModels[i].Name, config.ModelOverride))
                        { localModelCombo.SelectedIndex = i; break; }
                    }
                }
            }

            // Mutual exclusion: selecting one clears the other
            localModelCombo.SelectionChanged += (_, _) =>
            {
                if (suppressModelSync) return;
                if (localModelCombo.SelectedIndex >= 0)
                {
                    suppressModelSync = true;
                    cloudModelCombo.SelectedIndex = -1;
                    suppressModelSync = false;
                }
            };
            cloudModelCombo.SelectionChanged += (_, _) =>
            {
                if (suppressModelSync) return;
                if (cloudModelCombo.SelectedIndex >= 0)
                {
                    suppressModelSync = true;
                    localModelCombo.SelectedIndex = -1;
                    suppressModelSync = false;
                }
            };
            suppressModelSync = false;

            var defaultModelToggle = new ToggleSwitch
            {
                IsOn = useDefaultModel,
                OnContent = "",
                OffContent = "",
                MinWidth = 0,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -12, 0)
            };
            AppTheme.AllowParentScroll(defaultModelToggle);
            defaultModelToggle.Toggled += (_, _) =>
            {
                isUsingDefaultModel = defaultModelToggle.IsOn;
                if (defaultModelToggle.IsOn)
                {
                    modelOverridePanel.Visibility = Visibility.Collapsed;
                    suppressModelSync = true;
                    localModelCombo.SelectedIndex = -1;
                    cloudModelCombo.SelectedIndex = -1;
                    suppressModelSync = false;
                }
                else
                {
                    modelOverridePanel.Visibility = Visibility.Visible;
                }
            };
            var defaultModelLabel = AppDialog.LabelFor(defaultModelToggle, "Use default transcription model");
            defaultModelLabel.Margin = new Thickness(0);
            defaultModelLabel.VerticalAlignment = VerticalAlignment.Center;
            var useDefaultToggle = new Grid { Margin = new Thickness(0, 4, 0, 8) };
            useDefaultToggle.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            useDefaultToggle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(defaultModelLabel, 0);
            Grid.SetColumn(defaultModelToggle, 1);
            useDefaultToggle.Children.Add(defaultModelLabel);
            useDefaultToggle.Children.Add(defaultModelToggle);

            // ── Language override ──
            var languageCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 12)
            };
            AppTheme.AllowParentScroll(languageCombo);

            LanguagePickerRows.Fill(languageCombo,
                LanguagePickerRows.ForOverride(config.LanguageOverride, _enhancement.MyLanguages), config.LanguageOverride);

            // ── Enhancement override ──
            var enhancementCombo = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 0, 0, 4)
            };
            AppTheme.AllowParentScroll(enhancementCombo);

            enhancementCombo.Items.Add(new ComboBoxItem { Content = "Use default", Tag = "" });
            var noEnhancementItem = new ComboBoxItem { Content = "No enhancement" };
            enhancementCombo.Items.Add(noEnhancementItem);
            // IMG-43: a hidden enhancement this rule already names stays listed, or saving would drop the link.
            var usable = _enhancement.GetUsablePrompts();
            foreach (var p in _enhancement.GetPrompts().Where(p => usable.Contains(p) || p.Id == config.LinkedEnhancementId))
                enhancementCombo.Items.Add(new ComboBoxItem { Content = TitleOf(p), Tag = p.Id });

            enhancementCombo.SelectedIndex = 0;
            if (config.NoEnhancement)
                enhancementCombo.SelectedItem = noEnhancementItem;
            else if (!string.IsNullOrEmpty(config.LinkedEnhancementId))
            {
                foreach (ComboBoxItem item in enhancementCombo.Items)
                {
                    if (item.Tag is string tag && tag == config.LinkedEnhancementId)
                    {
                        enhancementCombo.SelectedItem = item;
                        break;
                    }
                }
            }

            var enhancementHint = AppDialog.Hint("\"Use default\" follows the AI Enhancement page. A selected enhancement runs even while AI enhancement is off. \"No enhancement\" also ignores trigger words"
                + (_enhancement.ImageGenerationOn ? ", except for images." : "."));

            AppDialog.SetContent(dialog, new StackPanel
            {
                Children =
                {
                    AppDialog.LabelFor(nameBox, "Name"),
                    nameBox,
                    AppDialog.LabelFor(processBox, "Process patterns"),
                    processBox,
                    processHint,
                    appPicker,
                    useDefaultToggle,
                    modelOverridePanel,
                    AppDialog.LabelFor(languageCombo, "Language"),
                    languageCombo,
                    AppDialog.LabelFor(enhancementCombo, "Enhancement"),
                    enhancementCombo,
                    enhancementHint
                }
            });

            // Only a new config gets its on/off state here; editing one never changes it (APM-6).
            dialog.PrimaryButtonClick += (_, args) => Save(args, enable: true);
            dialog.SecondaryButtonClick += (_, args) => Save(args, enable: false);

            void Save(ContentDialogButtonClickEventArgs args, bool enable)
            {
                var newName = nameBox.Text.Trim();
                if (string.IsNullOrEmpty(newName)) { args.Cancel = true; return; }

                var patterns = processBox.Text
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .ToArray();

                config.Name = newName;
                config.ProcessPatterns = patterns;

                // Model override — null when "use default" is checked
                string? selectedModel = null;
                if (!isUsingDefaultModel)
                {
                    if (cloudModelCombo.SelectedItem is ComboBoxItem cloudItem
                        && cloudItem.Tag is string cloudTag && !string.IsNullOrEmpty(cloudTag))
                        selectedModel = cloudTag;
                    else if (localModelCombo.SelectedItem is ComboBoxItem localItem
                        && localItem.Tag is string localTag && !string.IsNullOrEmpty(localTag))
                        selectedModel = localTag;
                }
                config.ModelOverride = selectedModel;

                // Language override
                config.LanguageOverride = languageCombo.SelectedItem is ComboBoxItem langItem
                    && langItem.Tag is string langTag && !string.IsNullOrEmpty(langTag)
                    ? langTag : null;

                // Enhancement override
                config.NoEnhancement = ReferenceEquals(enhancementCombo.SelectedItem, noEnhancementItem);
                config.LinkedEnhancementId = enhancementCombo.SelectedItem is ComboBoxItem enhItem
                    && enhItem.Tag is string enhTag && !string.IsNullOrEmpty(enhTag)
                    ? enhTag : null;

                // Clear legacy field
                config.PromptOverride = null;

                // A new config is persisted ONLY here, on a valid Save; an existing config is
                // updated in place.
                if (isNew)
                {
                    config.IsEnabled = enable;
                    _manager.AddConfig(config);
                }
                else
                    _manager.UpdateConfig(config);
                RefreshList();
            }

            await DialogLease.MainWindow.ShowAsync(dialog, "App mode editor");
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "ShowEditConfigDialog failed");
        }
    }

    /// <summary>APM-6: a button that lists the running apps below itself; picking one adds it to the process box.</summary>
    private StackPanel CreateAppPicker(TextBox processBox, TextBox nameBox)
    {
        var results = new StackPanel();
        var loading = false;
        var pickButton = AppTheme.CreateSecondaryButton("Pick a running app");
        pickButton.Click += async (_, _) =>
        {
            if (loading) return;
            var wasOpen = results.Children.Any(c => c is FlowPanel);
            results.Children.Clear();
            if (wasOpen) return;
            loading = true;
            try
            {
                ShowApps(await _manager.ListRunningAppsAsync());
            }
            catch (Exception ex)
            {
                // The type only: a message can name the app (SEC-3).
                Logger.Warning("App Mode: listing the running apps failed ({ExceptionType})", ex.GetType().Name);
                ShowApps(null);
            }
            finally
            {
                loading = false;
            }
        };
        pickButton.HorizontalAlignment = HorizontalAlignment.Left;
        return new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 12), Children = { pickButton, results } };

        void ShowApps(IReadOnlyList<RunningApp>? apps)
        {
            if (apps is not { Count: > 0 })
            {
                var note = AppDialog.Note(apps is null ? "Couldn't list the running apps." : "No running apps found.");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetLiveSetting(
                    note, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
                note.Loaded += (_, _) => AppDialog.AnnounceLiveRegion(note);
                results.Children.Add(note);
                return;
            }

            var choices = new FlowPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            foreach (var app in apps)
            {
                var process = RunningAppList.ShownProcessName(app.ProcessName);
                var label = app.DisplayName.Equals(process, StringComparison.OrdinalIgnoreCase)
                    ? app.DisplayName : $"{app.DisplayName} ({process})";
                choices.Children.Add(AppTheme.CreateSecondaryButton(label, (_, _) =>
                {
                    processBox.Text = RunningAppList.AddTo(processBox.Text, app.ProcessName);
                    if (string.IsNullOrWhiteSpace(nameBox.Text)) nameBox.Text = app.DisplayName;
                    processBox.Focus(FocusState.Programmatic);
                    processBox.SelectionStart = processBox.Text.Length;
                    results.Children.Clear();
                }));
            }
            // A keyboard or Narrator user goes on into the list; for a mouse user the button never has the focus.
            if (pickButton.FocusState != FocusState.Unfocused && choices.Children[0] is Button first)
                first.Loaded += (_, _) => first.Focus(FocusState.Keyboard);
            results.Children.Add(choices);
        }
    }

    // ────────────────────────────────────────────────────────────────
    // Template dialog
    // ────────────────────────────────────────────────────────────────

    private async void ShowTemplateDialog()
    {
        try
        {
            // UI-40: each template is a button (Tab, Enter, Narrator); the add runs after the dialog closed,
            // so a second ContentDialog is never opened while this one is still open.
            var choices = _manager.GetAvailableTemplates()
                .Select(t => new TemplateChoice<AppModeTemplate>(t.Icon, t.Name, t.Description, TemplateExtra(t), t))
                .ToList();
            var selected = await TemplatePickerDialog.PickAsync(this.XamlRoot, "All templates have already been added.",
                choices, "\uE7AC", "App mode templates");

            if (selected == null) return; // cancelled — nothing chosen

            // Add the app mode AND ensure/link its default enhancement in one testable step
            // (orphan-safe: it preflights the app-mode add before persisting any enhancement).
            var coordinator = App.Services.GetRequiredService<AppModeSetupCoordinator>();
            var result = coordinator.AddAppModeFromTemplate(selected);
            RefreshList();

            var notice = AppModeAddNotice.Message(result);
            if (notice != null)
            {
                await DialogLease.MainWindow.ShowAsync(AppDialog.Message("App mode added", notice, this.XamlRoot), "App mode added");
            }
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "ShowTemplateDialog failed");
        }
    }

    // A template's process names as pills, and the enhancement it links, under its description.
    private static StackPanel TemplateExtra(AppModeTemplate template)
    {
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(0, 4, 0, 0) };
        foreach (var pattern in template.ProcessPatterns)
        {
            pills.Children.Add(new Border
            {
                Background = AppTheme.Brush(AppTheme.ActivePillBg),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 2, 6, 2),
                Child = new TextBlock { Text = pattern, FontSize = 11, Foreground = AppTheme.Brush(AppTheme.AccentBlueText) },
            });
        }
        var extra = new StackPanel { Children = { pills } };
        if (!string.IsNullOrEmpty(template.DefaultEnhancementTitle))
        {
            var line = AppDialog.Note($"Enhancement: {template.DefaultEnhancementTitle}");
            line.Margin = new Thickness(0, 2, 0, 0);
            extra.Children.Add(line);
        }
        return extra;
    }

    // ────────────────────────────────────────────────────────────────
    // Helpers
    // ────────────────────────────────────────────────────────────────

    private static Border CreateProcessPill(string pattern)
    {
        return new Border
        {
            Background = AppTheme.Brush(AppTheme.ActivePillBg),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            Child = new TextBlock
            {
                Text = pattern,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.AccentBlueText),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            }
        };
    }

    private static Border CreateWarningPill(string text)
    {
        return new Border
        {
            Background = AppTheme.Brush(
                ColorHelper.FromArgb(40, AppTheme.AccentAmber.R, AppTheme.AccentAmber.G, AppTheme.AccentAmber.B)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 4, 10, 4),
            Child = new TextBlock
            {
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            }
        };
    }

    /// <summary>IMG-43: a rule on a hidden image enhancement acts as "Use default", so its name says why.</summary>
    private string TitleOf(CustomPrompt prompt) =>
        prompt.IsImageGeneration && !_enhancement.ImageGenerationOn ? $"{prompt.Title} (image generation is off)" : prompt.Title;

    private static TextBlock CreateOverrideText(string text, Windows.UI.Color? color = null) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = AppTheme.Brush(color ?? AppTheme.SubtleText),
        TextWrapping = TextWrapping.Wrap
    };

}

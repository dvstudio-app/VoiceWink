using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Services.AIEnhancement;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;
using VoiceWink.ViewModels;

namespace VoiceWink.Views.Dialogs;

/// <summary>UI-50: the form behind a new image, an image redo, "Run AI again" and a card's Try.</summary>
internal sealed class EnhancementOptionsDialog(
    AIEnhancementService enhancement, ApiKeyManager apiKeys, SettingsService settings, TranscriptionHistoryService history)
{
    /// <summary>
    /// Build and show the shared enhancement-options dialog: an editable input-text box
    /// (pre-filled from <paramref name="capturedContext"/>.RawText), a provider dropdown, a
    /// model dropdown (async-loaded + filtered), and — when <paramref name="isImageGeneration"/>
    /// is true — aspect / size / quality dropdowns gated to the resolved provider+model.
    /// Used by BOTH the redo/regenerate flow and the initial image-generation options picker.
    /// Returns the user's selections, or null if the user cancelled (or no provider is available).
    /// Assumes the main window is already restored/foregrounded by the caller.
    /// </summary>
    /// <param name="ct">Optional external dismissal token (F20): the voice-flow AskImageSize
    /// entry passes the PIPELINE token so a Stop tap during "Waiting for image options..."
    /// hides the open dialog (ShowAsync then returns None → callers cancel). The redo /
    /// text-first entries keep the default token — their dialogs have no pipeline to stop.</param>
    /// <param name="trial">ENH-51: set by a card's Try, which runs inside the form; the form then always returns null.</param>
    public async Task<Models.EnhancementDialogSelection?> ShowAsync(
        XamlRoot xamlRoot,
        bool isImageGeneration,
        Models.RedoContext capturedContext,
        string title,
        string primaryButtonText,
        CancellationToken ct = default,
        Views.Dialogs.EnhancementTry? trial = null)
    {
        // Provider dropdown
        var providerCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        // Pre-select: previously-used provider if available, else current selection
        var defaultProvider = capturedContext.PreviousProvider
            ?? (isImageGeneration ? enhancement.SelectedImageProvider : enhancement.SelectedProvider);

        // Populate providers: image-capable only for image generation, all for text. The default is
        // always listed (LAI-4): were it missing, index 0 - a cloud provider - would be pre-selected.
        var providers = EnhancementViewModel.ProvidersIncluding(defaultProvider)
            .Where(p => !isImageGeneration || enhancement.IsImageCapableProvider(p))
            .ToList();
        if (providers.Count == 0)
        {
            Log.Warning("No providers available for enhancement dialog (isImage={IsImage})", isImageGeneration);
            return null;
        }
        // Grouped with headings (ProviderListLayout); every read parses the label back via
        // AIProviderDisplay.TryParse. Selected by LABEL - the headings shift every index.
        AppTheme.AddProviderItems(providerCombo, providers);
        providerCombo.SelectedItem = AIProviderDisplay.Label(providers.Contains(defaultProvider)
            ? defaultProvider
            : ProviderListLayout.Ordered(providers).First());

        // Model dropdown
        var modelCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = "Loading models..."
        };
        // Its rows change after a fetch; never under an open or closing drop-down.
        var modelGate = ComboDropDownGate.For(modelCombo);

        // Helper: refresh model list for selected provider.
        // Generation counter prevents stale results when user switches providers rapidly.
        int refreshGen = 0;
        ContentDialog? dialogRef = null; // set after dialog creation for button state management
        // Lifecycle fence (PR C): a model fetch can complete AFTER the dialog closes
        // (cancel / Stop-token Hide mid-fetch). Set in dialog.Closed; the post-await
        // populate bails on it so nothing touches the combo of a dismissed dialog.
        var dialogClosed = false;
        // Confirm is enabled iff models loaded AND a model is selected/typed AND the input
        // text is non-empty (IMG-1: the text-first entry starts with an empty prompt —
        // Generate must stay disabled until the user types; UX-1: no model may be silently
        // committed when the pre-select found no known-good candidate). RefreshModelsAsync
        // owns modelsAvailable; the composed rule lives in updateConfirmEnabled, assigned
        // after inputBox/dialog exist (same deferred-wiring pattern as dialogRef).
        var modelsAvailable = false;
        Action? updateConfirmEnabled = null;
        // IMG-5: same late-binding shape as updateConfirmEnabled — the model fetch runs before the
        // option controls exist, so it cannot call RefreshImageOptionGating directly (the compiler
        // enforces this). Assigned once those controls are built.
        Action? regateImageOptions = null;
        // IMG-6: the reference advisory lives inside the isImageGeneration block (it needs the
        // strip's controls), but the thing that changes it — a provider/model switch — is handled
        // by RefreshImageOptionGating at method scope. Same late-binding shape, opposite direction.
        Action? refreshReferenceAdvisory = null;
        // IMG-6 (owner UAT 2026-08-02): the advisory is PINNED OUTSIDE the dialog's ScrollViewer,
        // so this handle has to reach the dialog construction below. A ContentDialog cannot exceed
        // its host window (it renders inside that XamlRoot), and the max-height override already
        // claims all of it bar 48px — so on a short window this form scrolls no matter what, and an
        // advisory inside the scroller scrolls out of sight. Pinning it costs one Grid row and works
        // at every window size, including when the content fits but the user has scrolled up.
        TextBlock? referenceAdvisory = null;
        // UX-1 persist-on-confirm intent tracking: userAdjustedModel is true only when the
        // USER changed the model since the last refresh settled — programmatic mutations run
        // under suppressModelTracking, the flag resets on every refresh (intent is scoped to
        // the current provider view: adjust-on-A then switch-to-B never persists B's
        // pre-fill), and the combo is disabled while a fetch is unsettled so a mid-fetch
        // edit can't be overwritten by the arriving pre-fill yet still count as intent.
        var suppressModelTracking = false;
        var userAdjustedModel = false;
        async Task RefreshModelsAsync()
        {
            var gen = ++refreshGen;
            userAdjustedModel = false;
            modelCombo.IsEnabled = false;

            // Never new rows under an open or closing drop-down (ComboDropDownGate): a change that
            // arrives then is replayed after the close, unless a newer refresh owns the box by then.
            void ClearModelRows()
            {
                if (modelGate.TryDefer(() => { if (gen == refreshGen && !dialogClosed) ClearModelRows(); })) return;
                suppressModelTracking = true;
                try
                {
                    // Single ItemsSource swap, never Items.Clear()+Add loop: churning a
                    // live combo's item collection corrupts native combo/popup
                    // state (the PR #163 0x80070490 class). ItemsSource=null empties it in
                    // one step.
                    modelCombo.ItemsSource = null;
                }
                finally { suppressModelTracking = false; }
            }

            var providerName = providerCombo.SelectedItem as string ?? "";
            if (!AIProviderDisplay.TryParse(providerName, out var selProvider))
            {
                ClearModelRows();
                modelCombo.PlaceholderText = "Invalid provider";
                modelCombo.IsEnabled = true;
                modelsAvailable = false;
                updateConfirmEnabled?.Invoke();
                return;
            }

            // Emptied, so the PRIOR provider's model cannot survive a provider switch
            // (cross-provider model ids 404 — the same bug class PromptModelOverridePolicy
            // fixed in the Configure dialog) nor satisfy the confirm gate while the new
            // provider's list is still loading.
            ClearModelRows();
            modelCombo.PlaceholderText = "Loading models...";
            // Disable confirm while a provider's models load so the user can't commit a stale
            // selection mid-switch; re-enabled below once the new model list arrives.
            modelsAvailable = false;
            updateConfirmEnabled?.Invoke();

            var query = isImageGeneration
                ? global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Image
                : global::VoiceWink.Services.AIEnhancement.Providers.ModelCatalogQuery.Text;

            // ONE settled-path body for both the cache-hit and fetched branches, so the two
            // cannot drift (IMG-10b). Everything here is the pre-existing settled path verbatim:
            // single ItemsSource swap, UX-1 pre-select, confirm gate, IMG-5 re-gate.
            void BindModels(IReadOnlyList<string> filtered)
            {
                if (modelGate.TryDefer(() => { if (gen == refreshGen && !dialogClosed) BindModels(filtered); })) return;
                suppressModelTracking = true;
                try
                {
                    // Single ItemsSource swap (see the clear branches) — one container
                    // rebuild, not N incremental Adds into the live editable combo.
                    // built-in models show by name; the confirm maps the pick back to its id.
                    modelCombo.ItemsSource = EngineModelLabel.Labels(selProvider, filtered);

                    // Pre-select (UX-1): redo-chain recency, then the per-provider persisted
                    // memory, then the image default (text has none) — for ANY selected provider, not just
                    // the one the dialog opened with (the old defaultProvider gate left
                    // live-switched providers on the meaningless alphabetical list[0]).
                    // Per-provider, never the global selection (F17). No candidate offered =
                    // no selection: the confirm gate keeps Generate disabled until a pick.
                    var next = ProviderModelMemoryPolicy.NextDialogModel(
                        selProvider,
                        capturedContext.PreviousProvider,
                        capturedContext.PreviousModel,
                        enhancement.PersistedModelFor(selProvider, isImageGeneration),
                        isImageGeneration ? ImageOptions.DefaultModelFor(selProvider) : null,
                        filtered);
                    if (next != null)
                        modelCombo.SelectedItem = EngineModelLabel.Label(selProvider, next);
                }
                finally { suppressModelTracking = false; }

                modelCombo.PlaceholderText = filtered.Count > 0 ? "Select a model..."
                    : enhancement.IsBlockedByLocalOnly(selProvider) ? LocalOnlyMode.Reason
                    : enhancement.RequiresApiKey(selProvider) && !apiKeys
                        .HasApiKey(ApiKeySlots.For(selProvider, isImageGeneration)) ? AIEnhancementService.NoKeyMessage
                    : "No models available";
                modelCombo.IsEnabled = true;
                modelsAvailable = filtered.Count > 0;
                // AFTER items + pre-selection are final, so button state is computed from
                // the settled combo.
                updateConfirmEnabled?.Invoke();
                // IMG-5: the list fetch is what populates the capability cache, so re-gate against
                // it. The SelectionChanged handler only fires when the pre-selection actually
                // CHANGES the pick — on first run (empty cache, then a fetch that re-selects the
                // same model) the options would otherwise stay gated on the pre-fetch answer until
                // the user touched a combo. On the cache-hit branch this gates against the current
                // persisted snapshot — correct by construction: a hit proves a fetch succeeded
                // this session, and that fetch is what populated the snapshot.
                regateImageOptions?.Invoke();
            }

            try
            {
                // PRV-7: a cached list would offer models the switch refuses.
                if (enhancement.IsBlockedByLocalOnly(selProvider))
                {
                    BindModels([]);
                    return;
                }

                // IMG-10b stale-while-revalidate: a list this session already fetched for this
                // exact (provider, modality) binds INSTANTLY — no spinner, no disabled combo —
                // and the fetch still runs in the BACKGROUND so IMG-5 capability discovery stays
                // live and a model published between opens appears on the NEXT open. The
                // background completion deliberately touches nothing in this dialog: rebinding
                // the list or re-gating the option combos under a live popup is the
                // 0x800F1000/AUD-7 crash surface. Inside the SAME try as the miss path (both
                // reviewers, independently): a WinUI fault while binding the cached list must
                // reach the same visible failure state, not escape to the caller's logger with
                // the combo stranded on "Loading models...".
                var cached = enhancement.TryGetCachedModels(query, showAll: false, selProvider);
                if (cached != null)
                {
                    BindModels(cached);
                    _ = enhancement.RefreshModelListInBackgroundAsync(query, showAll: false, selProvider);
                    return;
                }

                // The service returns a DISPLAY-READY list: it picks the modality catalog, applies
                // provider curation where the provider publishes capability metadata, and runs the
                // shared preview/date policy. Re-filtering here by id pattern would undo curation —
                // for OpenRouter's image catalog it dropped 33 of 40.
                var filtered = await enhancement.FetchAvailableModelsAsync(
                    query, showAll: false, providerOverride: selProvider);

                if (gen != refreshGen || dialogClosed) return; // stale refresh, or dialog dismissed mid-fetch

                BindModels(filtered);
            }
            catch (Exception ex)
            {
                if (gen != refreshGen || dialogClosed) return; // stale, or dialog dismissed mid-fetch (a delayed 401 lands here too)
                // LOG-1: exception-bearing ON PURPOSE — provider failures are handled
                // (and message-only-logged) inside TryFetchAvailableModelsAsync; what
                // reaches THIS catch is auth rethrow or post-fetch UI/collection
                // faults, which need their stacks (Codex LOG-1 review).
                Log.Warning(ex, "Failed to fetch models for provider {Provider}", providerName);
                modelCombo.PlaceholderText = "Failed to load models";
                modelCombo.IsEnabled = true;
                modelsAvailable = false;
                updateConfirmEnabled?.Invoke();
            }
        }

        // UX-1 intent + confirm-gate wiring. SelectionChanged marks user intent only outside
        // programmatic mutations; it ALWAYS recomputes the confirm gate so programmatic
        // selection updates button state too.
        modelCombo.SelectionChanged += (_, _) =>
        {
            if (!suppressModelTracking)
                userAdjustedModel = true;
            updateConfirmEnabled?.Invoke();
        };

        // Wire provider change → refresh models
        providerCombo.SelectionChanged += async (_, _) =>
        {
            try { await RefreshModelsAsync(); }
            catch (Exception ex) { Log.Warning(ex, "Provider change model refresh failed"); }
        };

        // The initial model load happens AFTER dialog.ShowAsync() below — it's a network
        // fetch and must not gate the dialog's appearance.

        // Editable input text
        // AcceptsReturn BEFORE Text: a TextBox still single-line when Text is set keeps only the
        // first line, and the redo then ran on the first paragraph alone (2026-09-28).
        var inputBox = new TextBox
        {
            AcceptsReturn = true,
            Text = capturedContext.RawText,
            TextWrapping = TextWrapping.Wrap,
            MaxHeight = 120,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            FontSize = 13
        };
        var scrollViewer = new ScrollViewer
        {
            Content = inputBox,
            MaxHeight = 120,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = AppDialog.FieldGap
        };
        var inputLabel = AppDialog.LabelFor(inputBox, "Input text");

        // Image Aspect / Size / Quality dropdowns (image generation only).
        // Filtered + visibility-toggled based on the resolved provider+model.
        ComboBox? aspectCombo = null;
        ComboBox? sizeCombo = null;
        ComboBox? qualityCombo = null;
        ComboBox? versionsCombo = null;
        TextBlock? batchBudgetNote = null;
        // IMG-12: the quality row's REQUEST, tracked apart from the tag in the combo. The combo only
        // ever holds the value clamped to the CURRENT model, so using it as the memory made every
        // clamp permanent — see QualitySelectionTracker for the defects that produced.
        var qualityAsk = new QualitySelectionTracker(
            capturedContext.PreviousImageQuality ?? capturedContext.Prompt?.ImageQuality);
        // The thinking row's request, tracked the same way (the tracker is generic).
        ComboBox? thinkingCombo = null;
        var thinkingAsk = new QualitySelectionTracker(
            capturedContext.PreviousImageThinking ?? capturedContext.Prompt?.ImageThinking);
        // IMG-35: the format row's request, tracked the same way.
        ComboBox? formatCombo = null;
        var formatAsk = new QualitySelectionTracker(
            capturedContext.PreviousImageFormat ?? capturedContext.Prompt?.ImageFormat);
        if (isImageGeneration)
        {
            aspectCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            sizeCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            qualityCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            thinkingCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            var thinkingComboRef = thinkingCombo;
            thinkingCombo.SelectionChanged += (_, _) =>
            {
                if (thinkingAsk.IsPopulating) return;
                thinkingAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(thinkingComboRef));
            };
            formatCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Visibility = Visibility.Collapsed };
            var formatComboRef = formatCombo;
            formatCombo.SelectionChanged += (_, _) =>
            {
                if (formatAsk.IsPopulating) return;
                formatAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(formatComboRef));
            };
            versionsCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            // UI-20: a plain list like the three indicator rows (which get it inside
            // PopulateIndicatorCombo) — Versions is filled with Items.Add and never goes through it.
            AppTheme.UsePlainListPanel(versionsCombo);

            // The ONLY signal that sees an intermediate pick. An end-state comparison cannot: choose
            // Standard, change your mind back to the displayed Enhanced, and the combo ends where it
            // started while the ask genuinely changed (Codex diff r2). Guarded by the tracker's
            // populate scope, because our own populate raises this same event.
            qualityCombo.SelectionChanged += (_, _) =>
            {
                if (qualityAsk.IsPopulating) return;
                qualityAsk.NoteUserPick(AppTheme.SelectedIndicatorTag(qualityCombo));
            };

            // UI-19: every option row re-asserts its closed box after each dropdown close, and
            // logs what the box held before it did — the guard's doc comment has the defect.
            // UI-21 removed the repeated ItemsSource swaps these rows used to take; the guard
            // STAYS, because two of its cases never involved a swap at all — a pick of Auto
            // (owner's log, 2026-09-20: LogicallyBlank at index 0, cured by the container repair)
            // and the Versions row below, which no populate ever touches.
            ComboSelectionBoxGuard.Attach(aspectCombo, "aspect");
            ComboSelectionBoxGuard.Attach(sizeCombo, "size");
            ComboSelectionBoxGuard.Attach(qualityCombo, "quality", () => qualityAsk.BeginPopulate());
            ComboSelectionBoxGuard.Attach(thinkingCombo, "thinking", () => thinkingAsk.BeginPopulate());
            ComboSelectionBoxGuard.Attach(formatCombo, "format", () => formatAsk.BeginPopulate());
            ComboSelectionBoxGuard.Attach(versionsCombo, "versions");
        }

        // Dialog layout (UI-41): the standard form — grey label above each field, the group gap below
        // each field as its own margin, so a collapsed row takes no space.
        var panel = new StackPanel();
        panel.Children.Add(inputLabel);
        panel.Children.Add(scrollViewer);
        ComboBox? enhancementCombo = null;
        if (!isImageGeneration)
        {
            enhancementCombo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = AppDialog.FieldGap };
            var (rows, selectedRow) = EnhancementChoice.For(capturedContext.Prompt, enhancement.GetPrompts());
            foreach (var prompt in rows)
                enhancementCombo.Items.Add(new ComboBoxItem { Content = prompt.Title, Tag = prompt });
            enhancementCombo.SelectedIndex = selectedRow;
            panel.Children.Add(AppDialog.LabelFor(enhancementCombo, "Enhancement"));
            panel.Children.Add(enhancementCombo);
        }
        providerCombo.Margin = AppDialog.FieldGap;
        // On the text redo the model is the last field, with nothing below it.
        if (isImageGeneration || trial is not null) modelCombo.Margin = AppDialog.FieldGap;
        panel.Children.Add(AppDialog.LabelFor(providerCombo, "Provider"));
        panel.Children.Add(providerCombo);
        panel.Children.Add(AppDialog.LabelFor(modelCombo, isImageGeneration ? "Image model" : "Model"));
        panel.Children.Add(modelCombo);
        if (trial is not null) panel.Children.Add(trial.CreateResultArea());
        // Aspect / Size / Quality labels — kept as references so we can toggle visibility
        // dynamically when the user changes provider or model in the dropdowns above.
        TextBlock? aspectLabel = null;
        TextBlock? sizeLabel = null;
        TextBlock? qualityLabel = null;
        TextBlock? thinkingLabel = null;
        TextBlock? formatLabel = null;
        if (isImageGeneration && aspectCombo != null && sizeCombo != null && qualityCombo != null && thinkingCombo != null
            && formatCombo != null)
        {
            aspectCombo.Margin = AppDialog.FieldGap;
            sizeCombo.Margin = AppDialog.FieldGap;
            qualityCombo.Margin = AppDialog.FieldGap;
            thinkingCombo.Margin = AppDialog.FieldGap;
            aspectLabel = AppDialog.LabelFor(aspectCombo, "Aspect ratio");
            sizeLabel = AppDialog.LabelFor(sizeCombo, "Size");
            qualityLabel = AppDialog.LabelFor(qualityCombo, "Quality");
            panel.Children.Add(aspectLabel);
            panel.Children.Add(aspectCombo);
            panel.Children.Add(sizeLabel);
            panel.Children.Add(sizeCombo);
            panel.Children.Add(qualityLabel);
            panel.Children.Add(qualityCombo);
            // Hidden until the gating finds a model with documented thinking levels.
            thinkingLabel = AppDialog.LabelFor(thinkingCombo, "Thinking");
            thinkingLabel.Visibility = Visibility.Collapsed;
            panel.Children.Add(thinkingLabel);
            panel.Children.Add(thinkingCombo);
            formatCombo.Margin = AppDialog.FieldGap;
            formatLabel = AppDialog.LabelFor(formatCombo, "Format");
            formatLabel.Visibility = Visibility.Collapsed;
            panel.Children.Add(formatLabel);
            panel.Children.Add(formatCombo);
        }

        // IMG-3: Versions picker (image generation only) — a per-run spend decision,
        // default 1, seeded from the redo chain; NOT provider/model-gated (the batch
        // loop is app-side). With History off it locks at 1: a batch's only output
        // surface is History (N>1 never pastes), so there is nowhere to put versions.
        if (isImageGeneration && versionsCombo != null)
        {
            for (var v = 1; v <= ImageBatchPolicy.MaxVersions; v++)
                versionsCombo.Items.Add(new ComboBoxItem { Content = v.ToString(), Tag = v });
            var historyOnAtBuild = settings
                .GetBool(AppDefaults.IsHistoryEnabled, true);
            var seededCount = historyOnAtBuild
                ? ImageBatchPolicy.SeedCount(capturedContext.PreviousImageCount)
                : 1;
            versionsCombo.SelectedIndex = seededCount - 1;
            versionsCombo.IsEnabled = historyOnAtBuild;

            panel.Children.Add(AppDialog.LabelFor(versionsCombo, "Versions"));
            panel.Children.Add(versionsCombo);
            if (!historyOnAtBuild)
            {
                // The hint sits directly under the combo, then the group gap.
                versionsCombo.Margin = new Thickness(0, 0, 0, AppDialog.LabelGap);
                panel.Children.Add(AppDialog.Hint("For multiple versions, turn on History on the History page."));
            }
            else
            {
                versionsCombo.Margin = AppDialog.FieldGap;
            }

            // IMG-4: shown by the confirm gate when count × references exceed the batch
            // budget — the dialog stays open with the actionable, count-specific limit.
            batchBudgetNote = AppDialog.Hint("");
            batchBudgetNote.Visibility = Visibility.Collapsed;
            panel.Children.Add(batchBudgetNote);
        }

        // IMG-5/IMG-6: the provider+model this run will ACTUALLY use. Extracted so the option
        // gating (which dropdowns to show) and the reference limits (how many may be added, and
        // whether to advise) resolve the target ONCE, the same way. They previously could not
        // disagree because only one of them existed; now that both read it, a second copy of this
        // resolution is exactly how they would drift apart.
        (AIProvider Provider, string? Model) ResolveImageGatingTarget()
        {
            var providerName = (providerCombo.SelectedItem as string)
                ?? capturedContext.PreviousProvider?.ToString();
            var provider = (!string.IsNullOrEmpty(providerName)
                && AIProviderDisplay.TryParse(providerName, out var p))
                ? p
                : (capturedContext.PreviousProvider ?? AIProvider.OpenAI);
            // The previous code passed a null model for "(Default)", which ImageOptions resolves to
            // the provider's HARDCODED default — while the runtime resolves the provider's
            // PERSISTED model. On OpenRouter that let the dialog describe gpt-image-2 while the
            // generation ran krea.
            var model = ImageOptionGating.ResolveGatingModel(
                modelCombo.SelectedItem as string,
                capturedContext.PreviousModel,
                enhancement.ResolveEffectiveImageModel(capturedContext.Prompt, provider));
            return (provider, model);
        }

        ImageModelCapabilities? CurrentImageCapabilities()
        {
            var (provider, model) = ResolveImageGatingTarget();
            return enhancement.ImageCapabilitiesFor(provider, model);
        }

        // IMG-6: the add bound for the currently-selected model. Only OpenRouter publishes a
        // catalog, so without the second source "NO CAP" would hold for one provider out of three —
        // OpenAI-direct documents 16 for its edits route and was still pinned at 6 (Codex diff
        // review, blocking).
        int CurrentMaxReferences()
        {
            var (provider, model) = ResolveImageGatingTarget();
            return ReferenceImagePolicy.MaxReferenceCountFor(
                enhancement.ImageCapabilitiesFor(provider, model),
                ReferenceImagePolicy.PublishedMaxForDirectProvider(provider, model));
        }

        // ENH-6/6f: reference image strip (image generation only). The dialog owns a
        // LOCAL pending list — seeded from the captured context after per-item
        // re-validation (a stale armed reference drops with a note, never a dead
        // path) and returned as an immutable SNAPSHOT on confirm: the dialog is
        // authoritative for the run it confirms, and its working list must never
        // escape (Codex plan round 1). Validation here is UX-only;
        // AIEnhancementService re-validates (containment, type, size, count,
        // aggregate budget) at generation time regardless.
        var pendingReferences = new List<Models.ReferenceImageSelection>();
        if (isImageGeneration)
        {
            var referenceNote = new TextBlock
            {
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed
            };
            // IMG-6: a SEPARATE line from referenceNote, deliberately. referenceNote carries
            // transient EVENT text (a refused add, a dropped seed); this carries a STANDING
            // property of (attached count × selected model). One shared TextBlock would make each
            // wipe the other — switching model would erase "Image already added.", and a refused
            // click would erase the limit advice — so they are never both true at once, which is
            // wrong: they are independent facts.
            var advisoryBlock = new TextBlock
            {
                Foreground = AppTheme.Brush(AppTheme.WarningText),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed,
                // It sits in the dialog's pinned row, outside the scroller's padded wrapper, so it
                // carries its own spacing — SYMMETRIC so the text is optically centred in the band
                // between the scrolled content and the button row (owner UAT 2026-08-02: it read as
                // top-aligned with a gap beneath). VerticalAlignment.Center makes that hold if the
                // row is ever given more height than the text needs.
                Margin = new Thickness(0, 12, 0, 12),
                VerticalAlignment = VerticalAlignment.Center
            };
            referenceAdvisory = advisoryBlock;
            // The ENH-6b in-dialog retention notice was REMOVED at the owner's request
            // (ENH-6f UAT, 2026-07-15) — retention is disclosed in the privacy policy
            // (shipped in privacy-v5 §3; legal addenda A4), the README data table, and
            // the GDPR export README instead of dialog chrome.
            var useLastButton = new Button
            {
                Content = "Use last image",
                MinHeight = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            var browseButton = new Button
            {
                Content = "Browse",
                MinHeight = 32,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            // The thumbnail STRIP: one 64×64 slot per selected reference (each with a
            // corner remove button), wrapping via FlowPanel when they exceed the
            // dialog width; ONE empty placeholder slot while the list is empty so the
            // row never collapses to zero height. Add buttons live on their own row
            // below (equal star columns at MinHeight 32 — the WinUI ComboBox default,
            // so they line up with the dropdowns above; owner request 2026-07-11).
            var referenceStrip = new Controls.FlowPanel { HorizontalSpacing = 8, VerticalSpacing = 8 };
            var referenceButtonsRow = new Grid { ColumnSpacing = 8 };
            referenceButtonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            referenceButtonsRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(useLastButton, 0);
            Grid.SetColumn(browseButton, 1);
            referenceButtonsRow.Children.Add(useLastButton);
            referenceButtonsRow.Children.Add(browseButton);

            // NOTE-only updates never touch the strip (Codex diff review r1: a refused
            // duplicate/over-cap click must not clear + re-decode every thumbnail —
            // repeated refusals would otherwise ACCUMULATE blocking cloud/network
            // opens; the single-reference dialog had the same-selection guard for
            // exactly this). Strip rebuilds happen ONLY on an actual add/remove/seed.
            void ShowReferenceNote(string? note)
            {
                referenceNote.Text = note ?? "";
                referenceNote.Visibility = string.IsNullOrEmpty(note) ? Visibility.Collapsed : Visibility.Visible;
            }

            // IMG-6: ADVISORY ONLY — this never gates, drops, or reorders a reference. It states
            // what the selected model publishes and leaves the choice with the user (the AUD-4
            // Bluetooth-microphone posture). Two independent inputs move it, so it is re-evaluated
            // from BOTH: the attached count (every strip render) and the model's published limit
            // (every provider/model change, via refreshReferenceAdvisory).
            void RefreshReferenceAdvisory()
            {
                var overage = ReferenceImagePolicy.DescribeReferenceOverage(
                    pendingReferences.Count, CurrentImageCapabilities());
                var large = ReferenceImagePolicy.DescribeLargeReferences(
                    pendingReferences.Select(r => ReferenceFileLength(r.Path)));
                var advice = overage == null ? large : large == null ? overage : overage + " " + large;
                advisoryBlock.Text = advice ?? "";
                advisoryBlock.Visibility = string.IsNullOrEmpty(advice)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
            refreshReferenceAdvisory = RefreshReferenceAdvisory;

            // Retires superseded thumbnail work: a decode only publishes into the
            // CURRENT render's controls (stale generations return without touching
            // the tree; their slots are orphaned anyway).
            var stripRenderGeneration = 0;

            // Rebuild the strip from the pending list — cheap at the 6-item cap; each
            // slot's thumbnail decodes async and paints ITS OWN Image control, fenced
            // by generation + dialogClosed (Codex final check r2 + diff review r1).
            void RenderReferenceStrip(string? note)
            {
                ShowReferenceNote(note);
                // Before the empty-list early return below: emptying the strip must CLEAR a
                // standing advisory, not leave the last one on screen.
                RefreshReferenceAdvisory();
                stripRenderGeneration++;
                referenceStrip.Children.Clear();
                if (pendingReferences.Count == 0)
                {
                    referenceStrip.Children.Add(new Border
                    {
                        Width = 64,
                        Height = 64,
                        CornerRadius = new CornerRadius(4),
                        Background = AppTheme.Brush(AppTheme.RowBg)
                    });
                    return;
                }
                foreach (var selection in pendingReferences)
                    referenceStrip.Children.Add(BuildReferenceSlot(selection));
            }

            FrameworkElement BuildReferenceSlot(Models.ReferenceImageSelection selection)
            {
                var thumb = new Image
                {
                    Width = 64,
                    Height = 64,
                    Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill
                };
                var slot = new Grid { Width = 64, Height = 64 };
                slot.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = AppTheme.Brush(AppTheme.RowBg),
                    Child = thumb
                });
                var removeButton = new Button
                {
                    Content = "", // Segoe Fluent Cancel glyph
                    FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons"),
                    FontSize = 10,
                    Width = 20,
                    Height = 20,
                    Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(0, 4, 0, 4),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top
                };
                ToolTipService.SetToolTip(removeButton, "Remove");
                removeButton.Click += (_, _) =>
                {
                    pendingReferences.Remove(selection);
                    RenderReferenceStrip(null);
                };
                slot.Children.Add(removeButton);
                // No filename display (owner request) — it rides the slot tooltip.
                ToolTipService.SetToolTip(slot, global::System.IO.Path.GetFileName(selection.Path));
                _ = LoadThumbnailIntoSlotAsync(selection, thumb, stripRenderGeneration);
                return slot;
            }

            // Thumbnail decode via BitmapDecoder → BGRA8 + sRGB color management +
            // EXIF orientation → SoftwareBitmapSource. A plain BitmapImage renders
            // CMYK/color-managed JPEGs as a solid BLACK box (live incident 2026-07-11:
            // a browse-picked 1.7 MB jpeg uploaded and generated fine but showed
            // black) and ignores EXIF rotation; the decoder path normalizes anything
            // WIC can decode. Fail-soft: empty slot + tooltip — the generation-time
            // validation is the gate, and the provider decodes the bytes server-side.
            async Task LoadThumbnailIntoSlotAsync(Models.ReferenceImageSelection selection, Image thumb, int generation)
            {
                var source = await TryDecodeThumbnailAsync(selection.Path);
                // Retirement fences (Codex final check r2 + diff review r1): a decode
                // must not publish into a dismissed dialog's tree, and a decode whose
                // render was superseded by a newer rebuild returns without touching
                // anything (its slot is orphaned; publishing would be dead work).
                if (dialogClosed || generation != stripRenderGeneration) return;
                thumb.Source = source;
            }

            static async Task<Microsoft.UI.Xaml.Media.ImageSource?> TryDecodeThumbnailAsync(string path)
            {
                try
                {
                    // The open is the blocking step for cloud-placeholder/network-backed
                    // files — off the UI thread (ENH-6f: up to six slots decode after
                    // seeding, so a per-open stall would multiply; Codex final check).
                    using var stream = await Task.Run(() => global::System.IO.File.OpenRead(path));
                    var decoder = await Windows.Graphics.Imaging.BitmapDecoder.CreateAsync(
                        stream.AsRandomAccessStream());

                    var transform = new Windows.Graphics.Imaging.BitmapTransform
                    {
                        InterpolationMode = Windows.Graphics.Imaging.BitmapInterpolationMode.Fant
                    };
                    // Decode at thumbnail size (64 DIP slot → 128 px covers 200% scale).
                    var longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
                    if (longest > 128)
                    {
                        var scale = 128.0 / longest;
                        transform.ScaledWidth = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
                        transform.ScaledHeight = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
                    }

                    var bitmap = await decoder.GetSoftwareBitmapAsync(
                        Windows.Graphics.Imaging.BitmapPixelFormat.Bgra8,
                        Windows.Graphics.Imaging.BitmapAlphaMode.Premultiplied,
                        transform,
                        Windows.Graphics.Imaging.ExifOrientationMode.RespectExifOrientation,
                        Windows.Graphics.Imaging.ColorManagementMode.ColorManageToSRgb);

                    var source = new Microsoft.UI.Xaml.Media.Imaging.SoftwareBitmapSource();
                    await source.SetBitmapAsync(bitmap);
                    return source;
                }
                catch (Exception ex)
                {
                    // Information, not Debug — the file sink is Information+ and the
                    // 2026-07-11 black-thumbnail report was undiagnosable from the log.
                    // PATH-FREE by the ENH-6 rule: the exception object would carry the
                    // user-picked file path (FileStream embeds it in Message) into the
                    // Sentry breadcrumb trail; type + HResult diagnose codec/IO failures
                    // without it (Codex polish review 2026-07-11).
                    Log.Information("Reference thumbnail decode failed: {ErrorType} (HResult=0x{HResult:X8})",
                        ex.GetType().Name, ex.HResult);
                    return null;
                }
            }

            // UX pre-check shared by Browse / Use-last / context seeding: type +
            // existence + non-empty (no per-file size cap since IMG-40), so a doomed selection is refused HERE with a note
            // instead of failing the eventual generation. Outs the file length for the
            // ENH-6f aggregate-budget check (0 on failure).
            static bool TryDescribeUsable(string path, out string? problem, out long length)
            {
                problem = null;
                length = 0;
                if (ReferenceImagePolicy.MimeFromExtension(path) == null)
                {
                    problem = ReferenceImagePolicy.UnsupportedReferenceTypeMessage + ".";
                    return false;
                }
                try
                {
                    var info = new global::System.IO.FileInfo(path);
                    if (!info.Exists) { problem = "File not found."; return false; }
                    if (info.Length == 0) { problem = "File is empty."; return false; }
                    length = info.Length;
                }
                catch (Exception)
                {
                    problem = "File could not be read.";
                    return false;
                }
                return true;
            }

            // The ONE add gate (ENH-6f) shared by Browse / Use-last: count cap →
            // duplicate (canonical, case-insensitive) → per-file usability → aggregate
            // byte budget (best-effort UX sums; the generation-time gate is
            // authoritative). Returns false with the refusal note in
            // <paramref name="problem"/>; the caller renders once per interaction.
            // isSeed distinguishes RESTORING references the run already had from ADDING a new one
            // (Codex diff review r2, blocking). They are different questions and sharing one bound
            // silently destroyed data: 16 references attached under gpt-image, model switched to a
            // low-limit one, generation refused by the provider — failure sanitation correctly
            // retains all 16, then reopening seeded only the first 6 and told the user the other 10
            // were "no longer available". They were fine. A seed is bounded only by the read gate's
            // sanity ceiling; the per-model figure is guidance for what to ADD next, and the
            // advisory already says the selected model may not take them all.
            bool TryAddReference(string path, Models.ReferenceImageOrigin origin, out string? problem,
                bool isSeed = false)
            {
                problem = ReferenceImagePolicy.RefuseReference(
                    path, pendingReferences.Select(r => r.Path).ToList(),
                    file => { _ = TryDescribeUsable(file, out var fileProblem, out var length); return (fileProblem, length); },
                    isSeed, CurrentMaxReferences());
                if (problem != null)
                    return false;
                pendingReferences.Add(new Models.ReferenceImageSelection(path, origin));
                return true;
            }

            useLastButton.Click += async (_, _) =>
            {
                try
                {
                    var lastPath = await history.TryGetLatestUsableImagePathAsync();
                    if (lastPath == null)
                    {
                        ShowReferenceNote("No previous generated image found.");
                        return;
                    }
                    // Belt-and-braces: the scan is already reference-usable-aware, but
                    // the file can change between the scan and this click. A refusal is
                    // note-only — the strip (and its decodes) rebuild only on a real add.
                    if (TryAddReference(lastPath, Models.ReferenceImageOrigin.AppImages, out var lastProblem))
                        RenderReferenceStrip(null);
                    else
                        ShowReferenceNote(lastProblem);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Use-last-image lookup failed");
                    ShowReferenceNote("Could not look up the last image.");
                }
            };

            browseButton.Click += async (_, _) =>
            {
                try
                {
                    var picker = new Windows.Storage.Pickers.FileOpenPicker
                    {
                        SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.PicturesLibrary
                    };
                    // Driven by the policy, never hand-listed here: the picker must offer exactly
                    // what the read gate accepts. Hand-listing drifted the moment AVIF was added —
                    // the gate took it and the picker kept showing four types.
                    //
                    // The set is capability-aware, so .avif appears only where this machine can
                    // decode it (the conversion to PNG needs the HEIF + AV1 extensions: present on
                    // most Win11 installs, a Store download on the Win10 19041 baseline).
                    foreach (var ext in ReferenceImagePolicy.SupportedReferenceExtensions)
                        picker.FileTypeFilter.Add(ext);
                    if (App.MainWindow == null) return;
                    WinRT.Interop.InitializeWithWindow.Initialize(
                        picker, WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow));

                    // ENH-6f: multi-pick — each file runs the same add gate; the FIRST
                    // refusal's note wins (later successes still add). The strip
                    // rebuilds only when something actually changed.
                    var files = await picker.PickMultipleFilesAsync();
                    if (files == null || files.Count == 0) return; // picker cancelled — keep the current strip
                    string? firstProblem = null;
                    var addedAny = false;
                    foreach (var file in files)
                    {
                        if (TryAddReference(file.Path, Models.ReferenceImageOrigin.UserPicked, out var problem))
                            addedAny = true;
                        else
                            firstProblem ??= problem;
                    }
                    if (addedAny)
                        RenderReferenceStrip(firstProblem);
                    else
                        ShowReferenceNote(firstProblem);
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Reference image browse failed");
                    ShowReferenceNote("Could not open the file picker.");
                }
            };

            referenceStrip.Margin = new Thickness(0, 0, 0, 8);
            // The form's last rows carry no bottom margin, so the pinned advisory keeps its 12/12 band.
            referenceNote.Margin = new Thickness(0, AppDialog.LabelGap, 0, 0);
            panel.Children.Add(AppDialog.Label("Reference images (optional)"));
            panel.Children.Add(referenceStrip);
            panel.Children.Add(referenceButtonsRow);
            panel.Children.Add(referenceNote);
            // referenceAdvisory is deliberately NOT added here — it is pinned outside the
            // scroller at the dialog's Content assignment (see its declaration).

            // Seed from the captured context, re-validated per origin PER ITEM: an
            // armed redo may carry references whose files were since deleted from
            // History — dead items drop with ONE aggregate note (the dialog-side
            // mirror of the per-item re-arm sanitation). FAIL-CLOSED origin switch
            // (ENH-6b): app-owned origins re-validate containment against THEIR root;
            // an unknown future origin seeds nothing.
            var seededAnyDropped = false;
            string? seededRefusal = null; // IMG-40: a file that exists but was refused names its reason, not "no longer available"
            if (capturedContext.References is { Count: > 0 } seededReferences)
            {
                foreach (var seeded in seededReferences)
                {
                    var originOk = seeded.Origin switch
                    {
                        Models.ReferenceImageOrigin.AppImages =>
                            ReferenceImagePolicy.IsUsableAppImagePath(seeded.Path, AppPaths.ImagesDir, out _),
                        Models.ReferenceImageOrigin.AppReferences =>
                            ReferenceImagePolicy.IsUsableAppImagePath(seeded.Path, AppPaths.ReferencesDir, out _),
                        Models.ReferenceImageOrigin.UserPicked =>
                            global::System.IO.File.Exists(seeded.Path),
                        _ => false
                    };
                    // isSeed: restoring what the run already had, so the per-model ADD bound must
                    // not apply — see TryAddReference. A seeded item drops only when it is genuinely
                    // unusable (missing file, failed containment), which is what the note claims.
                    if (!originOk)
                        seededAnyDropped = true;
                    else if (!TryAddReference(seeded.Path, seeded.Origin, out var seedProblem, isSeed: true))
                        seededRefusal ??= seedProblem;
                }
            }
            RenderReferenceStrip(seededRefusal != null
                ? $"Some previous reference images were not added. {seededRefusal}"
                : seededAnyDropped
                    ? "Some previous reference images are no longer available."
                    : null);
        }

        // UI-19: a re-gate that arrives while one of these rows has its dropdown OPEN is replayed
        // at that dropdown's close instead of swapping the rows under the popup — the cache-MISS
        // BindModels lands whenever the network answers, which on the first dialog of a session
        // can be mid-pick. See ComboDropDownGate.
        ComboDropDownGate.Watch(aspectCombo, sizeCombo, qualityCombo, thinkingCombo, formatCombo);

        // IMG-21: the last offer logged by this dialog, so a re-gate that changes nothing (three or
        // four run per open) adds no line.
        string? lastLoggedOffer = null;

        // Refresh aspect / size / quality dropdowns + visibility for the current selection.
        // Called on initial show and on every provider/model change so the user only sees
        // options the resolved model actually accepts.
        void RefreshImageOptionGating()
        {
            if (!isImageGeneration || aspectCombo == null || sizeCombo == null || qualityCombo == null
                || thinkingCombo == null || aspectLabel == null || sizeLabel == null || qualityLabel == null
                || thinkingLabel == null || formatCombo == null || formatLabel == null) return;
            // Fenced like every other post-await path in this builder: a Hide() with a dropdown
            // open raises its DropDownClosed, and the replay must not touch detached controls.
            if (ComboDropDownGate.TryDefer(() => { if (!dialogClosed) RefreshImageOptionGating(); },
                    aspectCombo, sizeCombo, qualityCombo, thinkingCombo, formatCombo)) return;

            // IMG-5: gate against the model the run will ACTUALLY use, and against what THAT model
            // publishes. The target resolution itself lives in ResolveImageGatingTarget so the
            // reference limits below gate against the same model these dropdowns describe.
            var (provider, model) = ResolveImageGatingTarget();
            var capabilities = enhancement.ImageCapabilitiesFor(provider, model);
            var gating = ImageOptionGating.Decide(provider, model, capabilities);
            var supportedTiers = gating.Tiers;

            // IMG-21: owner report, not reproduced — the Size row lacked 4K for a Tencent model
            // after Grok Imagine (which publishes no 4K) had been used. One line per change of
            // offer names the model the row was gated against and where its answer came from.
            var capabilitySource = ImageOptionGating.DescribeSource(capabilities);
            var tiersOffered = supportedTiers.Count == 0 ? "none" : string.Join(",", supportedTiers);
            var offer = $"{provider}|{model}|{capabilitySource}|{tiersOffered}";
            if (offer != lastLoggedOffer)
            {
                lastLoggedOffer = offer;
                Log.Information("Image options offered: provider={Provider}, model={Model}, capabilities={CapabilitySource:l}, tiers={Tiers:l}",
                    provider, model, capabilitySource, tiersOffered);
            }

            // Aspect row: hide AND skip repopulation when the model publishes none.
            // PopulateIndicatorCombo atomically replaces the rows, preserving a supported tag and
            // otherwise falling back to Auto — and a hidden row's tag is never among the new rows —
            // so populating a row we then hide would silently erase the user's saved aspect on the
            // next Save. Mirrors the tier path immediately below, which has always worked this way.
            var aspectVis = gating.ShowAspect ? Visibility.Visible : Visibility.Collapsed;
            aspectLabel.Visibility = aspectVis;
            aspectCombo.Visibility = aspectVis;
            // IMG-17 (closed by UI-19): carry the CURRENT selection, an explicit Auto included —
            // TryGetSelectedIndicatorTag tells "the user chose Auto" from "not populated yet",
            // which SelectedIndicatorTag cannot (both null); the rule itself is
            // IndicatorComboRows.TagToCarry. UI-19's deferred replay re-gates right after a pick,
            // so the old `?? previous ?? saved` chain would have re-seeded a just-cleared aspect
            // from the saved tag and confirmed it.
            if (gating.ShowAspect)
            {
                AppTheme.PopulateImageAspectComboWithIndicators(
                    aspectCombo,
                    IndicatorComboRows.TagToCarry(
                        AppTheme.TryGetSelectedIndicatorTag(aspectCombo, out var aspectTag),
                        aspectTag,
                        capturedContext.PreviousImageAspect ?? capturedContext.Prompt?.ImageAspect),
                    gating.Aspects);
            }

            var tierVis = supportedTiers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            sizeLabel.Visibility = tierVis;
            sizeCombo.Visibility = tierVis;
            if (supportedTiers.Count > 0)
            {
                AppTheme.PopulateImageSizeTierComboWithIndicators(
                    sizeCombo,
                    IndicatorComboRows.TagToCarry(
                        AppTheme.TryGetSelectedIndicatorTag(sizeCombo, out var sizeTag),
                        sizeTag,
                        capturedContext.PreviousImageSizeTier ?? capturedContext.Prompt?.ImageSizeTier),
                    supportedTiers);
            }

            // IMG-12: the quality row repopulates per model like the two rows above it. It used to
            // populate ONCE (`Items.Count == 0`), which was fine while the rows were the same three
            // for every model — but the offered tiers are now per-model, so a stale row set would
            // keep offering Maximum after a switch to a model that tops out at Enhanced. Same
            // hide-AND-skip rule as the aspect row: a hidden row is left untouched so Save cannot
            // erase a tag the user's model simply does not expose. The selection is CLAMPED rather
            // than dropped, so the dialog pre-selects exactly what NormalizeForModel would send.
            var qVis = gating.ShowQuality ? Visibility.Visible : Visibility.Collapsed;
            qualityLabel.Visibility = qVis;
            qualityCombo.Visibility = qVis;
            if (gating.ShowQuality)
            {
                // Display = the ask, clamped to THIS model. The ask itself is never overwritten here
                // — only the user's own SelectionChanged moves it — so returning to a capable model
                // restores the original tier instead of keeping the narrow model's ceiling.
                using (qualityAsk.BeginPopulate())
                {
                    AppTheme.PopulateImageQualityComboWithIndicators(
                        qualityCombo,
                        ImageOptions.ClampQuality(qualityAsk.Requested, gating.Qualities),
                        gating.Qualities);
                }
            }

            // Thinking (Gemini-direct only): the quality row's rules — hide AND skip repopulation
            // when the model has no documented levels; display = the ask clamped down.
            var tVis = gating.ShowThinking ? Visibility.Visible : Visibility.Collapsed;
            thinkingLabel.Visibility = tVis;
            thinkingCombo.Visibility = tVis;
            if (gating.ShowThinking)
            {
                using (thinkingAsk.BeginPopulate())
                {
                    AppTheme.PopulateImageThinkingComboWithIndicators(
                        thinkingCombo,
                        ImageOptions.ClampThinking(thinkingAsk.Requested, gating.ThinkingLevels),
                        gating.ThinkingLevels);
                }
            }

            // IMG-35 Format (Gemini-direct only): the same hide-AND-skip-repopulate rule.
            var fVis = gating.ShowFormat ? Visibility.Visible : Visibility.Collapsed;
            formatLabel.Visibility = fVis;
            formatCombo.Visibility = fVis;
            if (gating.ShowFormat)
            {
                using (formatAsk.BeginPopulate())
                {
                    AppTheme.PopulateImageFormatComboWithIndicators(
                        formatCombo,
                        ImageOptions.ClampFormat(formatAsk.Requested, gating.FormatTags),
                        gating.FormatTags);
                }
            }

            // IMG-6: the model just changed, so the reference limit may have too — an advisory
            // armed against the previous model would now be describing the wrong one. Null when
            // this dialog has no reference strip.
            refreshReferenceAdvisory?.Invoke();
        }
        RefreshImageOptionGating();
        // Late-bound now that the option controls exist — see the declaration.
        regateImageOptions = RefreshImageOptionGating;
        providerCombo.SelectionChanged += (_, _) => RefreshImageOptionGating();
        modelCombo.SelectionChanged += (_, _) => RefreshImageOptionGating();

        // UI-41: the standard form (width, scroller, blue main button). The scroller is height-flexible
        // because the form's height varies with the reference strip and the per-model rows. IMG-6
        // (owner UAT 2026-08-02): the reference advisory is pinned BELOW the scroller, visible at every
        // scroll position, because a short window makes this form scroll.
        var dialog = AppDialog.Form(title, primaryButtonText, xamlRoot);
        AppDialog.SetContent(dialog, panel, referenceAdvisory);
        // ContentDialog's template caps content at the ContentDialogMaxHeight resource
        // (756 epx default) — shorter than this form's natural height, so the reference
        // row's Browse button needed scrolling on a large monitor (owner, 2026-07-15).
        // Let the dialog use the window height minus breathing room; never SHRINK below
        // the default (small windows keep today's behavior — the scroller still guards).
        var rootHeight = xamlRoot.Size.Height;
        if (rootHeight > 0)
            dialog.Resources["ContentDialogMaxHeight"] = global::System.Math.Max(756.0, rootHeight - 48.0);
        dialogRef = dialog; // enable RefreshModelsAsync to manage button state
        dialog.Closed += (_, _) => dialogClosed = true; // lifecycle fence for in-flight fetches
        // UI-18: re-gate once the dialog is actually on screen. Every populate above runs while
        // this dialog is still detached from the visual tree, and an ItemsSource SWAP in that state
        // leaves the CLOSED combo blank — the row is selected and every reader returns it, only the
        // selection box renders nothing. WinUI rendering behaviour, owner-observed 2026-09-17;
        // nothing in this repo can see it from a test, which is how it shipped.
        //
        // What kept it hidden: the LAST populate usually lands post-show. On an IMG-10b cache MISS
        // the model fetch awaits the network, so BindModels' re-gate runs after the dialog is up.
        // On a cache HIT — every open after the first — that bind is synchronous and the last
        // populate is pre-show too. NOT a clean first-open/later-open split, though: a provider
        // with no key, and an offline throw, both return synchronously on the miss path as well.
        //
        // Opened fires before any user interaction, so every row re-derives the same tag from the
        // same expression it used pre-show, and the quality row reads the untouched ask. (A
        // re-gate AFTER a user pick used to be a different question — SelectedIndicatorTag
        // answers null for BOTH "Auto" and "nothing selected" — until UI-19 moved the aspect and
        // size rows to TryGetSelectedIndicatorTag, closing IMG-17.)
        //
        // UI-19 (2026-09-18): this pre-show account proved incomplete — the box went blank again
        // after a USER pick, on the Versions row that no populate ever swaps. The re-gate here
        // stays; ComboSelectionBoxGuard (attached above) is what covers the pick.
        //
        // UI-21 (2026-09-20): this re-gate stays UI-18's cure. PopulateIndicatorCombo no longer
        // SWAPS ItemsSource when the rows are unchanged — the repeated swaps are what left a stale
        // container rendering as selected beside the real selection on a redo — but it re-asserts
        // the selection instead, so the closed box is still re-derived against a live control.
        // The guard above could not substitute for this: it hooks DropDownClosed only.
        dialog.Opened += (_, _) => RefreshImageOptionGating();
        // Composed confirm rule: models loaded AND non-empty input text (IMG-1 — the
        // text-first entry starts empty; a redo's pre-filled text satisfies it as before).
        bool HasUsableModelSelection() =>
            !string.IsNullOrWhiteSpace(modelCombo.SelectedItem as string);
        updateConfirmEnabled = () =>
        {
            if (dialogRef != null)
                dialogRef.IsPrimaryButtonEnabled = modelsAvailable
                    && HasUsableModelSelection()
                    && !string.IsNullOrWhiteSpace(inputBox.Text);
        };
        inputBox.TextChanged += (_, _) => updateConfirmEnabled?.Invoke();
        // Show the dialog IMMEDIATELY; load models in the background. The initial fetch
        // is a network call — on a degraded connection it burns the 10 s ConnectTimeout
        // × 3 retries (~30-40 s), and awaiting it before ShowAsync kept the dialog
        // invisible that whole time after a History-retry click (2026-07-10 16:37).
        // RefreshModelsAsync + updateConfirmEnabled own button state from here.
        dialog.IsPrimaryButtonEnabled = false;
        var initialModelLoad = RefreshModelsAsync();
        // LOG-1: exception-bearing ON PURPOSE — RefreshModelsAsync handles provider
        // failures internally; a fault reaching this continuation is an unexpected
        // defect that needs its stack (Codex LOG-1 review).
        _ = initialModelLoad.ContinueWith(
            t => Log.Warning(t.Exception, "Initial model load for enhancement dialog failed"),
            TaskContinuationOptions.OnlyOnFaulted);

        // F20: dismiss the open dialog when the external token fires (Stop tap). Marshaled —
        // Cancel() may run off the UI thread; Hide() is thread-affine. Registration disposes
        // with method scope, i.e. after ShowAsync completes. Hide() on an already-closed
        // dialog throws harmlessly into the catch.
        using var ctReg = ct.CanBeCanceled
            ? ct.Register(() => dialog.DispatcherQueue.TryEnqueue(() => { try { dialog.Hide(); } catch { } }))
            : default;

        // IMG-4: batch reference-budget gate. N concurrent payload builds multiply the
        // transient allocation, so a batch's aggregate reference bytes must fit
        // MaxBatchTotalBytes(count, largest) = 150 MB / count, never below 50 MB or the largest reference. Enforced at CONFIRM — args.Cancel
        // keeps the dialog open with the actionable, count-specific limit shown, before
        // any spend — with the shared read's count-scoped budget as the backstop.
        // Unreadable sizes are skipped fail-soft (the backstop still enforces).
        if (isImageGeneration)
        {
            dialog.PrimaryButtonClick += (_, args) =>
            {
                if (batchBudgetNote != null)
                    batchBudgetNote.Visibility = Visibility.Collapsed;
                var count = ImageBatchPolicy.ClampCount(
                    (versionsCombo?.SelectedItem as ComboBoxItem)?.Tag as int? ?? 1);
                var refusal = ReferenceImagePolicy.RefuseBatch(
                    count, pendingReferences.Select(r => ReferenceFileLength(r.Path)));
                if (refusal == null)
                    return;
                args.Cancel = true;
                if (batchBudgetNote != null)
                {
                    batchBudgetNote.Text = refusal;
                    batchBudgetNote.Visibility = Visibility.Visible;
                }
            };
        }

        (AIProvider? Provider, string? Model) ChosenModel()
        {
            AIProvider? provider = AIProviderDisplay.TryParse(providerCombo.SelectedItem as string ?? "", out var sp) ? sp : null;
            var label = modelCombo.SelectedItem as string;
            return (provider, string.IsNullOrWhiteSpace(label) ? null : EngineModelLabel.Id(provider, label));
        }
        string EditedText() => inputBox.Text is { } boxText
            ? TextBoxLineEndings.ToLf(boxText).Trim()
            : capturedContext.RawText;
        Models.CustomPrompt? ChosenEnhancement() => (enhancementCombo?.SelectedItem as ComboBoxItem)?.Tag as Models.CustomPrompt;

        if (trial is not null)
        {
            dialog.CloseButtonText = AppDialog.CloseText;
            dialog.PrimaryButtonClick += async (_, args) =>
            {
                args.Cancel = true; // ENH-51: the form stays open and shows the result
                if (ChosenModel() is ({ } provider, { } model) && ChosenEnhancement() is { } chosen)
                    await trial.RunAndShowAsync(EditedText(), chosen, provider, model);
            };
        }

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary || trial is not null)
            return null; // user cancelled, or a try: nothing below may run (it stores the model)

        var (selectedProvider, selectedModel) = ChosenModel();
        if (selectedModel is null)
            return null; // no usable model (combo cleared / none loaded) — treat as cancel so
                         // callers never proceed with a provider/model mismatch

        // UX-1: remember the confirmed model per provider so the next dialog (and the AI
        // Enhancement page / main pipeline, which share this memory) restore it. Gated on
        // real user intent + an actual change vs the RAW persisted value, so an untouched
        // pre-fill never writes and never pins the implicit default.
        if (selectedProvider is { } chosenProvider
            && ProviderModelMemoryPolicy.ShouldPersistOnConfirm(
                userAdjustedModel, selectedModel,
                enhancement.PersistedModelFor(chosenProvider, isImageGeneration)))
        {
            enhancement.RememberModelFor(chosenProvider, selectedModel, isImageGeneration);
        }

        var editedText = EditedText();
        var selectedAspect = AppTheme.SelectedIndicatorTag(aspectCombo);
        var selectedSizeTier = AppTheme.SelectedIndicatorTag(sizeCombo);
        // IMG-12: the standing REQUEST, not the combo's tag — a hidden row still holds whatever an
        // earlier model's clamp left in it, and a visible one holds this model's ceiling. The wire
        // clamps per run and History records what actually rendered, so carrying the ask forward
        // costs nothing and stops one narrow model from rewriting the redo chain.
        var selectedQuality = qualityAsk.Requested;
        var selectedThinking = thinkingAsk.Requested; // the ask, for the same reason as quality
        var selectedFormat = formatAsk.Requested;
        // IMG-3: the Versions pick, clamped defensively (text dialogs have no combo → 1).
        var selectedCount = ImageBatchPolicy.ClampCount(
            (versionsCombo?.SelectedItem as ComboBoxItem)?.Tag as int? ?? 1);

        return new Models.EnhancementDialogSelection(
            editedText, selectedProvider, selectedModel,
            selectedAspect, selectedSizeTier, selectedQuality,
            // SNAPSHOT, never the working list — the carrier must be immutable
            // (ENH-6f, Codex plan round 1). Empty = no references.
            pendingReferences.Count == 0 ? null : pendingReferences.ToArray(),
            selectedCount,
            selectedThinking,
            selectedFormat,
            ChosenEnhancement());
    }

    private static long ReferenceFileLength(string path)
    {
        try { return new global::System.IO.FileInfo(path).Length; }
        catch { return 0; } // unreadable size: no warning — the read gate still judges the file
    }
}

using Serilog;

namespace VoiceWink.Services.TextProcessing;

/// <summary>
/// Runs the 4-stage transcription text processing pipeline:
/// <see cref="TranscriptionOutputFilter"/> → <see cref="FillerWordManager"/>
/// → <see cref="TranscriptionTextFormatter"/> → <see cref="WordReplacementService"/>.
///
/// Failure in any single stage is logged and swallowed so a broken rule
/// in formatter/word-replacement doesn't break the whole transcription.
/// The early stages (output filter, filler words) are trusted to not throw —
/// if they do, the exception propagates because their failure means corrupt
/// output is more damaging than a missed transcription.
/// </summary>
public sealed class TextPipelineRunner
{
    private static ILogger Logger => Log.ForContext<TextPipelineRunner>();

    private readonly TranscriptionOutputFilter _outputFilter;
    private readonly FillerWordManager _fillerWordManager;
    private readonly TranscriptionTextFormatter _textFormatter;
    private readonly WordReplacementService _wordReplacement;
    private readonly SnippetService? _snippets;

    public TextPipelineRunner(
        TranscriptionOutputFilter outputFilter,
        FillerWordManager fillerWordManager,
        TranscriptionTextFormatter textFormatter,
        WordReplacementService wordReplacement,
        SnippetService? snippets = null)
    {
        _outputFilter = outputFilter;
        _fillerWordManager = fillerWordManager;
        _textFormatter = textFormatter;
        _wordReplacement = wordReplacement;
        _snippets = snippets;
    }

    /// <summary>
    /// Run the full pipeline. Returns the processed text — which may be empty if the
    /// input was empty or the pipeline removed all content.
    /// </summary>
    /// <param name="rawText">The transcriber's output.</param>
    /// <param name="language">The recognition language the user ASKED for on this attempt — the
    /// REQUESTED one (<c>en</c>, <c>nl</c>, <c>auto</c>…), never the effective one the engine was
    /// handed: Parakeet auto-detects only, so its effective language is <c>auto</c> for every
    /// attempt, which would re-apply the English list to a German recording. Null when the
    /// caller has none. Only the filler stage reads it (<see cref="FillerWordManager.EffectiveWords"/>);
    /// null and <c>auto</c> both mean "unknown, apply".</param>
    /// <param name="changes">ENH-55: told the text after each stage, so it can name those that changed it.</param>
    public string Run(string rawText, string? language = null, Helpers.TextChanges? changes = null)
        => FormatAndReplace(MachineClean(rawText, language, changes), rawText, changes);

    /// <summary>DCT-14: <see cref="Run"/> for a dictation; when the whole dictation is a snippet's trigger phrase, the saved text instead.</summary>
    /// <param name="wholeDictation">False when part of the recording was lost, so what is left cannot be the trigger.</param>
    public (string Text, bool IsSnippet) RunDictation(
        string rawText, string? language = null, Helpers.TextChanges? changes = null, bool wholeDictation = true)
    {
        var snippets = wholeDictation ? _snippets?.Load() : null;
        if (snippets is not { Count: > 0 }) return (Run(rawText, language, changes), false);

        // Compared after each stage: noise tags must be gone first, and a filler word or a mishearing a rule corrects may still be in the way.
        var text = _outputFilter.Filter(rawText);
        changes?.Note(Helpers.TextChanges.Brackets, text);
        if (Saved() is { } afterTags) return (afterTags, true);
        text = _fillerWordManager.Filter(text, language);
        changes?.Note(Helpers.TextChanges.FillerWords, text);
        if (Saved() is { } afterFillers) return (afterFillers, true);
        text = FormatAndReplace(text, rawText, changes);
        return Saved() is { } afterRules ? (afterRules, true) : (text, false);

        string? Saved()
        {
            if (!snippets.TryGetValue(Helpers.SnippetMatch.Key(text), out var saved)) return null;
            changes?.Note(Helpers.TextChanges.Snippet, saved);
            return saved;
        }
    }

    private string FormatAndReplace(string text, string? rawText, Helpers.TextChanges? changes)
    {
        try
        {
            text = _textFormatter.Format(text);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Text formatting failed, continuing with unformatted text");
        }
        changes?.Note(Helpers.TextChanges.LineBreaks, text);

        // ── The machine/user boundary ───────────────────────────────────────────────────────
        // Everything above is MACHINE-owned: the transcriber's output, then three stages that
        // only ever remove or reshape. Everything below is USER-authored — WordReplacementService
        // applies replacements with no charset restriction. That distinction is what decides
        // whether punctuation-only text is an artifact or an intention, so the content check
        // belongs exactly here (Codex diff review r2).
        //
        // Checking only the RAW input was not enough, and this is the case that proved it: the
        // stages above can MANUFACTURE a contentless string from input that had words.
        // "[music]," loses its tag in TranscriptionOutputFilter and "um," loses its filler in
        // FillerWordManager — both leaving a bare comma from text the raw guard correctly passed.
        // That is the same paid-enhancement-then-commentary path the original incident took.
        //
        // Returning empty hands it to the caller's existing empty-transcript route (retain the
        // WAV, arm the amber Retry). Skipping the replacement stage costs nothing: there is no
        // word left for a replacement to match.
        if (Helpers.TranscriptContent.IsEmpty(text))
        {
            Logger.Warning("Pipeline stages left no content (raw was {Length} chars)", rawText?.Length ?? 0);
            return string.Empty;
        }

        try
        {
            text = _wordReplacement.ApplyReplacements(text);
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Word replacement failed, continuing with unmodified text");
        }
        changes?.Note(Helpers.TextChanges.Replacements, text);
        return text;
    }

    /// <summary>The removal-only stages (output filter, then filler words) without the formatter or the user's word replacements — what the trigger-image gate checks, so a leading "um" no longer hides the trigger while a replacement-made trigger still fails (IMG-29).</summary>
    public string MachineClean(string rawText, string? language = null, Helpers.TextChanges? changes = null)
    {
        var text = _outputFilter.Filter(rawText);
        changes?.Note(Helpers.TextChanges.Brackets, text);
        text = _fillerWordManager.Filter(text, language);
        changes?.Note(Helpers.TextChanges.FillerWords, text);
        return text;
    }

    /// <summary>The terms plus each term's <see cref="MachineClean"/> form, so a filler cut out of a hint ("C" from "C++") cannot leave a fragment that passes as a new word (IMG-29).</summary>
    public IReadOnlyList<string> WithMachineCleanedTerms(IReadOnlyList<string> terms, string? language = null)
    {
        var all = new List<string>(terms.Count * 2);
        all.AddRange(terms);
        foreach (var term in terms)
            all.Add(MachineClean(term, language));
        return all;
    }
}

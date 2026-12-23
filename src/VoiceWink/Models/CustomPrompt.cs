using System.Text.Json.Serialization;

namespace VoiceWink.Models;

/// <summary>
/// Custom AI enhancement prompt.
/// </summary>
public class CustomPrompt : IJsonOnDeserializing, IJsonOnDeserialized
{
    /// <summary>The icon a prompt gets when none is set.</summary>
    public const string DefaultIcon = "E945"; // FontIcon glyph

    public string Id { get; set; } = Guid.NewGuid().ToString();

    /// <summary>
    /// UPD-4 provenance: the immutable <see cref="TemplatePrompt.Key"/> this prompt was
    /// seeded from (null for user-created prompts). How <c>DefaultPromptsReseed</c> matches a
    /// persisted default across versions to update its content if unedited. The runtime <see cref="Id"/>
    /// stays a GUID — App-Mode <c>LinkedEnhancementId</c> references the Id, never the SeedKey —
    /// so a re-seed preserves the Id and links never dangle.
    /// </summary>
    public string? SeedKey { get; set; }

    /// <summary>The <see cref="SeedKey"/> of the built-in this personal copy was made from, so an update keeps an app mode linked to it (PRM-11).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CopiedFromSeedKey { get; set; }

    public string Title { get; set; } = string.Empty;
    public string PromptText { get; set; } = string.Empty;
    public string Icon { get; set; } = DefaultIcon;
    public string? Description { get; set; }
    public bool IsActive { get; set; }
    public bool IsPredefined { get; set; }

    private List<string>? _triggerWords;
    /// <summary>
    /// Trigger words that auto-activate this prompt when detected in transcribed text.
    /// Uses a backing field to handle null from JSON deserialization of legacy data.
    /// </summary>
    public List<string> TriggerWords
    {
        get => _triggerWords ??= new();
        set => _triggerWords = value ?? new();
    }

    /// <summary>
    /// Optional hotkey that activates this prompt for the next recording (e.g. "F2", "F5").
    /// Works like a trigger word but activated via keyboard instead of voice.
    /// </summary>
    public string? Hotkey { get; set; }

    /// <summary>
    /// When true, the transcription is sent to an image generation API instead of text enhancement.
    /// The generated image is copied to the clipboard (never pasted).
    /// </summary>
    public bool IsImageGeneration { get; set; }

    /// <summary>
    /// Optional provider override for this prompt. When set, this provider is used instead of
    /// the main provider selection. Stored as string for JSON compatibility; parsed to AIProvider at use-time.
    /// Null or empty means use the default provider.
    /// </summary>
    public string? ProviderOverride { get; set; }

    /// <summary>
    /// Optional model override for this prompt. When set, this model is used instead of
    /// the main text/image model selection. Null or empty means use the default.
    /// </summary>
    public string? ModelOverride { get; set; }

    /// <summary>
    /// ENH-8 (phase A, DEBUG-only): per-prompt reasoning-effort choice for TEXT
    /// enhancement — <c>"minimal"</c> / <c>"thorough"</c>, null = Default, which since ENH-23
    /// means the model's dictation-default row (or nothing, for a model without one).
    /// Parsed fail-soft by <see cref="VoiceWink.Helpers.ReasoningEffortPolicy.Parse"/>;
    /// honoured only in Debug builds — a Release build never reads it and sends the default
    /// row regardless (pinned by ReasoningReleaseGateTests).
    /// WhenWritingNull keeps untouched prompts' serialized form byte-identical. Known
    /// downgrade note (recorded): a PRE-feature build that re-saves prompts drops this
    /// unknown property — loss scope is this debug-only preference.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningOverride { get; set; }

    /// <summary>
    /// PRM-5: per-prompt SPEECH-RECOGNITION language (ISO code, or <c>"auto"</c> to detect);
    /// null = inherit the App-Mode override if one applies, else the global Settings language.
    /// <para>Exists because the only reliable way to translate was to set the GLOBAL transcription
    /// language to the SOURCE language (UAT 14.7, 2026-07-25 — owner: "the language override was
    /// supposed to be on the AI enhancement… that was the whole point"). A "Translate to English"
    /// prompt can now carry its own source language.</para>
    /// <para>Applies ONLY when this prompt is the effective one BEFORE recognition runs — chosen by
    /// hotkey, by an App-Mode link, or globally active. A prompt selected by a SPOKEN TRIGGER WORD is
    /// matched in the transcript, i.e. after recognition, so it cannot retroactively change how the
    /// audio was recognised; the Configure dialog states this next to the control rather than hiding
    /// it (Codex plan review: the same prompt may be reachable by hotkey/App Mode too, where it
    /// DOES work).</para>
    /// WhenWritingNull keeps untouched prompts byte-identical on disk. Same recorded downgrade note
    /// as <see cref="ReasoningOverride"/>: a pre-feature build re-saving prompts drops the property.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? LanguageOverride { get; set; }

    /// <summary>
    /// Aspect ratio chosen by the user (e.g. "1:1", "16:9"). Null means "Auto" — let the model decide.
    /// Only used when IsImageGeneration is true. See <see cref="VoiceWink.Helpers.ImageOptions"/>.
    /// </summary>
    public string? ImageAspect { get; set; }

    /// <summary>
    /// Pixel-resolution tier chosen by the user ("1K", "2K", "4K"). Null means "Auto".
    /// On gpt-image-2 and the named gpt-image-2.5 and 2.6 models (<c>ImageOptions.HasFlexibleSize</c>)
    /// this combines with <see cref="ImageAspect"/> to synthesize the
    /// <c>size</c> API parameter; on Gemini-native it maps to <c>imageConfig.imageSize</c>.
    /// Only used when IsImageGeneration is true.
    /// </summary>
    public string? ImageSizeTier { get; set; }

    /// <summary>
    /// When true, the user is prompted to pick image options (aspect, size, quality)
    /// before each generation. Only used when IsImageGeneration is true.
    /// </summary>
    public bool AskImageSize { get; set; }

    /// <summary>
    /// Image quality (detail / token-count) tier for image generation. Values: the tags in
    /// <c>ImageOptions.AllQualities</c> — "standard", "enhanced", "maximum" (= wire <c>high</c>, shown
    /// as "High"), and since IMG-14 "xhigh" and "max" (statically gpt-image-2.5/2.6-only, clamped DOWN
    /// elsewhere; an OpenRouter capability snapshot may explicitly offer them on another model).
    /// Null = auto. Only meaningful for OpenAI gpt-image — Gemini has no separate detail knob
    /// (its imageSize covers that role).
    /// </summary>
    public string? ImageQuality { get; set; }

    /// <summary>
    /// Thinking level for image generation (owner decision 2026-10-11): the tags in
    /// <c>ImageOptions.AllThinkingLevels</c> — "minimal", "low", "medium", "high". Null = Auto (the field is
    /// omitted and the model's default applies). Gemini-direct only (<c>ImageOptions.SupportedThinkingFor</c>);
    /// clamped DOWN on a model that lacks the level, to Auto on one without thinking. Only used when
    /// IsImageGeneration is true. WhenWritingNull keeps untouched prompts byte-identical on disk;
    /// downgrade note: a pre-feature build that re-saves prompts drops this property (the
    /// <see cref="ReasoningOverride"/> precedent) — the History column keeps what each run used.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageThinking { get; set; }

    /// <summary>
    /// IMG-35 output format for image generation: the tags in <c>ImageOptions.AllFormats</c> — "png",
    /// "jpeg", "transparent". Null = Auto (the model's default). Gemini-direct only
    /// (<c>ImageOptions.SupportedFormatsFor</c>); stored like <see cref="ImageThinking"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ImageFormat { get; set; }

    public DateTime DateCreated { get; set; } = DateTime.UtcNow;

    /// <summary>ENH-40c/ENH-43: true when this prompt was read with no Id, or with an earlier prompt's Id, and was given a new one, which the reader saves.</summary>
    internal bool IdMinted { get; private set; }

    /// <summary>ENH-40c: clears the constructor's Id before the stored fields arrive, so an omitted Id reads like a null one.</summary>
    void IJsonOnDeserializing.OnDeserializing() => Id = string.Empty;

    /// <summary>ENH-40c: a stored missing, null or blank Id gets a new one, null text reads as empty and a null Icon as the default.</summary>
    void IJsonOnDeserialized.OnDeserialized()
    {
        if (string.IsNullOrWhiteSpace(Id))
            MintId();
        Title ??= string.Empty;
        PromptText ??= string.Empty;
        Icon ??= DefaultIcon;
    }

    private string MintId()
    {
        Id = Guid.NewGuid().ToString();
        IdMinted = true;
        return Id;
    }

    /// <summary>
    /// Creates a shallow copy with all properties duplicated.
    /// Use when you need a temporary override (e.g. image size picker)
    /// without mutating the cached original.
    /// </summary>
    public CustomPrompt Clone()
    {
        var copy = (CustomPrompt)MemberwiseClone();
        copy.TriggerWords = new List<string>(TriggerWords);
        return copy;
    }

    /// <summary>ENH-35: the one rule for "this stored text is a usable prompt list", shared by the service and the re-seed.</summary>
    /// <param name="json">The stored <c>customPrompts</c> text.</param>
    /// <param name="prompts">The list; null for a JSON <c>null</c>, which holds nothing to lose.</param>
    /// <param name="failure">The failure kind when false — an exception type name, never its message (it can quote the text).</param>
    public static bool TryReadList(string json, out List<CustomPrompt>? prompts, out string failure)
    {
        try
        {
            prompts = global::System.Text.Json.JsonSerializer.Deserialize<List<CustomPrompt>>(json);
        }
        catch (Exception ex)
        {
            prompts = null;
            failure = ex.GetType().Name;
            return false;
        }

        if (prompts != null && prompts.Exists(p => p is null))
        {
            prompts = null;
            failure = "null entry";
            return false;
        }

        if (prompts != null)
            StoredIdRepair.MintRepeatedIds(prompts, static p => p.Id, static p => p.MintId());

        failure = "";
        return true;
    }
}

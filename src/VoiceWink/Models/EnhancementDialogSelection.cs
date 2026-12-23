using VoiceWink.Services.AIEnhancement;

namespace VoiceWink.Models;

/// <summary>
/// The user's selections from the shared enhancement-options dialog
/// (<c>ShowEnhancementOptionsDialogAsync</c>) — returned by both the redo/regenerate flow
/// and the initial image-generation options picker. Aspect/SizeTier/Quality are null for
/// text enhancement (or when an image control is collapsed = "auto").
/// </summary>
public sealed record EnhancementDialogSelection(
    string EditedText,
    AIProvider? Provider,
    string? Model,
    string? Aspect,
    string? SizeTier,
    string? Quality,
    IReadOnlyList<ReferenceImageSelection>? References = null, // ENH-6/6f: the dialog's reference strip (null/empty = none; snapshot, never the dialog's working list)
    int Count = 1, // IMG-3: the Versions picker (image dialogs only; text dialogs pass 1) — per-run choice, clamped at dispatch
    string? Thinking = null, // image thinking level (Gemini-direct; null = Auto) — the ask, like Quality
    string? Format = null, // IMG-35: image output format (Gemini-direct; null = Auto) — the ask, like Quality
    CustomPrompt? Prompt = null); // the enhancement chosen for this run (text dialogs only; ENH-50)

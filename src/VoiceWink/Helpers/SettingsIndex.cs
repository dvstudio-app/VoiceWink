namespace VoiceWink.Helpers;

/// <summary>One setting and where it is.</summary>
/// <param name="Page">The page's navigation tag.</param>
/// <param name="Label">The control's title on its page, which is also its spoken name.</param>
/// <param name="Keywords">Other words people search for; the label and the page name count already.</param>
/// <param name="Folded">It sits in a part of its page that starts collapsed.</param>
/// <param name="ShownBy">The setting on the same page that decides whether this one is shown; the search leads there while it is not.</param>
internal sealed record SettingEntry(string Page, string Label, string Keywords = "", bool Folded = false, string ShownBy = "");

/// <summary>SET-6: every setting by name, for the links and the search that lead to one; <c>SettingsIndexTests</c> fails on a setting missing here.</summary>
internal static class SettingsIndex
{
    internal static readonly SettingEntry EnableHistory = new("history", "Enable History", "save transcriptions");
    internal static readonly SettingEntry EnableDictionary = new("dictionary", "Enable Dictionary", "words replacements vocabulary");
    internal static readonly SettingEntry LogPrompts = new("settings", "Log prompts and outputs", "diagnostics trace logging");
    internal static readonly SettingEntry ImageHotkey = new("settings", "Generate image hotkey", "keyboard shortcut key picture");
    internal static readonly SettingEntry KeepRecordings = new("settings", "Keep audio recordings", "diagnostics debug wav");

    internal static readonly IReadOnlyList<SettingEntry> All =
    [
        new("settings", "Theme", "dark light mode appearance color"),
        new("settings", "Launch at login", "startup autostart start with Windows"),
        new("settings", "Start minimized", "startup tray"),
        new("settings", "Minimize to tray", "window taskbar close", Folded: true),
        new("settings", "Recording hotkey", "keyboard shortcut key dictate"),
        new("settings", "Paste last hotkey", "keyboard shortcut key"),
        new("settings", "Redo last hotkey", "keyboard shortcut key retry again"),
        ImageHotkey,
        new("settings", "Switch language hotkey", "keyboard shortcut key transcription"),
        new("settings", "Microphone", "audio input device mic"),
        new("settings", "Instant recording", "microphone always on audio"),
        new("settings", "Sound feedback", "sounds beep audio"),
        new("settings", "Mute system audio", "music volume speakers calls"),
        new("settings", "Unmute delay after recording", "mute audio volume", Folded: true),
        new("settings", "Hide pill from screenshots", "recorder screen share capture privacy"),
        new("settings", "Text formatting", "paragraphs"),
        new("settings", "Spoken line breaks", "new line paragraph"),
        new("settings", "Trailing space", "paste", Folded: true),
        new("settings", "Remove filler words", "uh um"),
        new("settings", "Restore clipboard", "copy paste"),
        new("settings", "Clipboard restore delay", "copy paste", Folded: true),
        new("settings", "Send Enter after paste", "chat push-to-talk"),
        new("settings", "Auto-delete old transcriptions", "history cleanup retention privacy"),
        new("settings", "Retention period", "history cleanup auto-delete days"),
        new("settings", "Local only", "privacy offline cloud block"),
        LogPrompts,
        new("settings", "Log image generation prompts", "diagnostics trace logging"),
        KeepRecordings,
        new("settings", "Send crash reports", "diagnostics privacy Sentry"),
        new("models", "Transcription language", "speech my languages English Dutch"),
        new("models", "GPU acceleration", "graphics card speed"),
        new("models", "Send dictionary and trigger words, Deepgram", "vocabulary privacy"),
        new("models", "Send dictionary and trigger words, ElevenLabs", "vocabulary privacy"),
        new("models", "Send dictionary and trigger words, OpenAI", "vocabulary privacy"),
        new("enhancement", "Enable AI Enhancement", "rewrite clean up"),
        new("enhancement", "Image generation", "picture generate hotkey"),
        new("enhancement", "Think before replying", "thinking reasoning built-in", Folded: true),
        new("enhancement", "Text provider", "cloud local server Ollama LM Studio", Folded: true),
        new("enhancement", "Text model", "cloud local server", Folded: true, ShownBy: "Text provider"),
        new("enhancement", "Show all available models, text", "experimental", Folded: true, ShownBy: "Text provider"),
        new("enhancement", "Local server type", "Ollama LM Studio", Folded: true, ShownBy: "Text provider"),
        new("enhancement", "Local server address", "Ollama LM Studio URL", Folded: true, ShownBy: "Text provider"),
        new("enhancement", "Image provider", "picture cloud", Folded: true, ShownBy: "Image generation"),
        new("enhancement", "Image model", "picture cloud", Folded: true, ShownBy: "Image generation"),
        new("enhancement", "Show all available models, images", "experimental picture", Folded: true, ShownBy: "Image generation"),
        EnableDictionary,
        EnableHistory,
        new("transcribe", "Label speakers", "diarization who said"),
        new("transcribe", "Copy automatically", "clipboard"),
        new("updates", "Check for updates automatically", "version"),
        new("updates", "Install updates automatically", "version"),
        new("logviewer", "Auto-scroll", "newest"),
        new("logviewer", "Verbose debug logging", "diagnostics detail"),
    ];

    private static readonly char[] WordBreaks = [' ', '-', ',', '.', '/', '\t'];

    /// <summary>The settings that match: every typed word starts a word of the label, the page name or the keywords; the label itself comes first, then labels that start with the text, then other label matches.</summary>
    internal static IReadOnlyList<SettingEntry> Find(string query)
    {
        var typed = Words(query);
        if (typed.Length == 0) return [];
        return [.. All.Where(s => HasAll($"{s.Label} {PageName(s)} {s.Keywords}")).OrderBy(Rank)];

        int Rank(SettingEntry setting)
        {
            var (label, text) = (string.Join(' ', Words(setting.Label)), string.Join(' ', typed));
            return label.Equals(text, StringComparison.OrdinalIgnoreCase) ? 0
                : label.StartsWith(text, StringComparison.OrdinalIgnoreCase) ? 1
                : HasAll(setting.Label) ? 2 : 3;
        }

        bool HasAll(string text)
        {
            var words = Words(text);
            return typed.All(t => words.Any(w => w.StartsWith(t, StringComparison.OrdinalIgnoreCase)));
        }
    }

    /// <summary>The page's name in the sidebar.</summary>
    internal static string PageName(SettingEntry setting)
        => SidebarLayout.Main.Concat(SidebarLayout.More).First(e => e.Tag == setting.Page).Label;

    /// <summary>Whether a control's spoken name is this setting's; a slider adds its unit and a hotkey row its part after a comma.</summary>
    internal static bool Names(SettingEntry setting, string? spokenName)
        => spokenName == setting.Label
           || spokenName?.StartsWith(setting.Label + ",", StringComparison.Ordinal) == true;

    private static string[] Words(string text) => text.Split(WordBreaks, StringSplitOptions.RemoveEmptyEntries);
}

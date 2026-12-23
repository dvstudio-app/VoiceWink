using Microsoft.Win32;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Services.System;

namespace VoiceWink.Services.AppMode;

/// <summary>APM-5: Home's one-time offer to turn on the ready-made App Mode rules of the installed apps.</summary>
/// <param name="canRun">Whether the enhancement with this Id can run now, Local only included.</param>
/// <param name="isInstalled">Whether the app behind a process pattern is on this PC; <see cref="IsInstalled"/> outside tests.</param>
public sealed class AppRulesOffer(SettingsService settings, AppModeManager rules, Func<string, bool> canRun, Func<string, bool> isInstalled)
{
    private const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths\";

    internal const string ActionLabel = "Turn on for these apps";

    /// <summary>What a screen reader says for the link, which is reached without the line above it.</summary>
    internal const string ActionName = ActionLabel + " in App Mode";

    /// <summary>The rules to offer, or none: the offer was answered, AI is off, a rule is already on, or no rule can work.</summary>
    internal IReadOnlyList<AppModeConfig> Due()
    {
        if (settings.GetBool(AppDefaults.AppRulesOfferAnswered) || !settings.GetBool(AppDefaults.AiEnhancementEnabled))
            return [];
        var configs = rules.GetConfigs();
        if (configs.Exists(c => c.IsEnabled))
            return [];
        return configs.Where(c => AppModeTemplates.Defaults.Any(t => t.Key == c.SeedKey)
                // A rule the user also gave a speech model or language does more than the line says.
                && string.IsNullOrEmpty(c.ModelOverride) && string.IsNullOrEmpty(c.LanguageOverride)
                && !string.IsNullOrWhiteSpace(c.Name)
                && !string.IsNullOrEmpty(c.LinkedEnhancementId) && canRun(c.LinkedEnhancementId)
                && c.ProcessPatterns.Any(isInstalled))
            .ToList();
    }

    internal static string Line(IReadOnlyList<AppModeConfig> due) =>
        $"App Mode can choose the AI enhancement per app: {string.Join(", ", due.Select(c => c.Name))}.";

    /// <summary>Turns on the offered rules that can still work; false, with nothing changed, when none can.</summary>
    /// <param name="offeredIds">The rules the line named when it was clicked.</param>
    internal bool TurnOn(IReadOnlyCollection<string> offeredIds)
    {
        var due = Due().Where(c => offeredIds.Contains(c.Id)).ToList();
        if (due.Count == 0) return false;
        foreach (var rule in due) rule.IsEnabled = true;
        rules.SaveConfigs(rules.GetConfigs());
        Dismiss();
        Log.ForContext<AppRulesOffer>().Information("App Mode: {Count} ready-made rules turned on from Home", due.Count);
        return true;
    }

    internal void Dismiss() => settings.SetBool(AppDefaults.AppRulesOfferAnswered, true);

    /// <summary>Whether Windows knows an app by this process name: a registered program, or a link type of that name (Slack, Discord, WhatsApp, WeChat).</summary>
    // shortcut: an uninstalled app can leave its link type behind and be offered, its rule then never matches; ask Windows for the installed packages if a user reports one.
    internal static bool IsInstalled(string processName)
    {
        try
        {
            using var user = Registry.CurrentUser.OpenSubKey($"{AppPaths}{processName}.exe");
            using var machine = Registry.LocalMachine.OpenSubKey($"{AppPaths}{processName}.exe");
            using var link = Registry.ClassesRoot.OpenSubKey(processName);
            using var opens = link?.OpenSubKey(@"shell\open\command");
            return user is not null || machine is not null
                || (link?.GetValue("URL Protocol") is not null && OpensProcess(opens?.GetValue(null) as string, processName));
        }
        catch (Exception ex)
        {
            Log.ForContext<AppRulesOffer>().Debug("App Mode: an installed-app check failed ({ExceptionType})", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Whether a link type's command runs that process: WeChat 3 answers "weixin" links as WeChat.exe, which its rule does not match. A Store app names no command.</summary>
    internal static bool OpensProcess(string? command, string processName) =>
        string.IsNullOrEmpty(command) || command.Contains($"{processName}.exe", StringComparison.OrdinalIgnoreCase);
}

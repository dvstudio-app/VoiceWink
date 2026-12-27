using Microsoft.EntityFrameworkCore;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models;
using VoiceWink.Models.Entities;
using VoiceWink.Services.Data;
using JsonValueKind = global::System.Text.Json.JsonValueKind;
using SettingsService = VoiceWink.Services.System.SettingsService;

namespace VoiceWink.Services.AIEnhancement;

/// <summary>IMG-43: whether image generation is there at all; every surface and every run asks here.</summary>
internal static class ImageGenerationFeature
{
    /// <summary>The build's own kill switch; <c>static readonly</c>, not <c>const</c>, so guarded code is not unreachable (CS0162).</summary>
    public static readonly bool IsEnabled = true;

    internal const string OffReason = "Image generation is off";

    private static ILogger Logger => Log.ForContext(typeof(ImageGenerationFeature));

    /// <summary>The user's switch; never decided reads as on, so nobody loses images to a failed read.</summary>
    internal static bool IsOn(SettingsService settings) =>
        IsEnabled && settings.GetBoolDefaulted(AppDefaults.ImageGenerationEnabled);

    internal static void Set(SettingsService settings, bool on)
    {
        settings.SetBool(AppDefaults.ImageGenerationEnabled, on);
        Logger.Information("Image generation set: {State}", on ? "on" : "off");
    }

    /// <summary>The prompts that can run or be shown; never save this list back, the hidden prompts are missing from it.</summary>
    internal static IReadOnlyList<CustomPrompt> Usable(IReadOnlyList<CustomPrompt> prompts, SettingsService settings) =>
        IsOn(settings) ? prompts : [.. prompts.Where(p => !p.IsImageGeneration)];

    /// <summary>At startup, once: on for anyone who has used images, off for everyone else; undecided while something cannot be read.</summary>
    /// <param name="dbFactory">Null when the database could not be opened.</param>
    internal static void DecideOnce(SettingsService settings, IDbContextFactory<VoiceWinkDbContext>? dbFactory, string imagesDir)
    {
        if (settings.Contains(AppDefaults.ImageGenerationEnabled) || settings.IsFileUnreadable || settings.IsPersistenceSuppressed)
            return;

        bool?[] used = [UsedInSettings(settings), HasImageFile(imagesDir), HasImageRow(dbFactory)];
        if (used.Contains(true))
            Set(settings, true);
        else if (used.Contains(null))
            Logger.Warning("Image generation: earlier use could not be read; it stays on and is checked again at the next start");
        else
            Set(settings, false);
    }

    /// <summary>An image hotkey, or an image enhancement the user made, changed, configured, activated, gave a hotkey or linked to an App Mode; null when unreadable.</summary>
    /// <remarks>A saved image key says nothing: ENH-47 copied every text key into the image slot.</remarks>
    internal static bool? UsedInSettings(SettingsService settings)
    {
        if (!string.IsNullOrEmpty(settings.GetString(AppDefaults.GenerateImageHotkeyModifier, "")))
            return true;

        var kind = settings.GetValueKind(AppDefaults.CustomPrompts);
        if (kind is JsonValueKind.Undefined or JsonValueKind.Null)
            return false;
        var json = settings.GetString(AppDefaults.CustomPrompts, "");
        if (kind == JsonValueKind.String && json.Length == 0)
            return false;
        if (kind != JsonValueKind.String || !CustomPrompt.TryReadList(json, out var prompts, out _))
            return null;

        var lastActive = settings.GetString(AppDefaults.LastActivePromptId, "");
        var appModes = settings.GetString(AppDefaults.AppModeConfigs, "");
        return prompts?.Exists(p => p.IsImageGeneration
            && (p.IsActive || p.Id == lastActive || appModes.Contains(p.Id, StringComparison.Ordinal)
                || !BuiltInEnhancement.IsUntouched(p) || IsConfigured(p))) == true;
    }

    /// <summary>What the Configure dialog saves on a built-in itself, which <see cref="BuiltInEnhancement.IsUntouched"/> does not look at.</summary>
    private static bool IsConfigured(CustomPrompt p) =>
        new[] { p.Hotkey, p.ProviderOverride, p.ModelOverride, p.LanguageOverride, p.ImageAspect, p.ImageSizeTier, p.ImageQuality, p.ImageThinking, p.ImageFormat }
            .Any(v => !string.IsNullOrEmpty(v));

    private static bool? HasImageFile(string imagesDir)
    {
        try
        {
            return Directory.EnumerateFiles(imagesDir).Any();
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Logger.Warning("Images folder could not be read: {ErrorType}", ex.GetType().Name);
            return null;
        }
    }

    private static bool? HasImageRow(IDbContextFactory<VoiceWinkDbContext>? dbFactory)
    {
        if (dbFactory is null)
            return null;
        try
        {
            using var db = dbFactory.CreateDbContext();
            return db.TranscriptionRecords.Any(r => r.WasEnhanced
                && (r.EnhancedText == TranscriptionRecord.ImageGeneratedMarker || r.EnhancedText == TranscriptionRecord.ImageFailedMarker));
        }
        catch (Exception ex)
        {
            Logger.Warning("History could not be read for earlier images: {ErrorType}", ex.GetType().Name);
            return null;
        }
    }
}

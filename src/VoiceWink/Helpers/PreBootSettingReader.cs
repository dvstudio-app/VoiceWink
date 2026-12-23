namespace VoiceWink.Helpers;

/// <summary>What a pre-boot read of one boolean setting found.</summary>
public enum PreBootSetting
{
    /// <summary>No <c>settings.json</c> at all (a first install, or one whose data was removed).</summary>
    FileAbsent,

    /// <summary>The file is a readable JSON object without this key.</summary>
    KeyAbsent,

    /// <summary>The key holds JSON <c>true</c>.</summary>
    True,

    /// <summary>The key holds JSON <c>false</c>.</summary>
    False,

    /// <summary>The file could not be read or parsed, its root is not an object, or the key holds
    /// something other than a JSON boolean.</summary>
    Unreadable,
}

/// <summary>
/// The ONE reader of a boolean setting straight from <c>settings.json</c>, for code that runs before
/// any <c>SettingsService</c> exists — the crash opt-in, the GPU toggle and the verbose-logging flag at
/// startup. A real <c>SettingsService</c> would log and start its own debounce timer, both undesirable there.
///
/// <para>It reports WHAT it found and never decides: each caller chooses the direction an absent or
/// unreadable value fails in (<see cref="ReadBool"/>), because the right direction differs — consent
/// fails off, and a performance preference fails toward its default.</para>
/// </summary>
internal static class PreBootSettingReader
{
    /// <summary>Test seam (UPD-6): the wait before each retry of a read that another program briefly refused.</summary>
    internal static Action<int> _retryBackoff = TransientFileRetry.DefaultBackoff;

    public static PreBootSetting Read(string settingsFilePath, string key)
    {
        // REL-19: a recorded consent opt-out wins over the file, an absent file or key included.
        if (ConsentTombstone.IsVetoed(settingsFilePath, key)) return PreBootSetting.False;

        // Read first, never File.Exists: it answers false on an ACCESS error too, which would turn
        // settings that exist but cannot be read into "absent" (SettingsService's own TryLoadPrimary
        // avoids File.Exists for the same reason). Only a missing file or folder is absent.
        string json;
        try
        {
            // UPD-6: unretried, one short lock at launch gave each caller its unreadable answer for the session.
            json = TransientFileRetry.Run(() => File.ReadAllText(settingsFilePath), _retryBackoff);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return PreBootSetting.FileAbsent;
        }
        catch
        {
            return PreBootSetting.Unreadable;
        }

        try
        {
            using var doc = global::System.Text.Json.JsonDocument.Parse(json);
            // Guard against a top-level array or primitive — TryGetProperty throws on non-object roots.
            if (doc.RootElement.ValueKind != global::System.Text.Json.JsonValueKind.Object) return PreBootSetting.Unreadable;
            if (!doc.RootElement.TryGetProperty(key, out var el)) return PreBootSetting.KeyAbsent;
            return el.ValueKind switch
            {
                global::System.Text.Json.JsonValueKind.True => PreBootSetting.True,
                global::System.Text.Json.JsonValueKind.False => PreBootSetting.False,
                _ => PreBootSetting.Unreadable,
            };
        }
        catch
        {
            return PreBootSetting.Unreadable;
        }
    }

    /// <summary>The setting as a bool: the stored value when it is a JSON boolean,
    /// <paramref name="whenAbsent"/> when the file or the key is missing, and
    /// <paramref name="whenUnreadable"/> otherwise.</summary>
    public static bool ReadBool(string settingsFilePath, string key, bool whenAbsent, bool whenUnreadable) =>
        Read(settingsFilePath, key) switch
        {
            PreBootSetting.True => true,
            PreBootSetting.False => false,
            PreBootSetting.FileAbsent or PreBootSetting.KeyAbsent => whenAbsent,
            _ => whenUnreadable,
        };
}

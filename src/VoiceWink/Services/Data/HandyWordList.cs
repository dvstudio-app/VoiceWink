using System.Text.Json;
using Serilog;
using VoiceWink.Services.System;

namespace VoiceWink.Services.Data;

/// <summary>DCT-17: reads the word list of the dictation app Handy out of its settings file, and nothing else in it: that file also holds the user's API keys.</summary>
public static class HandyWordList
{
    private static ILogger Logger => Log.ForContext(typeof(HandyWordList));

    /// <summary>Handy's own box allows 50 characters; anything far longer is not a word.</summary>
    internal const int MaxWordLength = 100;

    internal const string NotHandy = "This file isn't a Handy settings file.";
    internal const string Damaged = "Handy's word list is damaged.";
    internal const string Unreadable = "Handy's settings file couldn't be read.";
    internal const string TooLarge = "This file is too large to be a Handy settings file.";

    /// <summary>Where an installed Handy keeps its settings; portable Handy has the same file in the Data folder beside its program.</summary>
    public static string DefaultPath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "com.pais.handy", "settings_store.json");

    /// <summary>The words as a validated Dictionary import; throws <see cref="BackupFileRefusedException"/> with the sentence to show.</summary>
    public static async Task<ImportExportService.BackupFile> ReadAsync(string filePath)
    {
        byte[] json = [];
        try
        {
            // Sharing everything, so a running Handy can save meanwhile; no buffer, so the bytes are only in the array cleared below.
            await using (var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, useAsync: true))
            {
                if (file.Length > ImportExportService.MaxBackupBytes)
                    throw new BackupFileRefusedException(TooLarge);
                json = new byte[file.Length];
                await file.ReadExactlyAsync(json).ConfigureAwait(false);
            }

            var (words, skipped) = Parse(json);
            return new ImportExportService.BackupFile(
                new Dictionary<string, JsonElement>(), new DictionarySnapshot(words, [], []), skipped, "Handy word list");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The type only: the message names the path, and with it the Windows user name.
            Logger.Warning("Handy's settings file could not be read: {ExceptionType:l} (HResult 0x{HResult:X8})", ex.GetType().Name, ex.HResult);
            throw new BackupFileRefusedException(Unreadable);
        }
        finally
        {
            Array.Clear(json); // it held the API keys
        }
    }

    /// <summary>The words to add: new to <paramref name="present"/>, exactly as the import's own merge will decide.</summary>
    internal static IReadOnlyList<string> NewWords(IEnumerable<string> present, ImportExportService.BackupFile handy)
        => DictionaryTransfer.WithoutShippedDefaults(
            new DictionarySnapshot(DictionaryMerge.Decide(present, [], handy.Dictionary!.Words, []).WordsToAdd, [], [])).Words;

    /// <summary>Walks to <c>settings.custom_words</c> and skips every other value unread.</summary>
    internal static (List<string> Words, int Skipped) Parse(ReadOnlySpan<byte> json)
    {
        if (json.StartsWith("\uFEFF"u8)) json = json[3..]; // a hand-edited file can carry a byte-order mark, which the reader refuses
        try
        {
            var reader = new Utf8JsonReader(json);
            if (!reader.Read() || !MoveToProperty(ref reader, "settings"u8) || reader.TokenType != JsonTokenType.StartObject)
                throw new BackupFileRefusedException(NotHandy);

            var words = new List<string>();
            var skipped = 0;
            if (MoveToProperty(ref reader, "custom_words"u8)) // Handy fills in a missing list with an empty one
            {
                if (reader.TokenType != JsonTokenType.StartArray)
                    throw new BackupFileRefusedException(Damaged);
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                {
                    if (ReadWord(ref reader) is { } word) words.Add(word);
                    else skipped++;
                }
            }
            while (reader.Read()) { } // a file cut off or damaged further on is refused, its values still unread
            return (words, skipped);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException and not BackupFileRefusedException) // the second: a name with broken characters
        {
            throw new BackupFileRefusedException(NotHandy); // the parser's text can quote the file, so it is dropped
        }
    }

    /// <summary>From an object's start to the value of its property, or false at the object's end (or when it is no object).</summary>
    private static bool MoveToProperty(ref Utf8JsonReader reader, ReadOnlySpan<byte> name)
    {
        if (reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var found = reader.ValueTextEquals(name);
            reader.Read();
            if (found) return true;
            reader.Skip();
        }
        return false;
    }

    /// <summary>The word on one line, or null for anything that is not a usable word.</summary>
    private static string? ReadWord(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.String)
        {
            reader.Skip();
            return null;
        }
        string text;
        try { text = reader.GetString()!; }
        catch (InvalidOperationException) { return null; } // broken characters
        var word = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return word.Length is > 0 and <= MaxWordLength ? word : null;
    }
}

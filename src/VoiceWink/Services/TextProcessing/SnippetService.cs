using Microsoft.EntityFrameworkCore;
using Serilog;
using VoiceWink.Helpers;
using VoiceWink.Models.Entities;
using VoiceWink.Services.Data;
using VoiceWink.Services.System;

namespace VoiceWink.Services.TextProcessing;

public enum SnippetSaveResult { Saved, NoTrigger, NoText, TriggerTaken, Gone }

/// <summary>DCT-14: the stored snippets. Neither a trigger nor a text is ever logged: a snippet can be an address or a bank number.</summary>
public sealed class SnippetService(IDbContextFactory<VoiceWinkDbContext> dbFactory, SettingsService settings)
{
    private static ILogger Logger => Log.ForContext<SnippetService>();

    private static readonly IReadOnlyDictionary<string, string> None = new Dictionary<string, string>();

    /// <summary>The texts by <see cref="SnippetMatch.Key"/>; empty while the Dictionary is off, or when they cannot be read, so the dictation goes on.</summary>
    internal IReadOnlyDictionary<string, string> Load()
    {
        if (!settings.GetBool(AppDefaults.DictionaryEnabled, true)) return None;
        try
        {
            using var db = dbFactory.CreateDbContext();
            var byKey = new Dictionary<string, string>();
            foreach (var row in db.Snippets.AsNoTracking().OrderBy(s => s.Id))
                byKey.TryAdd(SnippetMatch.Key(row.Trigger), row.Text);
            byKey.Remove("");
            return byKey;
        }
        catch (Exception ex)
        {
            Logger.Warning(ex, "Snippets could not be read; the dictation goes on without them");
            return None;
        }
    }

    public async Task<List<Snippet>> ListAsync()
    {
        using var db = dbFactory.CreateDbContext();
        var rows = await db.Snippets.AsNoTracking().ToListAsync();
        rows.Sort((a, b) => string.Compare(a.Trigger, b.Trigger, StringComparison.OrdinalIgnoreCase));
        return rows;
    }

    /// <summary>Adds a snippet, or saves the one with <paramref name="id"/>; writes nothing unless it returns Saved.</summary>
    public async Task<SnippetSaveResult> SaveAsync(int? id, string trigger, string text)
    {
        var key = SnippetMatch.Key(trigger);
        if (key.Length == 0) return SnippetSaveResult.NoTrigger;
        if (string.IsNullOrWhiteSpace(text)) return SnippetSaveResult.NoText;

        using var db = dbFactory.CreateDbContext();
        var rows = await db.Snippets.ToListAsync();
        if (rows.Any(s => s.Id != id && SnippetMatch.Key(s.Trigger) == key)) return SnippetSaveResult.TriggerTaken;

        var row = id is null ? db.Snippets.Add(new Snippet()).Entity : rows.Find(s => s.Id == id);
        if (row is null) return SnippetSaveResult.Gone;
        (row.Trigger, row.Text) = (SnippetMatch.OneLine(trigger), SnippetMatch.StoredText(text));
        await db.SaveChangesAsync();
        return SnippetSaveResult.Saved;
    }

    public async Task DeleteAsync(int id)
    {
        using var db = dbFactory.CreateDbContext();
        if (await db.Snippets.FindAsync(id) is not { } row) return;
        db.Snippets.Remove(row);
        await db.SaveChangesAsync();
    }

    /// <summary>Undoes a delete; nothing when the same trigger was added again meanwhile.</summary>
    public async Task RestoreAsync(Snippet snippet)
    {
        using var db = dbFactory.CreateDbContext();
        var key = SnippetMatch.Key(snippet.Trigger);
        if ((await db.Snippets.AsNoTracking().ToListAsync()).Any(s => s.Id == snippet.Id || SnippetMatch.Key(s.Trigger) == key)) return;
        db.Snippets.Add(snippet);
        await db.SaveChangesAsync();
    }
}

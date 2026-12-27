using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using VoiceWink.Models.Entities;

namespace VoiceWink.Services.Data;

/// <summary>
/// EF Core context for VoiceWink — SQLite at %LOCALAPPDATA%/VoiceWink/voicewink.db.
/// </summary>
public class VoiceWinkDbContext : DbContext
{
    public DbSet<WordReplacement> WordReplacements => Set<WordReplacement>();
    public DbSet<TranscriptionRecord> TranscriptionRecords => Set<TranscriptionRecord>();
    public DbSet<VocabularyWord> VocabularyWords => Set<VocabularyWord>();
    public DbSet<Snippet> Snippets => Set<Snippet>();

    private readonly string _dbPath;

    public VoiceWinkDbContext()
    {
        Helpers.AppPaths.EnsureRoot();
        _dbPath = Helpers.AppPaths.DatabaseFile;
    }

    public VoiceWinkDbContext(DbContextOptions<VoiceWinkDbContext> options) : base(options)
    {
        _dbPath = string.Empty; // Options-based constructor uses configured connection
    }

    protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
    {
        if (!optionsBuilder.IsConfigured)
        {
            optionsBuilder.UseSqlite($"Data Source={_dbPath}");
        }

        optionsBuilder.AddInterceptors(UnicodeLowerInterceptor.Instance);
    }

    /// <summary>HIS-16: SQLite's built-in lower() folds only A-Z, so EF's ToLower() missed "Über"; replace it on every connection EF opens.</summary>
    private sealed class UnicodeLowerInterceptor : DbConnectionInterceptor
    {
        internal static readonly UnicodeLowerInterceptor Instance = new();

        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
            => Register(connection);

        public override Task ConnectionOpenedAsync(
            DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            Register(connection);
            return Task.CompletedTask;
        }

        // Matches SearchQuery's ToLowerInvariant; replaced only on EF-opened connections, so no index may use lower().
        private static void Register(DbConnection connection)
        {
            if (connection is SqliteConnection sqlite)
                sqlite.CreateFunction("lower", (string? s) => s?.ToLowerInvariant(), isDeterministic: true);
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<WordReplacement>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.OriginalText).IsRequired();
            entity.Property(e => e.ReplacementText).IsRequired();
        });

        modelBuilder.Entity<TranscriptionRecord>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Text).IsRequired();
            entity.HasIndex(e => e.Timestamp);
        });

        modelBuilder.Entity<VocabularyWord>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Word).IsRequired();
            entity.HasIndex(e => e.Word).IsUnique();
        });

        modelBuilder.Entity<Snippet>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Trigger).IsRequired();
            entity.Property(e => e.Text).IsRequired();
        });
    }
}

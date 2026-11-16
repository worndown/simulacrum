using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Simulacrum.AI.Chat;
using Simulacrum.AI.Storage.Sqlite.Entities;

namespace Simulacrum.AI.Storage.Sqlite;

/// <summary>
/// EF Core context for the SQLite conversation store. Defines the normalized
/// Folders → Conversations → Messages → ContentParts schema plus the append-only UsageRecords table. The FTS5
/// full-text index (<see cref="FtsTableName"/>) and its sync triggers are created via raw SQL in the
/// initial migration and are intentionally absent from this model.
/// </summary>
internal sealed class ConversationDbContext : DbContext
{
    /// <summary>Name of the FTS5 virtual table maintained outside the EF model.</summary>
    public const string FtsTableName = "ConversationFts";

    public ConversationDbContext(DbContextOptions<ConversationDbContext> options)
        : base(options)
    {
    }

    public DbSet<ConversationEntity> Conversations => this.Set<ConversationEntity>();

    public DbSet<FolderEntity> Folders => this.Set<FolderEntity>();

    public DbSet<MessageEntity> Messages => this.Set<MessageEntity>();

    public DbSet<ContentPartEntity> ContentParts => this.Set<ContentPartEntity>();

    public DbSet<UsageRecordEntity> UsageRecords => this.Set<UsageRecordEntity>();

    /// <inheritdoc />
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no native DateTimeOffset. Persist every timestamp as a tick-precise, UTC-normalized
        // ISO-8601 string so values compare exactly (the UpdatedAt concurrency token) and sort
        // chronologically by ordinary text ordering.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FolderEntity>(entity =>
        {
            entity.ToTable("Folders", table => table.HasCheckConstraint(
                "CK_Folders_RootParent", "(Path = '/' AND ParentPath IS NULL) OR (Path <> '/' AND ParentPath IS NOT NULL)"));
            entity.HasKey(f => f.Path);
            entity.Property(f => f.Path).UseCollation("BINARY").ValueGeneratedNever();
            entity.Property(f => f.ParentPath).UseCollation("BINARY");
            entity.HasIndex(f => f.ParentPath);
            entity.HasOne<FolderEntity>().WithMany().HasForeignKey(f => f.ParentPath)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasData(new FolderEntity { Path = ConversationPath.Root });
        });

        modelBuilder.Entity<ConversationEntity>(entity =>
        {
            entity.ToTable("Conversations");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Id).ValueGeneratedNever();
            entity.Property(c => c.Path).IsRequired().UseCollation("BINARY").HasDefaultValue(ConversationPath.Root);
            entity.HasOne<FolderEntity>().WithMany().HasForeignKey(c => c.Path)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(c => new { c.Path, c.UpdatedAt });

            // Sort fields for ConversationQuery (CreatedAt / UpdatedAt / Name).
            entity.HasIndex(c => c.UpdatedAt);
            entity.HasIndex(c => c.CreatedAt);
            entity.HasIndex(c => c.Name);

            // Flag filters for ConversationFilter (Active / Archived / Favorites / All).
            entity.HasIndex(c => c.IsArchived);
            entity.HasIndex(c => c.IsFavorite);

            entity.HasMany(c => c.Messages)
                .WithOne(m => m.Conversation!)
                .HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MessageEntity>(entity =>
        {
            entity.ToTable("Messages");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.Id).ValueGeneratedNever();

            // Ordered load + the append-index optimistic-concurrency check.
            entity.HasIndex(m => new { m.ConversationId, m.OrderIndex }).IsUnique();

            entity.HasMany(m => m.Contents)
                .WithOne(p => p.Message!)
                .HasForeignKey(p => p.MessageId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ContentPartEntity>(entity =>
        {
            entity.ToTable("ContentParts");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.Id).ValueGeneratedNever();

            entity.HasIndex(p => new { p.MessageId, p.OrderIndex }).IsUnique();
        });

        modelBuilder.Entity<UsageRecordEntity>(entity =>
        {
            entity.ToTable("UsageRecords");
            entity.HasKey(u => u.Id);
            entity.Property(u => u.Id).ValueGeneratedNever();
            entity.Property(u => u.Publisher).HasDefaultValue(ModelPublishers.Unknown);

            // UsageQuery filters (all optional, AND-combined).
            entity.HasIndex(u => u.Timestamp);
            entity.HasIndex(u => u.ConversationId);
            entity.HasIndex(u => u.TurnId);
            entity.HasIndex(u => u.Provider);
            entity.HasIndex(u => u.Publisher);
            entity.HasIndex(u => u.ModelId);
        });
    }

    /// <summary>
    /// Round-trips <see cref="DateTimeOffset"/> as a fixed-width, UTC ISO-8601 string with full tick
    /// precision. Fixed width + UTC normalization make ordinary text comparison both exact (for the
    /// optimistic-concurrency token) and chronological (for sorting).
    /// </summary>
    private sealed class UtcDateTimeOffsetConverter : ValueConverter<DateTimeOffset, string>
    {
        // e.g. 2026-06-12T10:11:12.1234567+00:00
        private const string Format = "yyyy-MM-ddTHH:mm:ss.fffffffK";

        public UtcDateTimeOffsetConverter()
            : base(
                v => v.ToUniversalTime().ToString(Format, CultureInfo.InvariantCulture),
                v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
        {
        }
    }
}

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
    /// <summary>
    /// Name of the FTS5 virtual table maintained outside the EF model.
    /// </summary>
    public const string FtsTableName = "ConversationFts";

    /// <summary>
    /// Creates a context using the supplied SQLite database options.
    /// </summary>
    public ConversationDbContext(DbContextOptions<ConversationDbContext> options)
        : base(options)
    {
    }

    /// <summary>
    /// Conversation metadata rows.
    /// </summary>
    public DbSet<ConversationEntity> Conversations => this.Set<ConversationEntity>();

    /// <summary>
    /// Persistent folder rows, including the root folder.
    /// </summary>
    public DbSet<FolderEntity> Folders => this.Set<FolderEntity>();

    /// <summary>
    /// Message rows belonging to conversations.
    /// </summary>
    public DbSet<MessageEntity> Messages => this.Set<MessageEntity>();

    /// <summary>
    /// Serialized content-part rows belonging to messages.
    /// </summary>
    public DbSet<ContentPartEntity> ContentParts => this.Set<ContentPartEntity>();

    /// <summary>
    /// Append-only model-call usage rows.
    /// </summary>
    public DbSet<UsageRecordEntity> UsageRecords => this.Set<UsageRecordEntity>();

    /// <summary>
    /// Journaled execution turn rows and their transcript evidence.
    /// </summary>
    public DbSet<ExecutionTurnEntity> ExecutionTurns => this.Set<ExecutionTurnEntity>();

    /// <summary>
    /// Tool invocation attempt rows belonging to journaled turns.
    /// </summary>
    public DbSet<ToolExecutionEntity> ToolExecutions => this.Set<ToolExecutionEntity>();

    /// <summary>
    /// Configures UTC-normalized, tick-precise string storage for all timestamps.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no native DateTimeOffset. Persist every timestamp as a tick-precise, UTC-normalized
        // ISO-8601 string so values compare exactly (the UpdatedAt concurrency token) and sort
        // chronologically by ordinary text ordering.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<UtcDateTimeOffsetConverter>();
    }

    /// <summary>
    /// Configures persistence tables, relationships, indexes, and journal integrity constraints.
    /// </summary>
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

        modelBuilder.Entity<ExecutionTurnEntity>(entity =>
        {
            entity.ToTable("ExecutionTurns", table =>
            {
                table.HasCheckConstraint("CK_ExecutionTurns_Versions", "Version >= 0 AND ReviewVersion >= 0 AND LatestSnapshotSequence >= 0 AND TranscriptPayloadVersion > 0 AND (ReviewedExecutionVersion IS NULL OR ReviewedExecutionVersion >= 0)");
                table.HasCheckConstraint("CK_ExecutionTurns_Mode", "PersistenceMode IN (0, 1, 2) AND (BaseMessageCount IS NULL OR BaseMessageCount >= 0) AND (PersistenceMode <> 2 OR (ConversationId IS NOT NULL AND BaseMessageCount IS NOT NULL))");
                table.HasCheckConstraint("CK_ExecutionTurns_Status", "Status IN (0, 1, 2) AND ((Status = 2 AND CompletedAt IS NOT NULL) OR (Status <> 2 AND CompletedAt IS NULL))");
                table.HasCheckConstraint("CK_ExecutionTurns_Interruption", "InterruptionReason IS NULL OR InterruptionReason BETWEEN 0 AND 10");
            });
            entity.HasKey(t => t.TurnId);
            entity.Property(t => t.TurnId).ValueGeneratedNever();
            entity.Property(t => t.OwnerId).IsRequired().UseCollation("BINARY");
            entity.HasIndex(t => new { t.Status, t.UpdatedAt, t.TurnId });
            entity.HasIndex(t => new { t.ConversationId, t.UpdatedAt, t.TurnId });
            entity.HasIndex(t => new { t.OwnerId, t.UpdatedAt, t.TurnId });
            entity.HasMany(t => t.Attempts).WithOne().HasForeignKey(a => a.TurnId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ToolExecutionEntity>(entity =>
        {
            entity.ToTable("ToolExecutions", table =>
            {
                table.HasCheckConstraint("CK_ToolExecutions_Position", "AttemptSequence >= 0 AND ModelRequestIndex >= 0 AND MessageIndex >= 0 AND ContentIndex >= 0 AND CallOccurrenceIndex >= 0 AND PayloadVersion > 0");
                table.HasCheckConstraint("CK_ToolExecutions_Observation", "(Observation IS NULL AND ObservedAt IS NULL) OR (Observation IS NOT NULL AND Observation BETWEEN 0 AND 3 AND ObservedAt IS NOT NULL)");
                table.HasCheckConstraint("CK_ToolExecutions_Dispatch", "(DispatchState = 0 AND CheckpointedAt IS NOT NULL AND NotInvokedReason IS NULL AND (Observation IS NULL OR Observation IN (1, 2, 3))) OR (DispatchState = 1 AND NotInvokedReason IS NOT NULL AND NotInvokedReason BETWEEN 0 AND 2 AND Observation IS NOT NULL AND Observation = 0 AND ObservedAt IS NOT NULL AND InvocationStartedAt IS NULL AND (CheckpointedAt IS NULL OR NotInvokedReason = 1))");
                table.HasCheckConstraint("CK_ToolExecutions_Start", "(Observation IS NULL AND InvocationStartedAt IS NULL) OR (Observation IS NOT NULL AND (Observation = 0 OR (Observation IN (1, 2, 3) AND InvocationStartedAt IS NOT NULL)))");
                table.HasCheckConstraint("CK_ToolExecutions_Result", "Observation <> 1 OR ResultCaptured = 1 OR CaptureErrorJson IS NOT NULL");
                table.HasCheckConstraint("CK_ToolExecutions_Error", "Observation IS NULL OR Observation NOT IN (2, 3) OR ErrorJson IS NOT NULL");
            });
            entity.HasKey(a => a.AttemptId);
            entity.Property(a => a.AttemptId).ValueGeneratedNever();
            entity.Property(a => a.ResultCaptured).HasDefaultValue(false);
            entity.HasIndex(a => new { a.TurnId, a.AttemptSequence }).IsUnique();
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

        /// <summary>
        /// Creates a converter between UTC timestamps and fixed-width ISO-8601 strings.
        /// </summary>
        public UtcDateTimeOffsetConverter()
            : base(
                v => v.ToUniversalTime().ToString(Format, CultureInfo.InvariantCulture),
                v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind))
        {
        }
    }
}

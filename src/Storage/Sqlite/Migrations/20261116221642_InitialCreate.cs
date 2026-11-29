using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulacrum.AI.Storage.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class InitialCreate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Folders",
                columns: table => new
                {
                    Path = table.Column<string>(type: "TEXT", nullable: false, collation: "BINARY"),
                    ParentPath = table.Column<string>(type: "TEXT", nullable: true, collation: "BINARY")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Folders", x => x.Path);
                    table.CheckConstraint("CK_Folders_RootParent", "(Path = '/' AND ParentPath IS NULL) OR (Path <> '/' AND ParentPath IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_Folders_Folders_ParentPath",
                        column: x => x.ParentPath,
                        principalTable: "Folders",
                        principalColumn: "Path",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UsageRecords",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TurnId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MessageId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Provider = table.Column<string>(type: "TEXT", nullable: false),
                    Publisher = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "Unknown"),
                    ModelId = table.Column<string>(type: "TEXT", nullable: false),
                    ModelName = table.Column<string>(type: "TEXT", nullable: false),
                    Timestamp = table.Column<string>(type: "TEXT", nullable: false),
                    InputTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    OutputTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    CachedInputTokens = table.Column<int>(type: "INTEGER", nullable: true),
                    ReasoningTokens = table.Column<int>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UsageRecords", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Conversations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Name = table.Column<string>(type: "TEXT", nullable: true),
                    Path = table.Column<string>(type: "TEXT", nullable: false, defaultValue: "/", collation: "BINARY"),
                    CreatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    IsFavorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsArchived = table.Column<bool>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Conversations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Conversations_Folders_Path",
                        column: x => x.Path,
                        principalTable: "Folders",
                        principalColumn: "Path",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Messages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrderIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    Role = table.Column<string>(type: "TEXT", nullable: false),
                    AuthorName = table.Column<string>(type: "TEXT", nullable: true),
                    AdditionalPropertiesJson = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<string>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Messages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Messages_Conversations_ConversationId",
                        column: x => x.ConversationId,
                        principalTable: "Conversations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ContentParts",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    MessageId = table.Column<Guid>(type: "TEXT", nullable: false),
                    OrderIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentType = table.Column<string>(type: "TEXT", nullable: false),
                    Json = table.Column<string>(type: "TEXT", nullable: false),
                    Text = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ContentParts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ContentParts_Messages_MessageId",
                        column: x => x.MessageId,
                        principalTable: "Messages",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "Folders",
                columns: new[] { "Path", "ParentPath" },
                values: new object[] { "/", null });

            migrationBuilder.CreateIndex(
                name: "IX_ContentParts_MessageId_OrderIndex",
                table: "ContentParts",
                columns: new[] { "MessageId", "OrderIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_CreatedAt",
                table: "Conversations",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_IsArchived",
                table: "Conversations",
                column: "IsArchived");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_IsFavorite",
                table: "Conversations",
                column: "IsFavorite");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Name",
                table: "Conversations",
                column: "Name");

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_Path_UpdatedAt",
                table: "Conversations",
                columns: new[] { "Path", "UpdatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Conversations_UpdatedAt",
                table: "Conversations",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Folders_ParentPath",
                table: "Folders",
                column: "ParentPath");

            migrationBuilder.CreateIndex(
                name: "IX_Messages_ConversationId_OrderIndex",
                table: "Messages",
                columns: new[] { "ConversationId", "OrderIndex" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_ConversationId",
                table: "UsageRecords",
                column: "ConversationId");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_ModelId",
                table: "UsageRecords",
                column: "ModelId");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_Provider",
                table: "UsageRecords",
                column: "Provider");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_Publisher",
                table: "UsageRecords",
                column: "Publisher");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_Timestamp",
                table: "UsageRecords",
                column: "Timestamp");

            migrationBuilder.CreateIndex(
                name: "IX_UsageRecords_TurnId",
                table: "UsageRecords",
                column: "TurnId");

            // Full-text search index (outside the EF model). One row per searchable unit: a conversation
            // title, or a message text part. 'body' is indexed; conversationId/sourceId are stored only.
            migrationBuilder.Sql(
                "CREATE VIRTUAL TABLE ConversationFts USING fts5(" +
                "body, conversationId UNINDEXED, sourceId UNINDEXED, tokenize = 'unicode61');");

            // Title rows are keyed by sourceId = conversation Id; content-part rows by sourceId = part Id.
            migrationBuilder.Sql(@"
                CREATE TRIGGER trg_Conversations_ai_fts AFTER INSERT ON Conversations
                WHEN NEW.Name IS NOT NULL
                BEGIN
                    INSERT INTO ConversationFts(body, conversationId, sourceId)
                    VALUES (NEW.Name, NEW.Id, NEW.Id);
                END;");

            migrationBuilder.Sql(@"
                CREATE TRIGGER trg_Conversations_au_fts AFTER UPDATE OF Name ON Conversations
                BEGIN
                    DELETE FROM ConversationFts WHERE sourceId = OLD.Id;
                    INSERT INTO ConversationFts(body, conversationId, sourceId)
                    SELECT NEW.Name, NEW.Id, NEW.Id WHERE NEW.Name IS NOT NULL;
                END;");

            // Removes the title row and every message-text row for the conversation, covering FK cascade
            // deletes (whose per-child triggers do not fire while recursive_triggers is off).
            migrationBuilder.Sql(@"
                CREATE TRIGGER trg_Conversations_ad_fts AFTER DELETE ON Conversations
                BEGIN
                    DELETE FROM ConversationFts WHERE conversationId = OLD.Id;
                END;");

            migrationBuilder.Sql(@"
                CREATE TRIGGER trg_ContentParts_ai_fts AFTER INSERT ON ContentParts
                WHEN NEW.Text IS NOT NULL
                BEGIN
                    INSERT INTO ConversationFts(body, conversationId, sourceId)
                    SELECT NEW.Text, m.ConversationId, NEW.Id
                    FROM Messages m WHERE m.Id = NEW.MessageId;
                END;");

            migrationBuilder.Sql(@"
                CREATE TRIGGER trg_ContentParts_ad_fts AFTER DELETE ON ContentParts
                BEGIN
                    DELETE FROM ConversationFts WHERE sourceId = OLD.Id;
                END;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_ContentParts_ad_fts;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_ContentParts_ai_fts;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_Conversations_ad_fts;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_Conversations_au_fts;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_Conversations_ai_fts;");
            migrationBuilder.Sql("DROP TABLE IF EXISTS ConversationFts;");

            migrationBuilder.DropTable(
                name: "ContentParts");

            migrationBuilder.DropTable(
                name: "UsageRecords");

            migrationBuilder.DropTable(
                name: "Messages");

            migrationBuilder.DropTable(
                name: "Conversations");

            migrationBuilder.DropTable(
                name: "Folders");
        }
    }
}

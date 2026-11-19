using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Simulacrum.AI.Storage.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddToolExecutionJournal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExecutionTurns",
                columns: table => new
                {
                    TurnId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ConversationId = table.Column<Guid>(type: "TEXT", nullable: true),
                    OwnerId = table.Column<string>(type: "TEXT", nullable: false, collation: "BINARY"),
                    PersistenceMode = table.Column<int>(type: "INTEGER", nullable: false),
                    Status = table.Column<int>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    BaseMessageCount = table.Column<int>(type: "INTEGER", nullable: true),
                    CreatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<string>(type: "TEXT", nullable: false),
                    CompletedAt = table.Column<string>(type: "TEXT", nullable: true),
                    LatestSnapshotSequence = table.Column<long>(type: "INTEGER", nullable: false),
                    TranscriptPayloadVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    TranscriptSnapshotsJson = table.Column<string>(type: "TEXT", nullable: false),
                    InterruptionReason = table.Column<int>(type: "INTEGER", nullable: true),
                    InterruptionJson = table.Column<string>(type: "TEXT", nullable: true),
                    ReviewVersion = table.Column<long>(type: "INTEGER", nullable: false),
                    ReviewedExecutionVersion = table.Column<long>(type: "INTEGER", nullable: true),
                    ReviewedAt = table.Column<string>(type: "TEXT", nullable: true),
                    ReviewerId = table.Column<string>(type: "TEXT", nullable: true),
                    ReviewNote = table.Column<string>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExecutionTurns", x => x.TurnId);
                    table.CheckConstraint("CK_ExecutionTurns_Interruption", "InterruptionReason IS NULL OR InterruptionReason BETWEEN 0 AND 10");
                    table.CheckConstraint("CK_ExecutionTurns_Mode", "PersistenceMode IN (0, 1, 2) AND (BaseMessageCount IS NULL OR BaseMessageCount >= 0) AND (PersistenceMode <> 2 OR (ConversationId IS NOT NULL AND BaseMessageCount IS NOT NULL))");
                    table.CheckConstraint("CK_ExecutionTurns_Status", "Status IN (0, 1, 2) AND ((Status = 2 AND CompletedAt IS NOT NULL) OR (Status <> 2 AND CompletedAt IS NULL))");
                    table.CheckConstraint("CK_ExecutionTurns_Versions", "Version >= 0 AND ReviewVersion >= 0 AND LatestSnapshotSequence >= 0 AND TranscriptPayloadVersion > 0 AND (ReviewedExecutionVersion IS NULL OR ReviewedExecutionVersion >= 0)");
                });

            migrationBuilder.CreateTable(
                name: "ToolExecutions",
                columns: table => new
                {
                    AttemptId = table.Column<Guid>(type: "TEXT", nullable: false),
                    TurnId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AttemptSequence = table.Column<long>(type: "INTEGER", nullable: false),
                    ModelRequestIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    MessageIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    ContentIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    CallOccurrenceIndex = table.Column<int>(type: "INTEGER", nullable: false),
                    CallId = table.Column<string>(type: "TEXT", nullable: true),
                    ToolName = table.Column<string>(type: "TEXT", nullable: false),
                    DispatchState = table.Column<int>(type: "INTEGER", nullable: false),
                    NotInvokedReason = table.Column<int>(type: "INTEGER", nullable: true),
                    CheckpointedAt = table.Column<string>(type: "TEXT", nullable: true),
                    InvocationStartedAt = table.Column<string>(type: "TEXT", nullable: true),
                    ObservedAt = table.Column<string>(type: "TEXT", nullable: true),
                    Observation = table.Column<int>(type: "INTEGER", nullable: true),
                    PayloadVersion = table.Column<int>(type: "INTEGER", nullable: false),
                    ArgumentsJson = table.Column<string>(type: "TEXT", nullable: true),
                    ResultJson = table.Column<string>(type: "TEXT", nullable: true),
                    ErrorJson = table.Column<string>(type: "TEXT", nullable: true),
                    CaptureErrorJson = table.Column<string>(type: "TEXT", nullable: true),
                    ResultCaptured = table.Column<bool>(type: "INTEGER", nullable: false, defaultValue: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ToolExecutions", x => x.AttemptId);
                    table.CheckConstraint("CK_ToolExecutions_Dispatch", "(DispatchState = 0 AND CheckpointedAt IS NOT NULL AND NotInvokedReason IS NULL AND (Observation IS NULL OR Observation IN (1, 2, 3))) OR (DispatchState = 1 AND NotInvokedReason IS NOT NULL AND NotInvokedReason BETWEEN 0 AND 2 AND Observation IS NOT NULL AND Observation = 0 AND ObservedAt IS NOT NULL AND InvocationStartedAt IS NULL AND (CheckpointedAt IS NULL OR NotInvokedReason = 1))");
                    table.CheckConstraint("CK_ToolExecutions_Error", "Observation IS NULL OR Observation NOT IN (2, 3) OR ErrorJson IS NOT NULL");
                    table.CheckConstraint("CK_ToolExecutions_Observation", "(Observation IS NULL AND ObservedAt IS NULL) OR (Observation IS NOT NULL AND Observation BETWEEN 0 AND 3 AND ObservedAt IS NOT NULL)");
                    table.CheckConstraint("CK_ToolExecutions_Position", "AttemptSequence >= 0 AND ModelRequestIndex >= 0 AND MessageIndex >= 0 AND ContentIndex >= 0 AND CallOccurrenceIndex >= 0 AND PayloadVersion > 0");
                    table.CheckConstraint("CK_ToolExecutions_Result", "Observation <> 1 OR ResultCaptured = 1 OR CaptureErrorJson IS NOT NULL");
                    table.CheckConstraint("CK_ToolExecutions_Start", "(Observation IS NULL AND InvocationStartedAt IS NULL) OR (Observation IS NOT NULL AND (Observation = 0 OR (Observation IN (1, 2, 3) AND InvocationStartedAt IS NOT NULL)))");
                    table.ForeignKey(
                        name: "FK_ToolExecutions_ExecutionTurns_TurnId",
                        column: x => x.TurnId,
                        principalTable: "ExecutionTurns",
                        principalColumn: "TurnId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTurns_ConversationId_UpdatedAt_TurnId",
                table: "ExecutionTurns",
                columns: new[] { "ConversationId", "UpdatedAt", "TurnId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTurns_OwnerId_UpdatedAt_TurnId",
                table: "ExecutionTurns",
                columns: new[] { "OwnerId", "UpdatedAt", "TurnId" });

            migrationBuilder.CreateIndex(
                name: "IX_ExecutionTurns_Status_UpdatedAt_TurnId",
                table: "ExecutionTurns",
                columns: new[] { "Status", "UpdatedAt", "TurnId" });

            migrationBuilder.CreateIndex(
                name: "IX_ToolExecutions_TurnId_AttemptSequence",
                table: "ToolExecutions",
                columns: new[] { "TurnId", "AttemptSequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ToolExecutions");

            migrationBuilder.DropTable(
                name: "ExecutionTurns");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddAiAccountingRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AiAccountingOperations",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ExchangeId = table.Column<long>(type: "bigint", nullable: false),
                    ConversationId = table.Column<long>(type: "bigint", nullable: false),
                    UserProfileId = table.Column<int>(type: "int", nullable: false),
                    WorkspaceId = table.Column<int>(type: "int", nullable: false),
                    WorkflowVersion = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    AttemptToken = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    LockedUntil = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValue: new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0))),
                    RecoveryAttempts = table.Column<int>(type: "int", nullable: false),
                    ReservationRequestJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    ReservationJson = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    CommitRequestJson = table.Column<string>(type: "nvarchar(max)", maxLength: 16000, nullable: false),
                    FailureCode = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AiAccountingOperations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_ExchangeId",
                table: "AiAccountingOperations",
                column: "ExchangeId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_Status_CompletedAt",
                table: "AiAccountingOperations",
                columns: new[] { "Status", "CompletedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_UserProfileId_Status",
                table: "AiAccountingOperations",
                columns: new[] { "UserProfileId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_AiAccountingOperations_WorkflowVersion_Status_NextAttemptAt_Id",
                table: "AiAccountingOperations",
                columns: new[] { "WorkflowVersion", "Status", "NextAttemptAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AiAccountingOperations");
        }
    }
}

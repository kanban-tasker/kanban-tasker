using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddScheduleProjections : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ScheduleProjectionBudgets",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    PendingCount = table.Column<int>(type: "integer", nullable: false),
                    OccurrenceCount = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleProjectionBudgets", x => x.Name);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleProjections",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserProfileId = table.Column<int>(type: "integer", nullable: false),
                    RequestKey = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    SourceVersion = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    QueryJson = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                    WorkflowVersion = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LockedBy = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    LockedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    LastTaskId = table.Column<int>(type: "integer", nullable: false),
                    ProcessedTaskCount = table.Column<int>(type: "integer", nullable: false),
                    ItemCount = table.Column<long>(type: "bigint", nullable: false),
                    ErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleProjections", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleProjections_UserProfiles_UserProfileId",
                        column: x => x.UserProfileId,
                        principalTable: "UserProfiles",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleProjectionOccurrences",
                columns: table => new
                {
                    ProjectionId = table.Column<Guid>(type: "uuid", nullable: false),
                    Ordinal = table.Column<long>(type: "bigint", nullable: false),
                    StartsAtTicks = table.Column<long>(type: "bigint", nullable: false),
                    PriorityRank = table.Column<int>(type: "integer", nullable: false),
                    WorkspaceName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    BoardName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Title = table.Column<string>(type: "character varying(240)", maxLength: 240, nullable: false),
                    PayloadJson = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleProjectionOccurrences", x => new { x.ProjectionId, x.Ordinal });
                    table.ForeignKey(
                        name: "FK_ScheduleProjectionOccurrences_ScheduleProjections_Projectio~",
                        column: x => x.ProjectionId,
                        principalTable: "ScheduleProjections",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.InsertData(
                table: "ScheduleProjectionBudgets",
                columns: new[] { "Name", "OccurrenceCount", "PendingCount" },
                values: new object[] { "calendar", 0L, 0 });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjectionOccurrences_Page",
                table: "ScheduleProjectionOccurrences",
                columns: new[] { "ProjectionId", "StartsAtTicks", "PriorityRank", "WorkspaceName", "BoardName", "Title", "Ordinal" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjections_ExpiresAt",
                table: "ScheduleProjections",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjections_Status_LockedUntil_CreatedAt",
                table: "ScheduleProjections",
                columns: new[] { "Status", "LockedUntil", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleProjections_UserProfileId_RequestKey",
                table: "ScheduleProjections",
                columns: new[] { "UserProfileId", "RequestKey" },
                unique: true);

            foreach (var statement in KanbanTasker.DataAccess.Queries.ScheduleProjectionBudgetTriggersV1.Create(ActiveProvider))
                migrationBuilder.Sql(statement);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            foreach (var statement in KanbanTasker.DataAccess.Queries.ScheduleProjectionBudgetTriggersV1.Drop(ActiveProvider))
                migrationBuilder.Sql(statement);

            migrationBuilder.DropTable(
                name: "ScheduleProjectionBudgets");

            migrationBuilder.DropTable(
                name: "ScheduleProjectionOccurrences");

            migrationBuilder.DropTable(
                name: "ScheduleProjections");
        }
    }
}

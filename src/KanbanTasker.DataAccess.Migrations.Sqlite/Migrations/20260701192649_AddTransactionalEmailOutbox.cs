using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionalEmailOutbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "TransactionalEmailOutboxMessages",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Template = table.Column<string>(type: "TEXT", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "TEXT", maxLength: 40, nullable: false),
                    RecipientEmail = table.Column<string>(type: "TEXT", maxLength: 320, nullable: false),
                    RecipientDisplayName = table.Column<string>(type: "TEXT", maxLength: 220, nullable: false),
                    Subject = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    BodyText = table.Column<string>(type: "TEXT", maxLength: 12000, nullable: false),
                    BodyHtml = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    UserProfileId = table.Column<int>(type: "INTEGER", nullable: true),
                    CorrelationId = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    MetadataJson = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    AttemptCount = table.Column<int>(type: "INTEGER", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "TEXT", nullable: false),
                    LockedUntil = table.Column<DateTime>(type: "TEXT", nullable: true),
                    LockedBy = table.Column<string>(type: "TEXT", maxLength: 128, nullable: false),
                    LastErrorCode = table.Column<string>(type: "TEXT", maxLength: 120, nullable: false),
                    LastErrorMessage = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true),
                    FailedAt = table.Column<DateTimeOffset>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TransactionalEmailOutboxMessages", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TransactionalEmailOutboxMessages_LockedUntil",
                table: "TransactionalEmailOutboxMessages",
                column: "LockedUntil");

            migrationBuilder.CreateIndex(
                name: "IX_TransactionalEmailOutboxMessages_Status_NextAttemptAt",
                table: "TransactionalEmailOutboxMessages",
                columns: new[] { "Status", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TransactionalEmailOutboxMessages_Template_CorrelationId",
                table: "TransactionalEmailOutboxMessages",
                columns: new[] { "Template", "CorrelationId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TransactionalEmailOutboxMessages_Template_RecipientEmail_CreatedAt",
                table: "TransactionalEmailOutboxMessages",
                columns: new[] { "Template", "RecipientEmail", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_TransactionalEmailOutboxMessages_UserProfileId",
                table: "TransactionalEmailOutboxMessages",
                column: "UserProfileId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TransactionalEmailOutboxMessages");
        }
    }
}

using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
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
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Template = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    Status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    RecipientEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    RecipientDisplayName = table.Column<string>(type: "character varying(220)", maxLength: 220, nullable: false),
                    Subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    BodyText = table.Column<string>(type: "character varying(12000)", maxLength: 12000, nullable: false),
                    BodyHtml = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                    UserProfileId = table.Column<int>(type: "integer", nullable: true),
                    CorrelationId = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    MetadataJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    AttemptCount = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    LockedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LockedBy = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    LastErrorCode = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    LastErrorMessage = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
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
                name: "IX_TransactionalEmailOutboxMessages_Template_RecipientEmail~",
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

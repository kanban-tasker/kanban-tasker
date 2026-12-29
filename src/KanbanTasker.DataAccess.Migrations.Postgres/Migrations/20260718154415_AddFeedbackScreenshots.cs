using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedbackScreenshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ClientSubmissionId",
                table: "UserFeedback",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAt",
                table: "UserFeedback",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmissionHash",
                table: "UserFeedback",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmissionState",
                table: "UserFeedback",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "completed");

            migrationBuilder.CreateTable(
                name: "UserFeedbackAttachments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FeedbackId = table.Column<long>(type: "bigint", nullable: false),
                    ClientAttachmentId = table.Column<Guid>(type: "uuid", nullable: false),
                    DisplayOrder = table.Column<int>(type: "integer", nullable: false),
                    FileName = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                    BlobName = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    ContentType = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "integer", nullable: false),
                    Height = table.Column<int>(type: "integer", nullable: false),
                    Sha256 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    UploadState = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    UploadExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RetentionExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ExpiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserFeedbackAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserFeedbackAttachments_UserFeedback_FeedbackId",
                        column: x => x.FeedbackId,
                        principalTable: "UserFeedback",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedback_UserProfileId_ClientSubmissionId",
                table: "UserFeedback",
                columns: new[] { "UserProfileId", "ClientSubmissionId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedbackAttachments_FeedbackId_ClientAttachmentId",
                table: "UserFeedbackAttachments",
                columns: new[] { "FeedbackId", "ClientAttachmentId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedbackAttachments_UploadState_RetentionExpiresAt",
                table: "UserFeedbackAttachments",
                columns: new[] { "UploadState", "RetentionExpiresAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedbackAttachments_UploadState_UploadExpiresAt",
                table: "UserFeedbackAttachments",
                columns: new[] { "UploadState", "UploadExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "UserFeedbackAttachments");

            migrationBuilder.DropIndex(
                name: "IX_UserFeedback_UserProfileId_ClientSubmissionId",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "ClientSubmissionId",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "CompletedAt",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "SubmissionHash",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "SubmissionState",
                table: "UserFeedback");
        }
    }
}

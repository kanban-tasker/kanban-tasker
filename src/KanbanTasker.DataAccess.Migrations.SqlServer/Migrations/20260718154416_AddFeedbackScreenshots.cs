using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.SqlServer.Migrations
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
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CompletedAt",
                table: "UserFeedback",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SubmissionHash",
                table: "UserFeedback",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SubmissionState",
                table: "UserFeedback",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "completed");

            migrationBuilder.CreateTable(
                name: "UserFeedbackAttachments",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    FeedbackId = table.Column<long>(type: "bigint", nullable: false),
                    ClientAttachmentId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DisplayOrder = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    BlobName = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(120)", maxLength: 120, nullable: false),
                    SizeBytes = table.Column<long>(type: "bigint", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: false),
                    Height = table.Column<int>(type: "int", nullable: false),
                    Sha256 = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    UploadState = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    UploadExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RetentionExpiresAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ExpiredAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true)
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
                unique: true,
                filter: "[ClientSubmissionId] IS NOT NULL");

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

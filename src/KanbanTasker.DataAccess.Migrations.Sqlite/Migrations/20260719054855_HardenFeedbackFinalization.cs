using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class HardenFeedbackFinalization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "StagedBlobName",
                table: "UserFeedbackAttachments",
                type: "TEXT",
                maxLength: 1024,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "FinalizationStartedAt",
                table: "UserFeedback",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FinalizationToken",
                table: "UserFeedback",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "StagedBlobName",
                table: "UserFeedbackAttachments");

            migrationBuilder.DropColumn(
                name: "FinalizationStartedAt",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "FinalizationToken",
                table: "UserFeedback");
        }
    }
}

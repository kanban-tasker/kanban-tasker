using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AdminFeedbackTriage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "DuplicateOfId",
                table: "UserFeedback",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GithubIssueUrl",
                table: "UserFeedback",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Priority",
                table: "UserFeedback",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "normal");

            migrationBuilder.AddColumn<string>(
                name: "ResolutionNote",
                table: "UserFeedback",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "TriageRevision",
                table: "UserFeedback",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TriageUpdatedAt",
                table: "UserFeedback",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TriageUpdatedBy",
                table: "UserFeedback",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedback_DuplicateOfId",
                table: "UserFeedback",
                column: "DuplicateOfId");

            migrationBuilder.CreateIndex(
                name: "IX_UserFeedback_Priority_Id",
                table: "UserFeedback",
                columns: new[] { "Priority", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserFeedback_DuplicateOfId",
                table: "UserFeedback");

            migrationBuilder.DropIndex(
                name: "IX_UserFeedback_Priority_Id",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "DuplicateOfId",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "GithubIssueUrl",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "Priority",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "ResolutionNote",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "TriageRevision",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "TriageUpdatedAt",
                table: "UserFeedback");

            migrationBuilder.DropColumn(
                name: "TriageUpdatedBy",
                table: "UserFeedback");
        }
    }
}

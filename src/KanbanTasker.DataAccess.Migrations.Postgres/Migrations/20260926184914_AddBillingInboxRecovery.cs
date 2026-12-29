using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddBillingInboxRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AttemptCount",
                table: "BillingProductEventInbox",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "LockedBy",
                table: "BillingProductEventInbox",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockedUntil",
                table: "BillingProductEventInbox",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextAttemptAt",
                table: "BillingProductEventInbox",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1970, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "RequestHash",
                table: "BillingProductEventInbox",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<int>(
                name: "WorkflowVersion",
                table: "BillingProductEventInbox",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_BillingProductEventInbox_Status_NextAttemptAt_Id",
                table: "BillingProductEventInbox",
                columns: new[] { "Status", "NextAttemptAt", "Id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_BillingProductEventInbox_Status_NextAttemptAt_Id",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "AttemptCount",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "LockedBy",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "LockedUntil",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "NextAttemptAt",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "RequestHash",
                table: "BillingProductEventInbox");

            migrationBuilder.DropColumn(
                name: "WorkflowVersion",
                table: "BillingProductEventInbox");
        }
    }
}

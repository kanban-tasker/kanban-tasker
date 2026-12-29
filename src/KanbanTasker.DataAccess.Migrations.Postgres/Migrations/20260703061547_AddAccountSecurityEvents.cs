using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountSecurityEvents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountSecurityEvents",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserProfileId = table.Column<int>(type: "integer", nullable: false),
                    EventType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Result = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    Provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    ProviderEmail = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    ProviderEmailVerified = table.Column<bool>(type: "boolean", nullable: false),
                    UserIdentityId = table.Column<int>(type: "integer", nullable: true),
                    OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ClientKind = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    DeviceName = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    IpAddressHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    UserAgentHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    CorrelationId = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    MetadataJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountSecurityEvents", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_CorrelationId",
                table: "AccountSecurityEvents",
                column: "CorrelationId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_EventType_Result_OccurredAt",
                table: "AccountSecurityEvents",
                columns: new[] { "EventType", "Result", "OccurredAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_UserIdentityId",
                table: "AccountSecurityEvents",
                column: "UserIdentityId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_UserProfileId",
                table: "AccountSecurityEvents",
                column: "UserProfileId");

            migrationBuilder.CreateIndex(
                name: "IX_AccountSecurityEvents_UserProfileId_OccurredAt",
                table: "AccountSecurityEvents",
                columns: new[] { "UserProfileId", "OccurredAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AccountSecurityEvents");
        }
    }
}

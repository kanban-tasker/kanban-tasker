using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Mcp
{
    /// <inheritdoc />
    public partial class InitialMcpModule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "mcp");

            migrationBuilder.CreateTable(
                name: "OpenIddictApplications",
                schema: "mcp",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    ApplicationType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ClientId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ClientSecret = table.Column<string>(type: "text", nullable: true),
                    ClientType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ConcurrencyToken = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ConsentType = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    DisplayName = table.Column<string>(type: "text", nullable: true),
                    DisplayNames = table.Column<string>(type: "text", nullable: true),
                    JsonWebKeySet = table.Column<string>(type: "text", nullable: true),
                    Permissions = table.Column<string>(type: "text", nullable: true),
                    PostLogoutRedirectUris = table.Column<string>(type: "text", nullable: true),
                    Properties = table.Column<string>(type: "text", nullable: true),
                    RedirectUris = table.Column<string>(type: "text", nullable: true),
                    Requirements = table.Column<string>(type: "text", nullable: true),
                    Settings = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenIddictApplications", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OpenIddictScopes",
                schema: "mcp",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    ConcurrencyToken = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Description = table.Column<string>(type: "text", nullable: true),
                    Descriptions = table.Column<string>(type: "text", nullable: true),
                    DisplayName = table.Column<string>(type: "text", nullable: true),
                    DisplayNames = table.Column<string>(type: "text", nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Properties = table.Column<string>(type: "text", nullable: true),
                    Resources = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenIddictScopes", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OperationReceipts",
                schema: "mcp",
                columns: table => new
                {
                    UserProfileId = table.Column<int>(type: "integer", nullable: false),
                    AuthorizationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false),
                    Operation = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    OperationKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<byte[]>(type: "bytea", maxLength: 32, nullable: false),
                    TaskId = table.Column<int>(type: "integer", nullable: true),
                    TaskVersion = table.Column<long>(type: "bigint", nullable: true),
                    CommittedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ResultExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    MarkerExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OperationReceipts", x => new { x.UserProfileId, x.AuthorizationId, x.WorkspaceId, x.Operation, x.OperationKey });
                });

            migrationBuilder.CreateTable(
                name: "TaskRevisions",
                schema: "mcp",
                columns: table => new
                {
                    TaskId = table.Column<int>(type: "integer", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TaskRevisions", x => x.TaskId);
                });

            migrationBuilder.CreateTable(
                name: "OpenIddictAuthorizations",
                schema: "mcp",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    ApplicationId = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyToken = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Properties = table.Column<string>(type: "text", nullable: true),
                    Scopes = table.Column<string>(type: "text", nullable: true),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Subject = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenIddictAuthorizations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpenIddictAuthorizations_OpenIddictApplications_Application~",
                        column: x => x.ApplicationId,
                        principalSchema: "mcp",
                        principalTable: "OpenIddictApplications",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "Grants",
                schema: "mcp",
                columns: table => new
                {
                    AuthorizationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    UserProfileId = table.Column<int>(type: "integer", nullable: false),
                    ClientId = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: false),
                    Resource = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Scopes = table.Column<string[]>(type: "text[]", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AbsoluteExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    InactivityExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RevokedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RecoveryEpoch = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Grants", x => x.AuthorizationId);
                    table.ForeignKey(
                        name: "FK_Grants_OpenIddictAuthorizations_AuthorizationId",
                        column: x => x.AuthorizationId,
                        principalSchema: "mcp",
                        principalTable: "OpenIddictAuthorizations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "OpenIddictTokens",
                schema: "mcp",
                columns: table => new
                {
                    Id = table.Column<string>(type: "text", nullable: false),
                    ApplicationId = table.Column<string>(type: "text", nullable: true),
                    AuthorizationId = table.Column<string>(type: "text", nullable: true),
                    ConcurrencyToken = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ExpirationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    Payload = table.Column<string>(type: "text", nullable: true),
                    Properties = table.Column<string>(type: "text", nullable: true),
                    RedemptionDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    ReferenceId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    Subject = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    Type = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OpenIddictTokens", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OpenIddictTokens_OpenIddictApplications_ApplicationId",
                        column: x => x.ApplicationId,
                        principalSchema: "mcp",
                        principalTable: "OpenIddictApplications",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OpenIddictTokens_OpenIddictAuthorizations_AuthorizationId",
                        column: x => x.AuthorizationId,
                        principalSchema: "mcp",
                        principalTable: "OpenIddictAuthorizations",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateTable(
                name: "GrantWorkspaces",
                schema: "mcp",
                columns: table => new
                {
                    AuthorizationId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WorkspaceId = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GrantWorkspaces", x => new { x.AuthorizationId, x.WorkspaceId });
                    table.ForeignKey(
                        name: "FK_GrantWorkspaces_Grants_AuthorizationId",
                        column: x => x.AuthorizationId,
                        principalSchema: "mcp",
                        principalTable: "Grants",
                        principalColumn: "AuthorizationId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Grants_AbsoluteExpiresAt",
                schema: "mcp",
                table: "Grants",
                column: "AbsoluteExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_Grants_UserProfileId_RevokedAt",
                schema: "mcp",
                table: "Grants",
                columns: new[] { "UserProfileId", "RevokedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictApplications_ClientId",
                schema: "mcp",
                table: "OpenIddictApplications",
                column: "ClientId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictAuthorizations_ApplicationId_Status_Subject_Type",
                schema: "mcp",
                table: "OpenIddictAuthorizations",
                columns: new[] { "ApplicationId", "Status", "Subject", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictScopes_Name",
                schema: "mcp",
                table: "OpenIddictScopes",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictTokens_ApplicationId_Status_Subject_Type",
                schema: "mcp",
                table: "OpenIddictTokens",
                columns: new[] { "ApplicationId", "Status", "Subject", "Type" });

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictTokens_AuthorizationId",
                schema: "mcp",
                table: "OpenIddictTokens",
                column: "AuthorizationId");

            migrationBuilder.CreateIndex(
                name: "IX_OpenIddictTokens_ReferenceId",
                schema: "mcp",
                table: "OpenIddictTokens",
                column: "ReferenceId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OperationReceipts_MarkerExpiresAt",
                schema: "mcp",
                table: "OperationReceipts",
                column: "MarkerExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_OperationReceipts_ResultExpiresAt",
                schema: "mcp",
                table: "OperationReceipts",
                column: "ResultExpiresAt");
            // Lock writers while backfilling, so no committed task can miss its first revision.
            // Cross-context foreign keys are intentionally owned by this optional migration.
            migrationBuilder.Sql("""
                LOCK TABLE public."Tasks" IN SHARE ROW EXCLUSIVE MODE;

                CREATE SEQUENCE mcp."TaskRevisionSequence" AS bigint NO CYCLE;

                INSERT INTO mcp."TaskRevisions" ("TaskId", "Version")
                SELECT "Id", nextval('mcp."TaskRevisionSequence"'::regclass)
                FROM public."Tasks";

                ALTER TABLE mcp."TaskRevisions"
                    ADD CONSTRAINT "FK_McpTaskRevisions_Tasks"
                    FOREIGN KEY ("TaskId") REFERENCES public."Tasks" ("Id") ON DELETE CASCADE;

                ALTER TABLE mcp."Grants"
                    ADD CONSTRAINT "FK_McpGrants_UserProfiles"
                    FOREIGN KEY ("UserProfileId") REFERENCES public."UserProfiles" ("Id") ON DELETE CASCADE;

                ALTER TABLE mcp."GrantWorkspaces"
                    ADD CONSTRAINT "FK_McpGrantWorkspaces_Workspaces"
                    FOREIGN KEY ("WorkspaceId") REFERENCES public."Workspaces" ("Id") ON DELETE CASCADE;

                CREATE FUNCTION mcp.advance_task_revision() RETURNS trigger
                LANGUAGE plpgsql
                SECURITY INVOKER
                SET search_path = pg_catalog
                AS $function$
                BEGIN
                    INSERT INTO mcp."TaskRevisions" ("TaskId", "Version")
                    VALUES (NEW."Id", nextval('mcp."TaskRevisionSequence"'::regclass))
                    ON CONFLICT ("TaskId") DO UPDATE SET "Version" = EXCLUDED."Version";
                    RETURN NEW;
                END;
                $function$;

                CREATE TRIGGER mcp_task_revision
                AFTER INSERT OR UPDATE ON public."Tasks"
                FOR EACH ROW EXECUTE FUNCTION mcp.advance_task_revision();

                REVOKE ALL ON FUNCTION mcp.advance_task_revision() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER mcp_task_revision ON public."Tasks";
                DROP FUNCTION mcp.advance_task_revision();
                DROP SEQUENCE mcp."TaskRevisionSequence";
                """);

            migrationBuilder.DropTable(
                name: "GrantWorkspaces",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "OpenIddictScopes",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "OpenIddictTokens",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "OperationReceipts",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "TaskRevisions",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "Grants",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "OpenIddictAuthorizations",
                schema: "mcp");

            migrationBuilder.DropTable(
                name: "OpenIddictApplications",
                schema: "mcp");
        }
    }
}

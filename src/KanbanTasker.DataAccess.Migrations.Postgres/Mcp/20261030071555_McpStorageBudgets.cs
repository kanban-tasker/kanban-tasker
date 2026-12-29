using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace KanbanTasker.DataAccess.Migrations.Postgres.Mcp
{
    /// <inheritdoc />
    public partial class McpStorageBudgets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StorageBudgets",
                schema: "mcp",
                columns: table => new
                {
                    Name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Used = table.Column<long>(type: "bigint", nullable: false),
                    Maximum = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageBudgets", x => x.Name);
                    table.CheckConstraint("CK_McpStorageBudget_Maximum", "\"Maximum\" >= 0");
                    table.CheckConstraint("CK_McpStorageBudget_Used", "\"Used\" >= 0");
                });

            // Counters and data change in the same transaction. AFTER ROW excludes
            // attempted INSERTs that became ON CONFLICT DO NOTHING. Normal Tasks and
            // their revisions are deliberately outside these module storage budgets.
            migrationBuilder.Sql("""
                LOCK TABLE mcp."OpenIddictTokens", mcp."OperationReceipts" IN SHARE ROW EXCLUSIVE MODE;

                INSERT INTO mcp."StorageBudgets" ("Name", "Used", "Maximum")
                VALUES ('tokens', (SELECT count(*) FROM mcp."OpenIddictTokens"), 200000),
                       ('receipts', (SELECT count(*) FROM mcp."OperationReceipts"), 250000);

                CREATE FUNCTION mcp.track_storage_budget() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog AS $function$
                BEGIN
                    IF TG_OP = 'INSERT' THEN
                        UPDATE mcp."StorageBudgets" SET "Used" = "Used" + 1
                        WHERE "Name" = TG_ARGV[0] AND "Used" < "Maximum";
                    ELSE
                        UPDATE mcp."StorageBudgets" SET "Used" = "Used" - 1
                        WHERE "Name" = TG_ARGV[0] AND "Used" > 0;
                    END IF;

                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'Module storage capacity is unavailable.'
                            USING ERRCODE = 'P0001', CONSTRAINT = 'mcp_storage_capacity';
                    END IF;

                    RETURN NULL;
                END;
                $function$;

                CREATE TRIGGER mcp_token_storage_budget
                    AFTER INSERT OR DELETE ON mcp."OpenIddictTokens"
                    FOR EACH ROW EXECUTE FUNCTION mcp.track_storage_budget('tokens');
                CREATE TRIGGER mcp_receipt_storage_budget
                    AFTER INSERT OR DELETE ON mcp."OperationReceipts"
                    FOR EACH ROW EXECUTE FUNCTION mcp.track_storage_budget('receipts');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER mcp_token_storage_budget ON mcp."OpenIddictTokens";
                DROP TRIGGER mcp_receipt_storage_budget ON mcp."OperationReceipts";
                DROP FUNCTION mcp.track_storage_budget();
                """);

            migrationBuilder.DropTable(
                name: "StorageBudgets",
                schema: "mcp");
        }
    }
}

namespace KanbanTasker.DataAccess.Queries;

/// <summary>Immutable additive protocol. Deleted root scopes retain only their numeric ID and counter.</summary>
public static class CollectionRevisionTombstonesV3
{
    public static IReadOnlyList<string> Install(string provider) => provider.Contains("Npgsql", StringComparison.Ordinal)
        ? Postgres() : provider.Contains("SqlServer", StringComparison.Ordinal) ? SqlServer() : Sqlite();

    private static string[] Postgres() =>
    [
        """
        CREATE OR REPLACE FUNCTION "KanbanPagingV2_UserProfiles_INSERT"() RETURNS trigger LANGUAGE plpgsql AS $paging$
        BEGIN
          INSERT INTO "CollectionRevisions" ("Scope", "Revision")
          SELECT 'account:' || CAST(r."Id" AS text), 0 FROM new_rows r WHERE TRUE
          ON CONFLICT ("Scope") DO UPDATE SET "Revision" = "CollectionRevisions"."Revision" + 1;
          RETURN NULL;
        END; $paging$;
        """,
        """
        CREATE OR REPLACE FUNCTION "KanbanPagingV2_UserProfiles_DELETE"() RETURNS trigger LANGUAGE plpgsql AS $paging$
        BEGIN
          UPDATE "CollectionRevisions" SET "Revision" = "Revision" + 1
          WHERE "Scope" IN (SELECT 'account:' || CAST(r."Id" AS text) FROM old_rows r);
          RETURN NULL;
        END; $paging$;
        """,
        """
        CREATE OR REPLACE FUNCTION "KanbanPagingV2_Workspaces_DELETE"() RETURNS trigger LANGUAGE plpgsql AS $paging$
        BEGIN
          UPDATE "CollectionRevisions" SET "Revision" = "Revision" + 1 WHERE "Scope" IN (
            SELECT 'workspace:' || CAST(r."Id" AS text) FROM old_rows r
            UNION SELECT 'account:' || CAST(m."UserProfileId" AS text) FROM "WorkspaceMembers" m
              WHERE m."WorkspaceId" IN (SELECT "Id" FROM old_rows));
          RETURN NULL;
        END; $paging$;
        """
    ];

    private static string[] Sqlite() =>
    [
        "DROP TRIGGER IF EXISTS \"KanbanPagingV1_UserProfiles_INSERT\";",
        """
        CREATE TRIGGER "KanbanPagingV1_UserProfiles_INSERT" AFTER INSERT ON "UserProfiles" BEGIN
          UPDATE "CollectionRevisions" SET "Revision" = "Revision" + 1
            WHERE "Scope" = 'account:' || CAST(NEW."Id" AS TEXT);
          INSERT INTO "CollectionRevisions" ("Scope", "Revision") VALUES ('account:' || CAST(NEW."Id" AS TEXT), 0)
            ON CONFLICT ("Scope") DO NOTHING;
        END;
        """,
        "DROP TRIGGER IF EXISTS \"KanbanPagingV1_UserProfiles_DELETE\";",
        """
        CREATE TRIGGER "KanbanPagingV1_UserProfiles_DELETE" AFTER DELETE ON "UserProfiles" BEGIN
          UPDATE "CollectionRevisions" SET "Revision" = "Revision" + 1
            WHERE "Scope" = 'account:' || CAST(OLD."Id" AS TEXT);
        END;
        """,
        "DROP TRIGGER IF EXISTS \"KanbanPagingV1_Workspaces_DELETE\";",
        """
        CREATE TRIGGER "KanbanPagingV1_Workspaces_DELETE" AFTER DELETE ON "Workspaces" BEGIN
          UPDATE "CollectionRevisions" SET "Revision" = "Revision" + 1 WHERE "Scope" IN (
            SELECT 'workspace:' || CAST(OLD."Id" AS TEXT)
            UNION SELECT 'account:' || CAST(m."UserProfileId" AS TEXT) FROM "WorkspaceMembers" m
              WHERE m."WorkspaceId" = OLD."Id");
        END;
        """
    ];

    private static string[] SqlServer() =>
    [
        """
        CREATE OR ALTER TRIGGER [KanbanPagingV1_UserProfiles] ON [UserProfiles] AFTER INSERT, DELETE AS
        BEGIN
          SET NOCOUNT ON;
          UPDATE revision SET [Revision] = revision.[Revision] + 1 FROM [CollectionRevisions] revision
            WHERE revision.[Scope] IN (SELECT CONCAT('account:', CAST(r.[Id] AS varchar(20)))
              FROM (SELECT [Id] FROM inserted UNION SELECT [Id] FROM deleted) r);
          INSERT INTO [CollectionRevisions] ([Scope], [Revision])
            SELECT CONCAT('account:', CAST(i.[Id] AS varchar(20))), 0 FROM inserted i
            WHERE NOT EXISTS (SELECT 1 FROM [CollectionRevisions] revision WITH (UPDLOCK, HOLDLOCK)
              WHERE revision.[Scope] = CONCAT('account:', CAST(i.[Id] AS varchar(20))));
        END;
        """,
        """
        CREATE OR ALTER TRIGGER [KanbanPagingV1_Workspaces] ON [Workspaces] AFTER INSERT, UPDATE, DELETE AS
        BEGIN
          SET NOCOUNT ON;
          INSERT INTO [CollectionRevisions] ([Scope], [Revision])
            SELECT CONCAT('workspace:', CAST(i.[Id] AS varchar(20))), 0 FROM inserted i
            WHERE NOT EXISTS (SELECT 1 FROM [CollectionRevisions] revision WITH (UPDLOCK, HOLDLOCK)
              WHERE revision.[Scope] = CONCAT('workspace:', CAST(i.[Id] AS varchar(20))));
          UPDATE revision SET [Revision] = revision.[Revision] + 1 FROM [CollectionRevisions] revision
            WHERE revision.[Scope] IN (
              SELECT CONCAT('workspace:', CAST(r.[Id] AS varchar(20))) FROM
                (SELECT [Id] FROM inserted UNION SELECT [Id] FROM deleted) r
              UNION SELECT CONCAT('account:', CAST(m.[UserProfileId] AS varchar(20))) FROM [WorkspaceMembers] m
                WHERE m.[WorkspaceId] IN (SELECT [Id] FROM inserted UNION SELECT [Id] FROM deleted));
        END;
        """
    ];
}

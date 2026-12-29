# Kanban Tasker API and Windows compatibility

## Evaluation target

Use .NET 10 for the API and tests. Building the desktop client requires Windows, the Windows SDK and Windows App SDK tooling. The local Compose example uses Linux containers, PostgreSQL 18, and a disposable identity provider.

Test against the API and client revisions selected for the same installation. Record the revision of each component and the migration state before an upgrade. Test new versions first with a disposable copy of the installation. This candidate has no long-term support schedule.

## Upgrade checks

Back up the database, attachment objects, protection keys and operator settings together before an upgrade. Use the matching database and application snapshot when a schema change prevents rollback. A workspace export alone cannot restore an installation.

Try an existing workspace and a new account. Verify one default workspace on repeated sign-in, rename a task, add a step and verify the attachment bytes after reopening. Check one timed and one all-day task across Today and Calendar. For access changes test owner, ordinary member and removed member. Exercise both enabled and disabled Billing. Export one active and one archived workspace and open the files offline. Verify Local mode on Windows without a server.

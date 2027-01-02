# Kanban Tasker API and Windows compatibility

## Evaluation target

Use .NET 10 for the API and tests. Building the desktop client requires Windows, the Windows SDK and Windows App SDK tooling. The local Compose example uses Linux containers, PostgreSQL 18, and a disposable identity provider.

Test against the API and client revisions selected for the same installation. Record the revision of each component and the migration state before an upgrade. Test new versions first with a disposable copy of the installation. This candidate has no long-term support schedule.

## Upgrade checks

Back up the database, attachment objects, protection keys and operator settings together before an upgrade. Use the matching database and application snapshot when a schema change prevents rollback. A workspace export alone cannot restore an installation.

Try an existing workspace and a new account. Verify one default workspace on repeated sign-in, rename a task, add a step and verify the attachment bytes after reopening. Check one timed and one all-day task across Today and Calendar. For access changes test owner, ordinary member and removed member. Exercise both enabled and disabled Billing. Export one active and one archived workspace and open the files offline. Verify Local mode on Windows without a server.

## Compatibility checks for v0.1.0

From a full clone of this repository, open the exact source used for these checks in a new sibling directory. Run in Bash with an unused destination.

```sh
git fetch --no-tags origin refs/tags/v0.1.0 &&
  test "$(git rev-parse 'FETCH_HEAD^{commit}')" = "bd7d03bd8b5c51b99870763128dfc1d9ce04d8aa" &&
  git worktree add --detach ../kanban-tasker-v0.1.0 bd7d03bd8b5c51b99870763128dfc1d9ce04d8aa
```

When moving from an earlier build, preserve the Windows package identity and local database. Start the API against an isolated copy with matching data protection keys and attachment storage before trying an upgrade. The React pairing below used the independent profile with Billing disabled.

| Component | Counterpart | What was verified |
| --- | --- | --- |
| API 2.1.54 | [React 0.2.40](https://github.com/kanban-tasker/kanban-tasker-web/tree/v0.1.0), PostgreSQL 18, Keycloak 26.5.5 | A local SelfHosted installation accepted the owner and a separate member, rejected a disallowed account, preserved sign-in after reload and denied the member access to the owner's attachment. Billing was off. |
| API 2.1.54 | Local disk, Azurite 3.36.0, SeaweedFS 4.45 | After transfers between providers and a return to disk, all eight objects matched their original hashes. Restoring to fresh volumes on the same host preserved attachments, screenshots, a workspace ZIP and the data protection keys. |
| API 2.1.54 | Local identity and mail fixtures | 41 independent installation and direct provider tests passed. A capture mailbox verified feedback delivery and screenshot links. Blank and malformed recipients prevented startup when email was enabled. |
| Windows 2.0.10.0 | API 2.1.54 | Version recorded for this release. The browser rehearsal did not exercise a signed Windows build. |

The storage rehearsal used a separate transfer client. Changing providers in configuration alone does not move data. Test your provider registrations, signed clients and any Billing connection separately.

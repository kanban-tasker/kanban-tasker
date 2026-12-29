# Contributing to Kanban Tasker API and Windows

Start with the [local setup](README.md). Work from the current development revision and keep the change focused. For a fix, include a regression test that fails on the previous behavior. For a UI change, include a fictional example and check keyboard access and text scaling.

## Local checks

Use .NET 10 for the API and tests. Building the desktop client requires Windows, the Windows SDK and Windows App SDK tooling. The local Compose example uses Linux containers, PostgreSQL 18, and a disposable identity provider.

```sh
dotnet test KanbanTasker.slnx -c Release -m:1
dotnet build src/KanbanTasker.WinUI -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=false -p:AppxPackageSigningEnabled=false
```

Try an existing workspace and a new account. Verify one default workspace on repeated sign-in, rename a task, add a step and verify the attachment bytes after reopening. Check one timed and one all-day task across Today and Calendar. For access changes test owner, ordinary member and removed member. Exercise both enabled and disabled Billing. Export one active and one archived workspace and open the files offline. Verify Local mode on Windows without a server.

## Sending a change

Explain the behavior before and after the change and list which checks ran. Call out any required configuration, migration or rollback steps. Keep local settings, provider registrations, store files and real user data out of the diff. List the source and redistribution terms of new dependencies and assets. Use the [private process](SECURITY.md) for sensitive reports.

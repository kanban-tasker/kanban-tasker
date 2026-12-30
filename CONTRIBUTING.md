# Contributing to Kanban Tasker API and Windows

The [official icons and logos](ARTWORK.md) have their own terms. Keep this notice with copies of the artwork. Use a distinct name and artwork for an independent release or hosted service.

Start with the [local setup](README.md). Work from the current development revision and keep the change focused. For a fix, include a regression test that fails on the previous behavior. For a UI change, include a fictional example and check keyboard access and text scaling.

## Keep your installation out of the pull request

Follow [one-time setup and pre-push checks](docs/build-profiles.md#one-time-setup). Use a separate, unconfigured checkout to review contributions. Do not send operator configuration, local overrides, Store association files or signing material upstream, even when contributing from your own fork.

## Local checks

Use .NET 10 for the API and tests. Building the desktop client requires Windows, the Windows SDK and Windows App SDK tooling. The local Compose example uses Linux containers, PostgreSQL 18, and a disposable identity provider.

```sh
dotnet test KanbanTasker.slnx -c Release -m:1
dotnet build src/KanbanTasker.WinUI -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=false -p:AppxPackageSigningEnabled=false
```

Try an existing workspace and a new account. Verify one default workspace on repeated sign-in, rename a task, add a step and verify the attachment bytes after reopening. Check one timed and one all-day task across Today and Calendar. For access changes test owner, ordinary member and removed member. Exercise both enabled and disabled Billing. Export one active and one archived workspace and open the files offline. Verify Local mode on Windows without a server.

## Contribution rights

Submit only material you can offer under the [MIT license](LICENSE.txt). It covers the project's original code, neutral icons and sample screenshots. Hosted branding and third-party assets have separate terms. For borrowed material, record the source, author, terms and modifications in the change, preserve notices and check that redistribution is permitted. Keep official store identities and signing materials out of independent releases.

## Check Windows release output

After the Release build above, run `pwsh -File tools/Test-WindowsRelease.ps1`. For a final check, extract the unsigned MSIX to a temporary directory and supply its root with `-OutputDirectory`. The check compares the three notice files with their sources and scans first-party DLLs, executables and symbols for common build path markers. Keep loose build directories, package recipes and debugging symbols private. Package recipes contain full paths by design. Inspect the final package separately for configuration or signing material.

## Sending a change

Explain the behavior before and after the change and list which checks ran. Call out any required configuration, migration or rollback steps. Keep local settings, provider registrations, store files and real user data out of the diff. List the source and redistribution terms of new dependencies and assets. Use the [private process](SECURITY.md) for sensitive reports.

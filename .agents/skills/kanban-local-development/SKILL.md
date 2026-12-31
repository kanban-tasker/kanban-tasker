---
name: kanban-local-development
description: Build, test or debug the .NET API and WinUI, including API-only startup, first sign-in, and Windows Local and Cloud behavior.
---

# Test Kanban Tasker locally

Run commands from the checkout root. Start with the [project map](../../../docs/architecture.md) and follow existing tests in the affected project. Use a dedicated shell without credentials or settings from another installation.

## Choose the smallest useful check

Use the .NET 10 SDK selected by [global.json](../../../global.json). For server changes, run the relevant suite and add a focused test that reproduces the failure.

```powershell
dotnet test src/KanbanTasker.Api.Tests -c Release
dotnet test src/KanbanTasker.Mcp.Tests -c Release
```

On Windows, run the full solution tests for shared changes. Build WinUI separately for desktop changes. Use the Windows SDK and Windows App SDK tooling.

```powershell
dotnet test KanbanTasker.slnx -c Release -m:1
dotnet build src/KanbanTasker.WinUI -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=false -p:AppxPackageSigningEnabled=false
```

The unsigned build checks compilation only. For interaction tests follow the [Windows guide](../../../docs/windows.md) in an isolated test profile. Check the package identity before registration. Create a local task and step, close the app fully and reopen it offline. Verify both persist and remain editable. For Cloud, repeat against the local API, reload the workspace and check access after switching accounts. Keep the original installation and SQLite files intact.

## Check the local API

For a full independent stack or optional Compose services, use [self-hosting](../kanban-self-hosting/SKILL.md). For agent permissions and revocation, use [MCP testing](../kanban-mcp-testing/SKILL.md).

Choose either Compose or the [host debugger](../../../docs/development.md). They share ports and use different settings. For Compose, use PowerShell 7.4+, Docker Compose v2 and Linux containers. Check the project name in [compose.yaml](../../../compose.yaml) and inspect `docker compose ls` before starting. Another checkout may own the same project or ports.

In a fresh, isolated checkout, generate credentials once. Reuse existing settings only for the same installation. For API-only testing without a React checkout set `$env:BOARDS_WEB_DIR = '.'` in this shell and target only `api`.

```powershell
./tools/New-LocalSandbox.ps1 -Compose
docker compose up -d --build api
docker compose ps
```

- Wait for `/health/ready` to return 200. For a startup change, run the first native sign-in probe from [CI](../../../.github/workflows/ci.yml) immediately. Expect 302 with a valid challenge and state, then 400 with both missing. Retrying the first probe can hide a discovery race.
- For migration changes, use the explicit migration overlay from CI on a separate disposable database. Run the migrator twice, check startup, then verify an upgrade preserves existing rows.
- For browser checks, use a shell pointing at the actual React checkout and the [container quick start](../../../README.md#container-quick-start). Save and reload a board as the example owner. In a separate browser profile confirm the member cannot see that private board and the denied account cannot sign in. Keep the generated realm file private.

## Finish

Stop only what this run started. Use `docker compose down` for your own isolated stack with the same project and override files. Preserve named volumes and generated settings together. For a host debugger session stop the API first, then stop only its test containers. Report the commands run, first sign-in result, persistence checks and any untested paths.

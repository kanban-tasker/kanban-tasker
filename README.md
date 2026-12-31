# Kanban Tasker

Organize tasks on boards, plan work in Today and Calendar, and keep steps, lists and attachments with each task. This repository contains the **Windows desktop app**, the **ASP.NET Core API** and the shared .NET libraries. Windows can store work on one PC. For shared workspaces and cross-device access, run the API and connect a browser or native client.

[Choose a build and configuration](docs/build-profiles.md) · [Project map](docs/architecture.md) · [Windows](docs/windows.md) · [Local demo](#container-quick-start) · [Hosting](docs/hosting.md) · [Configuration](docs/configuration.md)

![Alpine Journal in the Windows app, with 21 tasks across five columns from Ideas to Published](docs/images/boards.png)

[Plan a journal issue on Windows (31 s, silent MP4)](docs/demos/windows-editorial-board.mp4) · Check off a step on the Alpine Journal board, move a story into Ready and review deadlines in Calendar and Today. The demo uses local SQLite storage.

The examples use fictional data in dark mode. Both light and dark modes are supported.

| I want to… | Start here |
| --- | --- |
| Use Windows offline | [Build and run WinUI](docs/windows.md). Local mode uses SQLite. No server or subscription is required. |
| Try a shared board in a browser | [Container quick start](#container-quick-start). Bring the React checkout and a Linux container runtime. |
| Connect an AI agent | [Use MCP](#connect-an-agent-with-mcp) · [Set up a self-hosted server](docs/mcp-setup.md) |
| Verify a new checkout across clients | [First-run checks](docs/first-run.md) for a Windows-only install, a shared API and an optional test catalog. |
| Change the API or a library | [Build, test and debug](docs/development.md) · [Architecture and project map](docs/architecture.md) |
| Run my own installation | [Installation profiles and sign-in](docs/installation-profiles.md) · [Deployment and storage](docs/hosting.md) · [Configuration reference](docs/configuration.md) |
| Connect a payment service | [Independent Billing](docs/independent-billing.md). The default demo runs without it. |
| Upgrade or recover data | [Compatibility checks](COMPATIBILITY.md) · [Backup and restore](docs/recovery.md) |

## Start from a clean clone

~~~sh
git clone https://github.com/kanban-tasker/kanban-tasker.git
cd kanban-tasker
~~~

Choose one path. Run commands from this directory.

- **Windows desktop** — Open [KanbanTasker.WinUI.csproj](src/KanbanTasker.WinUI/KanbanTasker.WinUI.csproj) in Visual Studio, select x64 and follow [Build and launch](docs/windows.md#build-and-launch). Choose Local for an on-device SQLite database. The desktop app builds separately from the server solution.
- **.NET development** — With the .NET 10 SDK, run `dotnet test KanbanTasker.slnx -c Release -m:1` to build and run the five test suites. See [the project map](docs/architecture.md) to find the code and tests for a feature.
- **Running API** — A fresh checkout contains no installation-specific server settings. Start the [browser example](#container-quick-start), use [Compose without React](docs/development.md#choose-a-development-loop) or [run the API in a debugger](docs/development.md#run-the-api-from-source). Each path explains how to generate its own local configuration before first launch.

## Container quick start

This local example runs the API, PostgreSQL 18, a disposable Keycloak realm for sign-in, and the React app. It stores files in a Docker volume. You need PowerShell 7.4+, the Docker Compose plugin with Linux containers, and two compatible source checkouts. No Azure account, payment service or external identity registration is required.

1. Clone [the React client](https://github.com/kanban-tasker/kanban-tasker-web-react) beside this checkout. The default layout is `kanban-tasker/` and `kanban-tasker-web-react/` in the same parent directory. For another layout, set `$env:BOARDS_WEB_DIR` to the absolute React checkout path. Use a private directory and keep ports 51470–51472 available. Run `docker compose ls` first. If another checkout owns the `boards-sandbox` project, choose a separate project name and free the ports before starting.
2. In a fresh API checkout, run the following from the repository root. The first command creates random passwords, session keys and a local settings file in the ignored `.community/compose` directory. Run it **once**. Keep these files private.

   ~~~powershell
   ./tools/New-LocalSandbox.ps1 -Compose
   docker compose up --build -d
   docker compose ps
   ~~~

3. When [API readiness](http://127.0.0.1:51470/health/ready) returns HTTP 200, open [the web app](http://127.0.0.1:51472). Choose **Continue with single sign-on**. The page under `127.0.0.1:51471/realms/boards` is the local demo identity provider. Open `.community/compose/realm.json` locally and find the `owner` entry in `users`. Its password is the `value` in that user's `credentials` list. Keep the host spelling `127.0.0.1` throughout.
4. Create a board, save a task and reload the page. Try `member` in a second browser profile. That account should have its own workspace and should not see the first user's private board. The `denied` login should be refused by the API.

Stop with `docker compose down`. Resume with `docker compose up -d`. Retain the volumes **and** generated settings together. The demo identity service imports its example accounts when recreated. Do not expose this stack to the internet or use it for data you cannot replace.

If Docker reports that all predefined address pools have been fully subnetted, keep the generated credentials and [choose an unused subnet](docs/development.md#docker-network-addresses).

The [default stack](compose.yaml) needs only the API and React checkouts. For the optional Admin site, [configure its sign-in](docs/development.md#optional-admin-site) and run `docker compose --profile admin up --build -d`. The default command leaves Admin off.

See [Compose options and migration](docs/development.md#optional-compose-examples) for direct provider login, a disposable Billing catalog, blob storage or explicit migrations. The [development guide](docs/development.md) also covers the API without React and debugging outside Docker.

## Choose what to run

~~~mermaid
flowchart LR
  Windows[Windows app] -->|Local| SQLite[(SQLite on this PC)]
  Windows -->|Cloud| API[Kanban API]
  Clients[Web and mobile clients] --> API
  Admin[Optional Admin site] --> API
  API --> SignIn[Identity provider]
  API --> DB[(Application database)]
  API --> Storage[Attachments and exports]
  API -. Optional .-> Billing[Billing service]
  Billing --> Ledger[(Separate Billing database)]
~~~

**SelfHosted** supports independent sign-in, workspaces, and operator-defined limits with no subscription service. **SelfHostedWithBilling** adds the operator's own catalog and entitlement checks. Both can use a generic OpenID Connect provider or direct Microsoft, Google and Apple registrations. **Managed** is for the separately operated hosted service. It requires its own deployment settings. All three profiles use the same API code.

Choose the identity provider, storage, data protection keys and database before creating permanent accounts. Changing an origin or connection string does not move identities or files. Follow the [deployment checklist](docs/hosting.md) for a persistent installation.

## Connect an agent with MCP

The API includes an optional [Model Context Protocol (MCP) server](docs/mcp.md). Give an agent read access to a test workspace, then ask it to list boards, find a task or summarize the work left in a column. You choose which workspaces the agent can see. Write permissions cover creating tasks, editing or completing them, and moving them. Editing and completion share one permission.

1. Ask your operator for the approved OAuth client ID and the server URL, such as `https://api.example.org/mcp`. If you run the API, [configure PostgreSQL, OAuth and a read-only client](docs/mcp-setup.md) first.
2. Add a Streamable HTTP server in your agent, sign in through the browser and approve only the workspace you want to share.
3. [Test the connection and revoke access](docs/mcp.md#verify-access-and-disconnect). The Windows app's Local mode keeps its SQLite data on your PC, outside the MCP server.

## Local settings and forks

Start with [one-time configuration](docs/build-profiles.md#one-time-setup). A personal installation does not need a publisher checkout. Keep local URLs, tenant settings and credentials outside tracked files, including in your fork. [Check your changes before opening a pull request](docs/build-profiles.md#before-you-push).

## Forks and branding

Local builds include the official Kanban Tasker icons. You can clone, fork, test and contribute with them in place. Before distributing your own app or offering your own service, choose a distinct name and replace the official artwork. The [artwork terms](ARTWORK.md) list the files to replace. You may describe your project as “based on Kanban Tasker.”

For a Windows release, use your own package identity, signing certificate and callback scheme. For a hosted API, identify the operator and publish your own support and privacy links.

The [MIT license](LICENSE.txt) covers original code and neutral sample artwork. Keep its copyright and license notices. The official icons and logos have separate terms.

## Contribute

See [Contributing](CONTRIBUTING.md) for the review process, [Releases](docs/releases.md) for versioning, [Support](SUPPORT.md) for troubleshooting reports and [Security](SECURITY.md) for private reporting. Keep account data, tokens, generated credentials and private logs out of issues.

[Changes](CHANGELOG.md) · [License](LICENSE.txt) · [Third-party notices](THIRD_PARTY_NOTICES.md) · [Dependency licenses](THIRD_PARTY_LICENSES.txt)

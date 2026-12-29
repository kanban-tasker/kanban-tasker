# Kanban Tasker

Organize tasks on boards, plan work in Today and Calendar, and keep steps, lists and attachments with each task. This repository contains the **Windows desktop app**, the **ASP.NET Core API** and the shared .NET libraries. Windows can store work on one PC. For shared workspaces and cross-device access, run the API and connect a browser or native client.

| I want to… | Start here |
| --- | --- |
| Use Windows offline | [Build and run WinUI](docs/windows.md). Local mode uses SQLite. No server or subscription is required. |
| Try a shared board in a browser | [Container quick start](#container-quick-start). Bring the React checkout and a Linux container runtime. |
| Change the API or a library | [Build, test and debug](docs/development.md) · [Architecture and project map](docs/architecture.md) |
| Run my own installation | [Installation profiles and sign-in](docs/installation-profiles.md) · [Deployment and storage](docs/hosting.md) · [Configuration reference](docs/configuration.md) |
| Connect a payment service | [Independent Billing](docs/independent-billing.md). The default demo runs without it. |
| Upgrade or recover data | [Compatibility checks](COMPATIBILITY.md) · [Backup and restore](docs/recovery.md) |

## Container quick start

This local example runs the API, PostgreSQL 18, a disposable Keycloak realm for sign-in, and the React app. It stores files in a Docker volume. You need PowerShell 7.4+, Docker Compose v2 with Linux containers, and two compatible source checkouts. No Azure account, payment service or external identity registration is required.

1. Put `kanban-tasker` and `kanban-tasker-web-react` side by side. For another layout, set `$env:BOARDS_WEB_DIR` to the absolute React checkout path. Use a private directory and keep ports 51470–51472 available.
2. In a fresh API checkout, run the following from the repository root. The first command creates random passwords, session keys and a local settings file in the ignored `.community/compose` directory. Run it **once**. Keep these files private.

   ~~~powershell
   ./tools/New-LocalSandbox.ps1 -Compose
   docker compose up --build -d
   docker compose ps
   ~~~

3. When [API readiness](http://127.0.0.1:51470/health/ready) returns HTTP 200, open [the web app](http://127.0.0.1:51472). Choose single sign-on. The page under `127.0.0.1:51471/realms/boards` is the local demo identity provider. Use `owner` and its generated password from `.community/compose/realm.json`. Keep the host spelling `127.0.0.1` throughout.
4. Create a board, save a task and reload the page. Try `member` in a second browser profile. That account should have its own workspace and should not see the first user's private board. The `denied` login should be refused by the API.

Stop with `docker compose down`. Resume with `docker compose up -d`. Retain the volumes **and** generated settings together. The demo identity service imports its example accounts when recreated. Do not expose this stack to the internet or use it for data you cannot replace.

For the API without React, a local debugger, optional Admin, alternative storage or startup failures, see the [development guide](docs/development.md).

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

## Forks and branding

You can fork the repository, build locally and contribute without renaming anything. If you distribute your own app or offer a separate service, please use a distinct name and logo. You can say “based on Kanban Tasker” without presenting your version as official.

For a Windows release, use your own package identity, signing certificate and callback scheme. For a hosted API, identify the operator and publish your own support and privacy links.

The [MIT license](LICENSE.txt) covers the original code and neutral sample artwork. Keep the copyright and license notices. The official Kanban Tasker name and logo are separate from the sample artwork. This guidance does not add conditions to the MIT license.

## Contribute

See [Contributing](CONTRIBUTING.md) for the review process, [Support](SUPPORT.md) for troubleshooting reports and [Security](SECURITY.md) for private reporting. Keep account data, tokens, generated credentials and private logs out of issues.

[Changes](CHANGELOG.md) · [License](LICENSE.txt) · [Third-party notices](THIRD_PARTY_NOTICES.md) · [Dependency licenses](THIRD_PARTY_LICENSES.txt)

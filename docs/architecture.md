# Architecture and project map

[KanbanTasker.slnx](../KanbanTasker.slnx) is the only solution. It includes 19 projects, five of which contain tests. The two Windows-specific projects build together through the desktop project. A successful solution build alone does not produce the WinUI app.

## Follow a change through the system

- **Windows starts offline.** The [local database initializer](../src/KanbanTasker.DataAccess/KanbanDatabaseInitializer.cs) applies SQLite migrations, creates the default workspace if missing and seeds sample tasks when there are no boards. The [independent settings scope](../src/KanbanTasker.WinUI/Configuration/IndependentSettingsScope.cs) keeps connection-specific state separate from these local records.
- **An operator starts the API.** [InstallProfile](../src/KanbanTasker.Api/Hosting/InstallProfile.cs) validates the selected profile and its dependencies. Check the [load order](configuration.md#load-order-and-notation) before changing a default or adding a new option.
- **A user edits a task.** The [view models](../src/KanbanTasker.Presentation/ViewModels) coordinate client state. Windows can use its local SQLite store or call the server through [Api.Client](../src/KanbanTasker.Api.Client). For a remote request, the [API controllers](../src/KanbanTasker.Api/Controllers) and application services enforce identity, workspace membership and access before [repositories](../src/KanbanTasker.DataAccess/Repositories) persist changes. Check both Local and Cloud when changing desktop behavior.
- **A client starts.** The [API host](../src/KanbanTasker.Api/Program.cs) composes authentication, database access, feature policy, storage and workers. Clients obtain the server's access decision before workspace discovery. A successful identity exchange alone establishes neither a paid subscription nor membership.
- **A user attaches a file.** Metadata and permissions live in the application database. The payload lives in the [selected storage backend](../src/KanbanTasker.Api/Attachments). Local disk and S3 use API-mediated transfers. Blob can use direct short-lived grants. Exports use the same storage boundary. Back up both stores together.
- **A plan changes.** A connected server uses a separate Billing service for authoritative access. The [Billing gateway](../src/KanbanTasker.Api/Billing) handles reads and checkout. [Product events](../src/KanbanTasker.Api/BillingEvents) have a separate authenticated entry point. In the disconnected profile, server feature and capacity settings apply without a payment service.
- **The schema changes.** Update the model and the matching migration projects. Exercise a fresh database and an upgrade. [Explicit migration](hosting.md#runtime-and-migrations) separates schema changes from serving traffic.

## Projects in the solution

All names below have the `KanbanTasker.` prefix. Links open the project file, which lists dependencies and target frameworks.

| Project | Responsibility |
| --- | --- |
| [Api](../src/KanbanTasker.Api/KanbanTasker.Api.csproj) | ASP.NET Core executable, request pipeline, authentication, storage adapters, provider integration, scheduled work and health endpoints. |
| [Api.Client](../src/KanbanTasker.Api.Client/KanbanTasker.Api.Client.csproj) | Typed .NET client for account, workspace, board, task, list, Billing and other HTTP operations. |
| [Application](../src/KanbanTasker.Application/KanbanTasker.Application.csproj) | Use cases, access checks, agenda logic, paging, notifications and application service contracts. |
| [Shared](../src/KanbanTasker.Shared/KanbanTasker.Shared.csproj) | DTOs, models, enums and common service contracts. Changes here can affect existing clients. |
| [DataAccess](../src/KanbanTasker.DataAccess/KanbanTasker.DataAccess.csproj) | EF Core contexts, entity mapping, query and repository implementations, shared state and legacy import support. |
| [DataAccess.Migrations.Postgres](../src/KanbanTasker.DataAccess.Migrations.Postgres/KanbanTasker.DataAccess.Migrations.Postgres.csproj) | PostgreSQL design-time factories, application migrations and the separate MCP migration history. |
| [DataAccess.Migrations.Sqlite](../src/KanbanTasker.DataAccess.Migrations.Sqlite/KanbanTasker.DataAccess.Migrations.Sqlite.csproj) | SQLite factory and migration history, including the desktop's local database path. |
| [DataAccess.Migrations.SqlServer](../src/KanbanTasker.DataAccess.Migrations.SqlServer/KanbanTasker.DataAccess.Migrations.SqlServer.csproj) | SQL Server factory and provider-specific migration history. |
| [Mcp](../src/KanbanTasker.Mcp/KanbanTasker.Mcp.csproj) | Model Context Protocol tool contracts, registration, mapping and authorization. The API hosts the optional endpoint. |
| [AI.Abstractions](../src/KanbanTasker.AI.Abstractions/KanbanTasker.AI.Abstractions.csproj) | Provider-independent AI contracts. |
| [AI.OpenAI](../src/KanbanTasker.AI.OpenAI/KanbanTasker.AI.OpenAI.csproj) | OpenAI adapter and model settings. |
| [Diagnostics](../src/KanbanTasker.Diagnostics/KanbanTasker.Diagnostics.csproj) | Shared diagnostics and handling of sensitive diagnostic data. |
| [Presentation](../src/KanbanTasker.Presentation/KanbanTasker.Presentation.csproj) | View models, client models, paging and presentation services independent of the WinUI shell. |
| [Services](../src/KanbanTasker.Services/KanbanTasker.Services.csproj) | Desktop workflows including launch, local-to-Cloud migration, OneDrive and Microsoft To Do. |

### Tests

| Project | Start here for |
| --- | --- |
| [Api.Tests](../src/KanbanTasker.Api.Tests/KanbanTasker.Api.Tests.csproj) | Host composition, HTTP contracts, sessions, storage, paging and workspace access |
| [Application.Tests](../src/KanbanTasker.Application.Tests/KanbanTasker.Application.Tests.csproj) | Business rules, persistence, Today, Billing and notifications |
| [Diagnostics.Tests](../src/KanbanTasker.Diagnostics.Tests/KanbanTasker.Diagnostics.Tests.csproj) | Diagnostics behavior and data handling |
| [Mcp.Tests](../src/KanbanTasker.Mcp.Tests/KanbanTasker.Mcp.Tests.csproj) | MCP tool behavior and authorization |
| [Presentation.Tests](../src/KanbanTasker.Presentation.Tests/KanbanTasker.Presentation.Tests.csproj) | Client state, view models, navigation, paging, authentication and Billing UX |

### Windows projects outside the solution

| Project | Responsibility |
| --- | --- |
| [WinUI](../src/KanbanTasker.WinUI/KanbanTasker.WinUI.csproj) | Windows executable, XAML, assets, package identity, startup and platform composition. Build this project directly. |
| [Services.WinUI](../src/KanbanTasker.Services.WinUI/KanbanTasker.Services.WinUI.csproj) | Windows-specific navigation, notifications, settings, logging and system integration. Built as a reference. |

## Repository boundaries

The React client, Admin site, Android app, Apple apps and optional Billing server have separate source trees. This checkout contains the API, .NET client and Windows implementation. The [Compose definition](../compose.yaml) builds the browser from a sibling checkout. The [API container](../community/Dockerfile) builds without the other clients. [CI](../.github/workflows/ci.yml) verifies source and local examples. Hosting credentials, operator catalogs and app distribution are separate responsibilities.

[Build and run](development.md) · [Windows](windows.md) · [Deployment](hosting.md)

# Configuration reference

[Choose a build and configuration](build-profiles.md) · [One-time setup](build-profiles.md#one-time-setup) · [Check a contribution](build-profiles.md#before-you-push)

| What you are configuring | Where to look |
| --- | --- |
| Server startup, identity, storage, feature gates, host variables and tooling | This page |
| Every field bound through API option classes, nested sections and rate limits | [API options by section](options.md) |
| Packaged Windows defaults and the per-user JSON override | [Windows settings](windows.md#settings-reference) |
| External identity registration and callback URLs | [Sign-in](installation-profiles.md#choosing-a-login-service) |
| Product events and checkout | [Independent Billing](independent-billing.md) |

## Which file am I changing?

The API needs an explicit installation profile and its own credentials. A new clone has no preconfigured server. Choose the row that matches how you launch the process.

| Process | Source of settings | First step |
| --- | --- | --- |
| Independent Windows app | [Packaged defaults](../src/KanbanTasker.WinUI/Configuration/appsettings.json), then `%LOCALAPPDATA%\KanbanTaskerCommunity\appsettings.Local.json` for supported overrides | No override needed to use SQLite. For Cloud, configure your [server and sign-in](windows.md#connect-to-your-own-server). |
| API in Docker Compose | `.community/compose/appsettings.Local.json` mounted in the API container | [Generate the sandbox](../README.md#container-quick-start) once with `-Compose`. The optional [Billing overlay](development.md#optional-billing-demo) mounts `.community/compose/connected.json` instead. |
| API under a local debugger | `src/KanbanTasker.Api/appsettings.Local.json` in Development | [Generate the host settings](development.md#run-the-api-from-source) without `-Compose`. Container service names are unavailable to a host process. |
| API on your server | Runtime configuration and your secret store | Start with the [hosting example](hosting.md#example-settings) and review the [option defaults](options.md). |

Restart the affected process after a change. Keep generated files and credentials outside Git. Changing a Windows override has no effect on the server.

## Load order and notation

The [entry point](../src/KanbanTasker.Api/Program.cs) uses ASP.NET Core's standard configuration sources. In **Development**, [InstallProfile](../src/KanbanTasker.Api/Hosting/InstallProfile.cs) appends `appsettings.Local.json` from the API content root, then the API project's User Secrets, then environment variables. These later sources take precedence, even over earlier command-line values. The ignored local file in a source checkout is `src/KanbanTasker.Api/appsettings.Local.json`. The Compose example mounts its own file in the container. Do not depend on either override outside Development.

Use double underscores for nested environment variables. For example, `Cors__AllowedOrigins__0` is the first element of `Cors.AllowedOrigins`. In JSON, use actual objects and arrays. Replace `<Environment>` with the ASP.NET environment name. Indexed settings can merge with lower-priority entries, so inspect effective allowlists carefully. Restart after changes.

User Secrets live under your OS user profile and are shared by checkouts with the same `UserSecretsId`. They are plaintext development storage. Keep runtime secrets out of source, native apps, images, logs and shell history. Inject sensitive settings from your deployment's secret store. The API does not translate arbitrary `*_FILE` variables into settings.

## Required choices

These settings are read directly or affect the meaning of the [option defaults](options.md). A dash indicates no safe general value. Choose origins without paths, credentials or trailing slashes.

| Environment variable | Default or expected value | When it matters |
| --- | --- | --- |
| `Installation__Profile` | Required | `SelfHosted`, `SelfHostedWithBilling` or `Managed`. Use exact spelling. |
| `Billing__Enabled` | Explicit boolean | False for SelfHosted, true for both connected modes. |
| `Hosting__Mode` | Active outside Production | In Production explicitly choose `Active` to serve and run enabled jobs or `Passive` for a standby. Only active Auto hosts migrate. |
| `Runtime__DeploymentId` | Shared deployment key or `single` | Nonsecret name, 1–64 letters, digits, underscores or hyphens. Keep it stable across participants. |
| `Installation__ApiOrigin` | OIDC API origin when applicable | Public origin used by the API for disk/S3 transfers. Supply explicitly for direct sign-in. |
| `Cors__AllowedOrigins__0` | Empty list | Exact browser origins, one per index, including any separately authorized Admin client. |
| `Https__RedirectToHttps` | false | Opt into HTTPS redirect during Development. Outside Development HTTPS redirection is enabled by the host. |
| `Database__Provider` | Sqlite | `Sqlite`, `Postgres` (also `PostgreSQL`), or `SqlServer`. The sandbox sets Postgres. |
| `ConnectionStrings__Postgres` | — | PostgreSQL connection string. With the alternate provider spelling, `ConnectionStrings__PostgreSQL` is checked first. MCP and shared PostgreSQL paths use the canonical Postgres key. |
| `ConnectionStrings__SQLite` | — | SQLite database path and options for single-instance use. |
| `ConnectionStrings__SqlServer` | — | SQL Server connection string when selected. |
| `Database__MigrationsAssembly` | Selected provider project | Override only when shipping a compatible migration assembly. |
| `Database__EnsureCreated` | false | Disposable schema creation only. Keep false for migrations and upgrades. |
| `Features__AttachmentsEnabled` | true | Requires persistent storage. False prevents new task uploads in both self-hosted profiles, even on paid plans, and disables independent feedback screenshots. Keep the storage provider configured to serve existing files. |
| `Features__AiEnabled` | false | Requires `OpenAI__ApiKey`. See [Operator-funded Kora](#operator-funded-kora). |
| `Features__McpEnabled` | false | Independent permission to enable MCP. Also configure `Mcp__Enabled`, OAuth and its storage. |
| `Limits__MaxWorkspaces` | 0 | Active owned workspaces. Zero is unlimited in the independent no-Billing policy. |
| `Limits__MaxAttachmentSizeMB` | 0 in SelfHosted, 100 in SelfHostedWithBilling | Whole decimal MB per task attachment. SelfHostedWithBilling accepts 1–1000. Replaces `Attachments__MaxFileSizeBytes` in both self-hosted profiles. |
| `Limits__StorageQuotaGB` | 0 in SelfHosted, 25 in SelfHostedWithBilling | Whole decimal GB per account. With Billing, an explicit setting caps the plan's allowance. When omitted, the plan controls the account quota and 25 GB sets the default shared limit. Replaces `Attachments__AccountQuotaBytes` in both self-hosted profiles. |
| `Limits__InstallationAttachmentBytes` | 0 in SelfHosted, storage quota × 1,000,000,000 in SelfHostedWithBilling | Whole bytes shared across accounts. Replaces `Attachments__InstallationQuotaBytes` in both self-hosted profiles. |

In `SelfHosted`, omit any of these three settings or set it to zero for no application quota at that level. Each positive value applies independently. For example, `Limits__InstallationAttachmentBytes=50000000000` limits all active and pending task files to a combined 50 GB without imposing a separate per-account or per-file quota. Older generated settings explicitly set 100 MB and 25 GB. Remove those keys to adopt the new defaults. Set all three limits explicitly to keep a previous shared ceiling.

In `SelfHostedWithBilling`, the account must have both `attachments.enabled=true` and a positive integer `attachments.storage_bytes`. Missing, zero, negative or malformed allowances prevent new uploads. Existing files remain readable with workspace access. Import preflight checks the current batch against the account and shared limits. Each new upload checks again before reserving space because another account can use the remaining capacity in the meantime.

`SelfHostedWithBilling` requires positive values for all three limits and retains its existing defaults. `Managed` uses its own storage configuration and Billing policy. Check [transport constraints](hosting.md#attachments-and-exports) before accepting large files.

For replicas, read [runtime and migrations](hosting.md#runtime-and-migrations) before changing any `Runtime`, `DataProtection` or `SharedState` field. Billing-disabled servers still enforce membership, storage limits and configured feature switches.

## Operator-funded Kora

The `SelfHosted` profile can use Kora without connecting to Billing. Model usage is charged to the operator's provider account. Limit the accounts allowed to sign in, review [request limits](options.md#request-limits) and set spending controls with the provider. Never put a provider key in a client build, browser settings, a checked-in file or the example Compose environment.

Use `Installation__Profile=SelfHosted` and `Billing__Enabled=false`. Set `Features__AiEnabled=true` and provide `OpenAI__ApiKey` to the **API process** through your deployment's secret store. Startup rejects an enabled feature with a missing key. Set `OpenAI__Model` to a Responses API model available to that operator and choose `OpenAI__MaxOutputTokens`. The settings for running Kora locally inside the Windows app are separate.

Choose who verifies the location of people using Kora. Check [OpenAI's current supported countries and territories](https://help.openai.com/en/articles/7947663-chatgpt-and-openai-api-supported-countries-and-territories) before offering access. OpenAI may suspend accounts that provide access outside supported locations.

| `AiRegion__Mode` | Supported profiles | How location restrictions are enforced |
| --- | --- | --- |
| `GeoIP` (default) | All | The API uses trusted ingress and a local country database. Recommended for a public server. |
| `Disabled` | `SelfHosted`, `SelfHostedWithBilling` | The operator handles access restrictions outside Kanban. No location settings required. |
| `SingleCountry` | `SelfHosted` | A private site restricts physical access and the API checks the site's configured country against its allowlist. |

If Kora is off, leave the region settings unset. Independent installations already skip the database updater when AI is disabled.

### Delegate regional access to the operator

If you run an independent server with Kora enabled and manage provider access yourself, set this one API environment variable and restart the server.

```dotenv
AiRegion__Mode=Disabled
```

Remove any `AiRegion__CountryCode`, database path, Blob URI, age limit or verified ingress setting first. With this mode the API does no IP lookup, country allowlist check, or database download. The availability endpoint reports `operator-managed-v1`. An available result means Kanban imposes no regional restriction. The provider can still refuse requests.

Use your own server key. As the provider account holder, you are responsible for restricting access to supported locations, including when users connect remotely. See [OpenAI's Services Agreement](https://openai.com/policies/services-agreement/) for end-user and geographic restrictions. Sign-in, workspace permissions, rate limits and any configured Billing plan and credit checks still apply. The official `Managed` profile refuses to start in this mode.

### GeoIP by default

1. Mount a licensed, current GeoLite2-Country or GeoIP2-Country MMDB file at `AiRegion__DatabasePath` inside the API host. Keep it updated. The reader accepts files up to 64 MiB and uses the build time in the file. `AiRegion__MaximumDatabaseAgeDays` accepts 1 through 7. The optional [Azure Blob sync](../src/KanbanTasker.Api/Ai/Region/CountryDatabaseSyncService.cs) needs a writable destination, an authorized identity and a private HTTPS blob URL without a query string. Leave `AiRegion__StorageBlobUri` unset when maintaining the file yourself.
2. Verify that the API sees the real public client address and ignores forged forwarding headers. Behind a reverse proxy, configure only your [trusted proxy networks](options.md#reverseproxy) and the correct hop limit. Set `AiRegion__IngressVerified=true` after verifying the ingress. Unverified ingress, a private or loopback address, an unsupported country, and missing or stale data can block new requests.

### Private installation in one country without GeoIP

Use `SingleCountry` only if you can restrict the **entire API** to people physically present in one supported country, for example on a private workplace network without remote access. You are responsible for enforcing that restriction, including for the anonymous availability endpoint. An email allowlist or the server's location alone cannot establish where a person is. For public or multi-country access, prefer GeoIP.

This example assumes the private installation and its users are confined to the United States.

```dotenv
AiRegion__Mode=SingleCountry
AiRegion__CountryCode=US
```

Use the actual uppercase ISO 3166-1 alpha-2 code. Remove the database path, Blob URI, database age and ingress verification settings. The API skips database loading, updates and IP lookups. Every request uses the configured country and the same [reviewed allowlist](../src/KanbanTasker.Application/Ai/Region/AiRegionalPolicy.cs). The API cannot detect travel or a change in network exposure. Disable this mode before opening access to other locations.

Startup rejects unsupported or missing codes, conflicting GeoIP settings, and use outside AI-enabled `SelfHosted` with Billing disabled. To restore GeoIP, remove both settings, configure the database and verify ingress as above.

### Verify operator-funded access

Restart the API. With an authorized user, check `GET /api/v1/billing/overview` for `billingEnabled=false`, `status.subscriptionStatus=disabled` and the `workspace_access` and `ai_assistant` flags. `GET /api/v1/ai/availability` checks regional availability separately. In single-country mode, also verify that requests from outside the private location cannot reach the API. Test a short prompt from a permitted location. A successful exchange should appear in history without a credit charge. A repeated message ID should reuse the same response.

Unmetered clients skip usage estimates and credit balances. The API keeps normal workspace authorization, feature and geographic checks, rate limits, and durable retry records. Requests for a credit quote or usage summary return HTTP 400. On `SelfHostedWithBilling` the operator must also configure Billing and grant AI access to the plan. `Managed` keeps its existing Billing policy.

## Authentication

| Key | Default or requirement |
| --- | --- |
| `Authentication__Mode` | `Oidc` for independent installations. Select `Providers` to enable one or more direct sign-in methods. |
| `Authentication__AllowLocalDevAuth` | Leave false. Valid installation profiles reject this shortcut. |
| `Authentication__EnvironmentAccess__Mode` | Set `EmailAllowlist` on independent installations. |
| `Authentication__EnvironmentAccess__AllowedEmails__0` | First permitted verified email. Add one per index. |
| `Authentication__KanbanTokens__SigningKey` | Dedicated random server secret, at least 32 characters. |
| `Authentication__BrowserSessions__CsrfSigningKey` | Different random secret, at least 32 characters. |
| `Authentication__Oidc__Authority` | Exact trusted issuer with discovery. Omit for direct providers. |
| `Authentication__Oidc__ClientId` | API's OIDC client registration. |
| `Authentication__Oidc__ClientSecret` | Confidential clients only. Keep on the server. |
| `Authentication__Oidc__ApiOrigin` | Public API origin. Register its `/signin-oidc` callback. |
| `Authentication__Oidc__WebOrigin` | Browser return origin, also required in CORS. |
| `Authentication__Microsoft__Enabled` | Explicit direct sign-in switch. Admin registration alone does not enable it. |
| `AzureAd__Instance` | Microsoft authority base, normally `https://login.microsoftonline.com/`. |
| `AzureAd__TenantId` | Tenant ID or supported account audience for the API registration. |
| `AzureAd__ClientId` | API application ID for Microsoft token validation. |
| `AzureAd__ClientSecret` | Private credential for confidential client operations when required. |
| `AzureAd__Audience` | Optional explicit resource audience. Match the delegated client registration. |
| `Authentication__TokenCache__Provider` | Memory, Redis or Postgres. Multi requires distributed caching. Match Postgres shared state when selected. |
| `Authentication__TokenCache__RedisConnectionString` | Legacy Redis connection. Do not combine with the Postgres identity profile or a second token cache. |
| `Authentication__TokenCache__RedisInstanceName` | Legacy Redis key prefix, defaults to `KanbanTaskerCommunity:`. |

The [identity options](options.md#identity-and-sessions) detail cookies, Google, Apple, Microsoft To Do and operator access. The [registration guide](installation-profiles.md) describes the actual user flows.

## Additional storage and integration inputs

| Key | Default or requirement |
| --- | --- |
| `Attachments__Root` | Absolute private path for LocalFileSystem or S3Compatible. Preserve the directory even with remote objects. |
| `Attachments__S3__Endpoint` | HTTPS origin. Development permits loopback HTTP. |
| `Attachments__S3__Region` | Signing region supplied by the storage operator. |
| `Attachments__S3__Bucket` | Existing private bucket. |
| `Attachments__S3__Prefix` | Object prefix, defaults to `community`. Keep stable. |
| `Attachments__S3__AccessKey`, `Attachments__S3__SecretKey` | Dedicated server credentials for the selected bucket and prefix. |
| `Attachments__S3__ForcePathStyle` | true. Choose the addressing style your provider accepts. |
| `Email__Enabled` | Off by default. Check completed feedback and pending mail before switching delivery on. |
| `Email__SupportEmail` | Operator help address used in transactional messages. |
| `Feedback__SupportEmail` | Destination for submitted reports. Both independent profiles require a single valid mailbox when email is enabled. [Test with a local capture](hosting.md#verify-feedback-routing) before configuring a real recipient. |
| `Mcp__ReceiptMaintenance__Enabled` | Off by default. Enables [receipt maintenance](../src/KanbanTasker.Api/Hosting/KanbanBackgroundServiceRegistration.cs) on a PostgreSQL host running workers. |

The [managed profile](installation-profiles.md#connected-installations) also reads private, per-environment authority pins. Each name below is relative to `Installation__Authorities__<Environment>__`. They are deployment inputs and have no usable independent defaults.

| Suffix | Purpose |
| --- | --- |
| `BillingOrigin` | Exact trusted service origin |
| `ApiHost` | Canonical API hostname for forwarding checks |
| `CheckoutScheme` | Registered protocol for desktop checkout |
| `FcmProject` | Expected push project |
| `FcmAudiences__0` | First approved workload identity audience |

## Host variables

These are platform or tooling variables rather than nested option fields. Only the application-specific uses are listed. Frameworks and cloud SDKs may support additional variables of their own.

| Variable | Who supplies it and when |
| --- | --- |
| `DOTNET_ENVIRONMENT`, `ASPNETCORE_ENVIRONMENT` | Select the host environment. Set both to Development for local testing. Without an override ASP.NET Core uses Production. |
| `ASPNETCORE_HTTP_PORTS`, `ASPNETCORE_URLS` | Container listener port or explicit listener URLs. Compose uses 51470. Use a loopback URL for host debugging. |
| `KANBAN_MIGRATION_CONNECTION` | Design-time EF factories only. Use an isolated database. The running API and its one-shot migration job read `ConnectionStrings`. |
| `PGOPTIONS` | PostgreSQL process options inspected during shared-state validation. Leave unset unless deliberately configured for the deployment. |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Azure Monitor exporter connection when enabled. |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | OTLP endpoint fallback for tracing. |
| `WEBSITE_SITE_NAME`, `WEBSITE_INSTANCE_ID`, `WEBSITES_ENABLE_APP_SERVICE_STORAGE` | Hosting platform markers, instance tracking and key persistence checks. Never manufacture or remove them to alter profile validation. |
| `IDENTITY_ENDPOINT`, `IDENTITY_HEADER` | Platform-provided workload identity values used by FCM. Never print them or distribute them with the app. |

## Local tooling and Compose

The [base stack](../compose.yaml) fixes the loopback web/API URLs. Client build arguments are public. Rebuild the web image after changing them. Use the [Compose options table](development.md#optional-compose-examples) to select services and overrides. For direct sign-in, see [the provider overlay](../compose/providers.yaml).

| Input | Meaning |
| --- | --- |
| `BOARDS_WEB_DIR` | React build context. Defaults to `../kanban-tasker-web`. |
| `BOARDS_BILLING_DIR` | Optional Billing demo context. Defaults to `../billing`. |
| `BOARDS_ADMIN_DIR` | Admin context and operator file root. Defaults to `../kanban-tasker-admin-web`. |
| `COMPOSE_PROJECT_NAME` | Optional project and volume namespace. Defaults to `boards-sandbox`. Keep consistent across commands. |
| `POSTGRES_PASSWORD`, `AZURITE_ACCOUNTS` | Generated by the local script. Start with neither set. Compose uses `POSTGRES_PASSWORD_FILE` via a private file and a generated environment file for Azurite when selected. |
| `POSTGRES_DB` | Set to `boards` by both examples. |
| `VITE_API_BASE_URL` | Fixed web build argument in the local stack, `http://127.0.0.1:51470`. |
| `BOARDS_SIGN_IN_MODE` | Provider overlay sets the web build argument to `direct`. |
| `VITE_MICROSOFT_SIGN_IN_ENABLED` | Defaults to false. Enable with the associated public registration. |
| `VITE_ENTRA_CLIENT_ID`, `VITE_ENTRA_TENANT_ID`, `VITE_API_SCOPE` | Public web client ID, tenant (default `common`) and API delegated scope. |
| `VITE_GOOGLE_SIGN_IN_ENABLED`, `VITE_GOOGLE_CLIENT_ID` | Defaults to disabled. Supply the public Google web client ID for direct sign-in. |
| `VITE_APPLE_SIGN_IN_ENABLED` | Defaults to false. Select only after setting up server-side Apple sign-in. |

`New-LocalSandbox.ps1` uses `-Compose` to generate container inputs and `-Azurite` to choose Blob emulation in that stack. Without `-Compose` it starts three local dependencies and uses Azurite. `Connect-DemoBilling.ps1` takes no parameters. It reads the disposable service handoff and writes the separate connected settings file. See [the exact commands](development.md).

## Publisher workstation testing

Only a trusted publisher Development build reads the local store settings below. See [connect an existing publisher profile](build-profiles.md#connect-an-existing-publisher-profile).

| Setting | Purpose |
| --- | --- |
| `Publisher__PlayLocal=true` | Select a separate Google registration for local store testing. |
| `Publisher__PlayLocalGoogleClientId` | Replace the usual Development Google audience. |
| `Publisher__PlayLocalGoogleParties__0` and `Publisher__PlayLocalGoogleParties__1` | Replace the two permitted native parties for Android and Apple. Keep the normal list unchanged. |
| `Publisher:PlayLocalGoogleServerClientSecret` | Supply through the publisher project's User Secrets for the Google browser broker. Without it, direct ID token validation remains available and code exchange stays unavailable. Never put this value into a client, launch file or Git. |

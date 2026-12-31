# Deploy and upgrade an independent server

The [local examples](development.md) demonstrate the application. For a persistent installation use your own database, identity provider, durable storage, private settings and HTTPS endpoints. This guide starts with one process and a PostgreSQL database.

## Prepare the installation

1. Set aside separate origins for the API and browser. Register the appropriate callbacks and allowlists using [installation profiles](installation-profiles.md). Domain ownership and identity registration are independent of Billing.
2. Prepare a private database and persistent storage. Record the server revision, signing-key identifiers, data protection application name and mount paths. In a multi-process installation all participants must agree on the admission settings.
3. Choose `SelfHosted` with `Billing__Enabled=false` for a server without subscriptions. For a connected installation follow [the catalog setup](independent-billing.md) first. Leave Billing events disabled until the sender and receiver agree on the product and credentials.
4. Inject distinct private random values for `Authentication__KanbanTokens__SigningKey` and `Authentication__BrowserSessions__CsrfSigningKey`, each at least 32 characters. Supply `ConnectionStrings__Postgres` privately. Preserve the data protection key ring and application name. Do not bake them into the image.
5. Configure TLS termination and [trusted forwarding](options.md#reverseproxy) for your network. Test the public callback addresses, cookies and redirect behavior. Direct access to the database or the file root should not be public.

### Example settings

This is a **partial** single-server profile for an installation with a public OIDC client. Replace the example domains and allowlist. Register `https://api.boards.example.invalid/signin-oidc` on the issuer. Supply the three private settings in step 4 and any required OIDC client secret separately. Mount writable persistent volumes at the chosen paths. Use the host's environment variables or mount a private `appsettings.Production.json` at the application's content root. The local override is loaded only in Development.

~~~json
{
  "Hosting": { "Mode": "Active" },
  "Installation": { "Profile": "SelfHosted" },
  "Billing": { "Enabled": false },
  "Database": { "Provider": "Postgres", "EnsureCreated": false },
  "Runtime": { "Topology": "Single", "Role": "Combined", "Migrations": "Auto" },
  "Authentication": {
    "Mode": "Oidc",
    "Oidc": {
      "Authority": "https://id.example.invalid/realms/boards",
      "ClientId": "boards",
      "ApiOrigin": "https://api.boards.example.invalid",
      "WebOrigin": "https://boards.example.invalid"
    },
    "EnvironmentAccess": {
      "Mode": "EmailAllowlist",
      "AllowedEmails": ["operator@example.invalid"]
    }
  },
  "Cors": { "AllowedOrigins": ["https://boards.example.invalid"] },
  "DataProtection": { "ApplicationName": "Example.Boards", "KeyDirectory": "/state/keys" },
  "Attachments": { "Provider": "LocalFileSystem", "Root": "/state/files" },
  "Features": { "AiEnabled": false, "AttachmentsEnabled": true, "McpEnabled": false },
  "Email": { "Enabled": false }
}
~~~

The [configuration reference](configuration.md) covers direct variables and the [options tables](options.md) list tunable defaults. With Billing disabled, users retain normal workspace rights without plan limits on boards, tasks or lists. Membership and any configured installation quotas still apply.

## Package the API

Build from the repository root using the .NET SDK or Linux containers. The [Dockerfile](../community/Dockerfile) publishes the API and runs it as the non-root `app` user. Build from a clean checkout. The [image ignore file](../community/Dockerfile.dockerignore) takes precedence over the root ignore file and excludes local profiles, launch settings and signing inputs. Keep credentials outside the build context.

~~~powershell
dotnet publish src/KanbanTasker.Api -c Release -o ../boards-publish -p:UseAppHost=false
docker build -f community/Dockerfile -t boards-api:local .
~~~

These are alternative packages. Run the published DLL from its output directory with `dotnet KanbanTasker.Api.dll` or start the image with the same runtime inputs through your orchestrator. The image exposes 8080. The local Compose example explicitly uses 51470. Verify `/health/live`, `/health/ready`, sign-in, a saved change and recovery after restart before admitting users.

## HTTPS and proxy support

For either independent profile, run the API on a host you control. Use direct HTTPS or one trusted TLS proxy in front of the API. The local HTTP examples are for loopback development only.

| Topology | Setup |
| --- | --- |
| Direct TLS | Bind Kestrel to HTTPS, configure the certificate privately and leave `ReverseProxy__Enabled=false`. |
| One proxy | Restrict the backend listener to that proxy. Configure the exact address it connects from, as shown below. |
| Multiple forwarding hops | Outside this installation profile. The API accepts a forward limit of exactly one. Terminate forwarding at a single controlled boundary before using this recipe. |
| Independent API on Azure App Service | Unsupported. The [installation check](../src/KanbanTasker.Api/Hosting/InstallProfile.cs) stops startup if it detects the platform. App Service has separate proxy and shared-key requirements. Keep its markers intact. You can use Azure Blob Storage from a supported API host. |

For example, if the API sees the proxy connection from `192.0.2.10`, use these settings. Substitute your own peer address and use a `/128` prefix for a single IPv6 address.

~~~ini
ReverseProxy__Enabled=true
ReverseProxy__ForwardLimit=1
ReverseProxy__KnownNetworks__0=192.0.2.10/32
ReverseProxy__NormalizeAppServiceMcpForwarding=false
~~~

At the proxy, accept only the configured public host and preserve that host when calling the API. Strip incoming forwarding headers and set a fresh `X-Forwarded-For` from the client connection and `X-Forwarded-Proto` to `https`. The [middleware](../src/KanbanTasker.Api/Hosting/ReverseProxyConfiguration.cs) processes the address and scheme as a pair and ignores `X-Forwarded-Host`. Leave automatic framework forwarding disabled so the application processes the headers once. Never trust every network.

Before enabling access, check readiness through the public HTTPS origin. Sign in and sign out, verify HTTPS callbacks and secure cookies, and test an upload at the configured size limit. A redirect loop usually warrants checking the immediate peer address and header pair. Avoid logging authorization codes or transfer URLs while debugging.

## Runtime and migrations

| Operating model | Configuration | Responsibility |
| --- | --- | --- |
| Single host | `Runtime__Topology=Single`, `Runtime__Role=Combined`, `Runtime__Migrations=Auto` | Active startup applies migrations and runs both requests and background jobs. Use one process. |
| Explicit upgrade | Single, Combined, Explicit | Run the matching one-shot migration job first, then start the API with Explicit still selected. |
| Multiple processes | Multi, Explicit, with Combined or separate Api and Worker roles | Requires a compatible database, coordinated shared state and keys, and a separately verified schema upgrade process. The demo is single-host. |

PostgreSQL 18 is the demo target. SQLite is single-instance only. The runtime also recognizes SQL Server. Use the corresponding connection string and migration project. Keep `Database__EnsureCreated=false` on a maintained installation. Record the revision and migration history, pause writes and workers, and take a [matched backup](recovery.md) before any upgrade.

### Single-host explicit job

Use the same image revision and settings for both the migrator and API. For the loopback example, start with an existing configured Compose project. Use every storage overlay selected at installation time.

~~~powershell
docker compose stop api
docker compose -f compose.yaml -f compose/explicit.yaml run --build --rm api --community-migrate
if ($LASTEXITCODE -ne 0) { throw 'Migration failed. Keep writers stopped.' }
docker compose -f compose.yaml -f compose/explicit.yaml run --rm api --community-migrate
if ($LASTEXITCODE -ne 0) { throw 'Second migration check failed.' }
docker compose -f compose.yaml -f compose/explicit.yaml up -d api web
~~~

For a configured source build, set `Runtime__Migrations=Explicit` and use `dotnet run -c Release --no-launch-profile --project src/KanbanTasker.Api -- --community-migrate`. The switch must be the only application argument. It serves no traffic. The [runner](../src/KanbanTasker.Api/Program.cs) accepts either independent profile with Single topology, explicit migrations and MCP off. Do not use it to claim an MCP schema update. An incompatible schema requires a matched application and data restore or a verified forward fix.

### Scale-out prerequisites

[Topology validation](../src/KanbanTasker.Api/Hosting/RuntimeProfileResolver.cs) rejects SQLite, in-memory shared state, automatic migrations and a non-distributed identity cache for Multi. Split roles require Multi. Provision a shared data protection store, consistent application name and common network, cache and rate-limit policies. PostgreSQL shared state requires the PostgreSQL application database, explicit migrations and `Authentication__TokenCache__Provider=Postgres`. Redis requires isolated stores for limits, Billing cache and tokens. Choose shared object storage. Do not use the disk or S3 adapter with multiple hosts.

Prepare the required provider migrations outside the one-shot demo, including the separate MCP history when enabled. Verify the migration identity and schema state against an isolated copy. Do not start replicas until the upgrade is complete. This checkout does not provide a turnkey multi-replica deployment.

## Attachments and exports

| `Attachments__Provider` | Setup | Retain |
| --- | --- | --- |
| `LocalFileSystem` | A private absolute `Attachments__Root` outside the web root. Single host only. | Complete directory, including metadata, claims and provider markers |
| `S3Compatible` | Same private root plus a precreated private bucket, endpoint, region, prefix, path style and service credentials for read, write and delete. Single host only. | Bucket contents **and** local index |
| `AzureBlob` | Set `Attachments__Container` to a private container. Configure the credential method below. | Objects, headers, service configuration and encryption dependencies |
| Azurite | Use the AzureBlob adapter with emulator credentials. See [local setup](development.md#blob-emulator). | Matching emulator volume and account settings |

For real Blob storage, supply a private `Attachments__ConnectionString` or use `Attachments__UseManagedIdentity=true` and an HTTPS `Attachments__AccountUrl`. A nonempty connection string takes priority. An identity needs object access and permission to obtain a user delegation key. Permit only the necessary browser origins in storage CORS. Check an upload, a download, an export and an unsigned request that must fail. Emulator tests cannot verify cloud permissions.

Disk and S3 use sized uploads through the API with short-lived transfer grants. Configure `Installation__ApiOrigin` for direct providers. Keep query strings out of logs, disable caching of transfer URLs and allow sufficient upload size and temporary disk space. The API uses the maximum file size as the single-upload threshold on these two adapters. Test your S3 implementation before relying on it. A previous local rehearsal saw empty reads on SeaweedFS 3.99 and passed with 4.45.

Windows import checks unreserved bytes across batches before moving records. This check does not reserve space. Actual uploads recheck capacity, so concurrent writes can still require you to free space and resume. Upgrade both Windows and the API for the cumulative shared storage check.

The default `SelfHosted` configuration sets no per-file, per-account or installation-wide task attachment quota. Set [independent limits](configuration.md) to protect shared disks or control storage spend. Operators still need to budget for free space, enforce access controls and monitor usage.

- Disk and S3 require a known length that matches the signed grant. The API streams the request into a private temporary file. Allow free space for concurrent transfers. The S3 adapter then sends that file as one object, so your provider's single-object PUT limit applies.
- Azure Blob and Azurite use direct uploads. Both independent profiles check the [Azure Block Blob transfer limits](https://learn.microsoft.com/azure/storage/blobs/scalability-targets) before reserving space. The default 8 MiB blocks allow 50,000 blocks per file. Larger configured blocks increase client memory use. Test your exact clients and provider before raising them.
- Reverse proxies, request and grant timeouts, available device memory, disk space and storage services can limit a transfer. Retain the signed length, membership, file-type and hash checks. Test an upload and a fresh download through your public origin. Feedback images and workspace export packages have separate limits.

Active and pending task uploads count against logical quotas. A retry reuses its reservation. Logical deletion can precede physical cleanup. Budget separately for temporary files, feedback, exports and backups. A storage setting change does not move any object. Follow the [migration checklist](recovery.md#changing-providers).

## Optional integrations

- **Email.** Keep it disabled for an isolated trial. Configure SMTP with STARTTLS or Postmark and [verify feedback routing](#verify-feedback-routing) before enabling delivery.
- **Push.** Configure each transport and its own registrations. Verify permission, reminder delivery, navigation, opt-out and revocation on the intended clients. The independent Windows package blocks hosted Windows push.
- **MCP.** Follow the [operator setup](mcp-setup.md) to configure PostgreSQL, OAuth, dedicated certificates, the recovery epoch and approved clients. [Test authorization and revocation](mcp.md#verify-access-and-disconnect) before enabling writes.
- **Billing.** Upgrade the separate Billing database and verify Billing and its workers before starting a dependent API. Do not seed a populated installation. An unavailable service must never grant paid access.

## Verify feedback routing

Both independent profiles accept feedback with email disabled. **Enabling delivery can send earlier submissions.** The [recovery worker](../src/KanbanTasker.Api/Feedback/FeedbackSupportEmailRecoveryService.cs) looks for completed feedback without an outbox record. Review old submissions as well as queued recipients before turning on delivery or restoring a backup. Changing the destination does not rewrite existing outbox records.

Set `Feedback__SupportEmail` to one mailbox authorized to read feedback, including the account details and screenshots. `Email__SupportEmail` supplies the help address in transactional messages. The two addresses can differ. The contact checkbox controls permission to reply. It does not anonymize a report.

### Local delivery check

Use a fresh [Compose sandbox](../README.md#container-quick-start) with synthetic data. Do not use a real mailbox, forwarding rule or relay.

1. Start an SMTP capture service without outbound delivery. In Compose the API shares the `identity` network namespace. Give the capture container `network_mode: service:identity` and listen on `127.0.0.1:1025`. Expose only the viewer through a loopback port on `identity`. A capture process on the host is outside the API container's loopback interface.
2. Leave `Email__Enabled=false`. Sign in as the generated owner and submit one report with a small PNG. Check that the submission completes and the mailbox stays empty.
3. For this disposable Development API only, add these environment variables to the `api` service in a local Compose override. Keep the override outside version control.

   ```yaml
   environment:
     Email__Enabled: "true"
     Email__Provider: Smtp
     Email__Smtp__Host: 127.0.0.1
     Email__Smtp__Port: "1025"
     Email__Smtp__UseStartTls: "false"
     Email__FromAddress: notifications@example.invalid
     Email__ReplyToAddress: replies@example.invalid
     Email__SupportEmail: help@example.invalid
     Feedback__SupportEmail: triage@example.invalid
     Email__CloudAppUrl: https://cloud.example.invalid
     Email__WindowsAppUrl: https://example.invalid/windows
     Email__PrivacyPolicyUrl: https://example.invalid/privacy
   ```

4. Recreate the API with the override. Submit a different report. Allow a recovery sweep for the earlier report. The worker schedules sweeps five minutes apart and the outbox polls every 30 seconds by default. Expect one message per report at `triage@example.invalid` and none at `help@example.invalid`. Check the text and HTML links, expiration and downloaded image. Treat a screenshot link as a credential until it expires. Never paste it into a ticket or log.
5. Recreate the API with an empty `Feedback__SupportEmail`, then a malformed value. Both starts should fail with the setting name. Disable email again and remove the capture override. Outside Development supply real, operator-controlled mailboxes and HTTPS URLs. Unencrypted SMTP is allowed only for a Development capture on `127.0.0.1`.

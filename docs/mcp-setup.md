# Set up MCP on your own server

The [agent guide](mcp.md) covers connection, consent, tools and revocation. This page is for the person running the API. Use a disposable PostgreSQL installation and one read-only agent for the first test. The MCP server runs inside the API. A separate model provider key or Billing service is unnecessary for this example.

## Prepare the API and browser

Start with [local development](development.md#run-the-api-from-source) or an existing [self-hosted deployment](hosting.md). Use PostgreSQL, the React app and normal provider sign-in. The independent profiles support generic OpenID Connect or [direct provider registrations](installation-profiles.md). The ordinary HTTP quick start leaves MCP disabled. Use an isolated database and avoid sharing ports or volumes with an existing installation.

These examples use HTTPS on both origins. Use certificates trusted by your browser and your agent, valid for the chosen host. If you change a host or port, update the origin, issuer, callbacks, resource and browser configuration together. Do not disable TLS validation.

| Setting | Local example | Self-hosted example |
| --- | --- | --- |
| API and OAuth issuer | `https://127.0.0.1:51470/` | `https://api.example.org/` |
| MCP resource | `https://127.0.0.1:51470/mcp` | `https://api.example.org/mcp` |
| React continuation | `https://127.0.0.1:51472/mcp/connect` | `https://boards.example.org/mcp/connect` |

- For the local example, use a fresh host-debugger setup with a trusted HTTPS listener. Set the API launch URL to `https://127.0.0.1:51470`. Serve the [React client](https://github.com/kanban-tasker/kanban-tasker-web-react) over HTTPS on port 51472 with `VITE_API_BASE_URL=https://127.0.0.1:51470`. The sample Keycloak login uses `VITE_AUTH_MODE=oidc`.
- For that login, set `Authentication:Oidc:ApiOrigin` and `Authentication:Oidc:WebOrigin` to the corresponding HTTPS origins without trailing slashes. Allow the web origin in `Cors:AllowedOrigins`. Register `https://127.0.0.1:51470/signin-oidc` in the local Keycloak `boards` client. The generated realm starts with an HTTP callback. Update the client in the running realm or change the import **before** first start. Keep the Keycloak authority pointed at the test realm. Verify sign-in and create a test workspace before adding the agent.
- For a reverse proxy, preserve the public scheme and host through trusted forwarding. Route `/mcp`, `/mcp/consent/workspaces`, `/mcp/connections`, `/mcp/connections/*`, `/connect/*` and the discovery endpoints to the API. Serve the React application for `/mcp/connect` on the web origin. These are distinct routes.
- Use an active host serving the product API, `Database:Provider=Postgres` and `ConnectionStrings:Postgres`. The MCP database admission check needs a single host with pooling enabled and at least four pool slots. See the [registration checks](../src/KanbanTasker.Api/Mcp/Hosting/McpHostRegistration.cs).

## Enable the module

For the host debugger, merge the following keys into the ignored `src/KanbanTasker.Api/appsettings.Local.json`. Preserve the existing `Features` values and other sections. Replace the file paths and generate a fresh nonempty GUID once for `RecoveryEpoch`. Keep that value stable across restarts and replicas. Never use a sample recovery value on a shared host.

~~~json
{
  "Features": { "McpEnabled": true },
  "Mcp": {
    "Enabled": true,
    "OAuthEnabled": true,
    "Issuer": "https://127.0.0.1:51470/",
    "Resource": "https://127.0.0.1:51470/mcp",
    "ReactContinuation": "https://127.0.0.1:51472/mcp/connect",
    "RecoveryEpoch": "REPLACE_WITH_A_NEW_GUID",
    "ApprovedClientIds": ["local-agent"],
    "AllowedOrigins": ["https://127.0.0.1:51472"],
    "SigningCertificates": [{ "Path": "/absolute/private/signing.pfx" }],
    "EncryptionCertificates": [{ "Path": "/absolute/private/encryption.pfx" }]
  }
}
~~~

Use `[guid]::NewGuid()` in PowerShell for the GUID. For hosted deployments, supply these keys through your private server configuration using the [environment variable names](options.md#mcp). Both module switches are required. The independent feature flag permits the module. It does not start it. Clients sending an `Origin` header must match an allowed origin exactly. Do not add wildcards.

Use **two distinct, persistent RSA private keys** of at least 2048 bits for signing and encryption. These are separate from the web server's TLS certificate. Use absolute PFX paths readable by the API identity and supply the passwords via `Mcp__SigningCertificates__0__Password` and `Mcp__EncryptionCertificates__0__Password`. Alternatively, select a certificate from the API user's personal store by thumbprint instead of a path. Back up keys with the installation. Keep passwords, certificates, generated settings and local overrides out of Git.

<details>
<summary>Generate disposable keys for the local host debugger with PowerShell 7.4+</summary>

Run once from the repository root in a private checkout after generating the sandbox settings. This writes two test PFX files under the ignored `.community` directory. Run the API from the same shell. Retain the passwords in a private secret store if you reuse this sandbox.

~~~powershell
$store = (Resolve-Path .community).Path
function New-McpTestKey([string]$Purpose) {
    $key = [Security.Cryptography.RSA]::Create(3072)
    $req = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        "CN=Local $Purpose", $key, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $cert = $req.CreateSelfSigned([DateTimeOffset]::UtcNow.AddMinutes(-5), [DateTimeOffset]::UtcNow.AddDays(7))
    $pw = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
    $file = Join-Path $store "$Purpose.pfx"
    if (Test-Path $file) { throw 'Keep the original test key.' }
    [IO.File]::WriteAllBytes($file, $cert.Export([Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $pw))
    $cert.Dispose()
    $key.Dispose()
    @{ Path = $file; Password = $pw }
}
$sign = New-McpTestKey 'signing'
$enc = New-McpTestKey 'encryption'
$env:Mcp__SigningCertificates__0__Path = $sign.Path
$env:Mcp__SigningCertificates__0__Password = $sign.Password
$env:Mcp__EncryptionCertificates__0__Path = $enc.Path
$env:Mcp__EncryptionCertificates__0__Password = $enc.Password
~~~

</details>

## Prepare the PostgreSQL schema

In Development, start the configured API with automatic migrations. With MCP registered, the [startup migration](../src/KanbanTasker.Api/Mcp/Hosting/McpStartupMigrations.cs) applies the separate MCP history. After the first successful start, stop the API gracefully before building the registration example on Windows.

For other environments, prepare the normal application schema first. Use the matching EF Core 10 tools and the [MCP design-time factory](../src/KanbanTasker.DataAccess.Migrations.Postgres/McpDesignTimeDbContextFactory.cs). Supply `KANBAN_MIGRATION_CONNECTION` privately for the intended database. From the repository root, generate SQL for review and check the applied migrations after your operator applies it.

~~~sh
dotnet ef migrations script --idempotent --project src/KanbanTasker.DataAccess.Migrations.Postgres --context McpDbContext --output ../mcp.sql
dotnet ef migrations list --project src/KanbanTasker.DataAccess.Migrations.Postgres --context McpDbContext
~~~

Review the destination and back up the database before applying SQL. The list should show no pending migrations. Applied migrations are recorded in `mcp."__McpMigrationsHistory"`. The basic `--community-migrate` command requires MCP off. Successful REST readiness alone does not prove the module or its schema is ready.

## Register one read-only client

Use a trusted operator workstation. Each agent needs both a stored OpenIddict registration and an exact entry in `Mcp:ApprovedClientIds`. The API has no anonymous registration endpoint. Check the callback in your agent before registering it. Save this as UTF-8 without a byte order mark in `../client.json` outside the checkout.

~~~json
{
  "clientId": "local-agent",
  "displayName": "Local read-only agent",
  "resource": "https://127.0.0.1:51470/mcp",
  "redirectUris": ["http://127.0.0.1:51475/callback"],
  "scopes": ["kanban.read"],
  "nativeLoopback": true
}
~~~

The example assumes a desktop client with an HTTP IP-loopback callback. Native loopback permits a different port on the same IP and path. For a web client use its exact HTTPS callback and omit `nativeLoopback`. Avoid wildcards. A URL as a client ID also requires a [reviewed metadata document](../src/KanbanTasker.Api/Mcp/Clients/McpClientMetadataVerifier.cs). The simple example below accepts only non-URL IDs.

Create a temporary .NET 10 console project beside the repository. This is a one-time registration step. No extra process is required during normal use.

~~~sh
dotnet new console --framework net10.0 --output ../mcp-register
dotnet add ../mcp-register reference src/KanbanTasker.Api/KanbanTasker.Api.csproj
~~~

Replace the console project's `Program.cs` with the following. It uses the API's [client validator](../src/KanbanTasker.Api/Mcp/Clients/ReviewedMcpClient.cs) and refuses to overwrite an existing client.

~~~csharp
using KanbanTasker.Api.Mcp.Clients;
using KanbanTasker.DataAccess.Mcp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;

if (args.Length != 3) throw new ArgumentException("Expected manifest, approved SHA-256 and resource.");
var client = ReviewedMcpClient.Parse(File.ReadAllBytes(args[0]), args[1], false);
if (client.Resource != args[2] || client.Scopes is not ["kanban.read"] ||
    client.AllowRefresh || Uri.TryCreate(client.ClientId, UriKind.Absolute, out _))
    throw new InvalidOperationException("Expected a read-only client with a simple ID for this resource.");

var connection = Environment.GetEnvironmentVariable("MCP_REGISTRATION_DB")
    ?? throw new InvalidOperationException("Supply the target PostgreSQL connection privately.");
var services = new ServiceCollection();
services.AddLogging();
services.AddDbContext<McpDbContext>(db => db.UseNpgsql(connection).UseOpenIddict());
services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<McpDbContext>());
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var apps = scope.ServiceProvider.GetRequiredService<IOpenIddictApplicationManager>();
if (await apps.FindByClientIdAsync(client.ClientId) is not null)
    throw new InvalidOperationException("Already registered. Inspect the existing client.");
await apps.CreateAsync(client.ToDescriptor());
Console.WriteLine("Created read-only registration.");
~~~

Build the reviewed project with `dotnet build ../mcp-register -c Release` before supplying credentials. Check the client name, ID, exact callback, resource and read-only scope. Review the file before recording its hash. Supply `MCP_REGISTRATION_DB` only in a dedicated operator shell using a protected connection to the target PostgreSQL database. It is an example variable, separate from the API configuration. For the disposable local sandbox only, use this PowerShell example from the repository root after confirming the database name and host.

~~~powershell
$reviewed = (Get-FileHash ../client.json -Algorithm SHA256).Hash
$local = Get-Content src/KanbanTasker.Api/appsettings.Local.json -Raw | ConvertFrom-Json
$env:MCP_REGISTRATION_DB = $local.ConnectionStrings.Postgres
try {
    dotnet run -c Release --no-build --project ../mcp-register -- ../client.json $reviewed https://127.0.0.1:51470/mcp
} finally {
    Remove-Item Env:MCP_REGISTRATION_DB
}
~~~

Expect `Created read-only registration.` A second run should decline the existing ID. For a shared server, verify a separately approved digest and substitute your own resource and dedicated database access. Never put the database connection in the agent.

## Test the connection

Start the API and React app. On the API origin, check these public metadata endpoints.

~~~sh
curl -fsS https://127.0.0.1:51470/.well-known/oauth-protected-resource/mcp
curl -fsS https://127.0.0.1:51470/.well-known/oauth-authorization-server
~~~

The resource must be your exact `/mcp` URL. The issuer must have its trailing slash. Check the advertised authorization, token and revocation URLs. Then [authorize the agent, check the five read tools and disconnect](mcp.md#verify-access-and-disconnect).

If discovery fails, check the startup message `MCP module registration`. Look for `configured`. Check both switches, server role, PostgreSQL, URLs, GUID and certificates if registration is skipped. For a 503, check schema availability and the operator's runtime stop state. Do not override an intentional stop.

Before enabling writes, verify revocation. Use a separately reviewed registration with the required actions, permit those same write scopes in `Mcp:EnabledWriteScopes` and get fresh user consent. Keep `kanban.read` out of that write list. The read-only console example intentionally rejects broader permissions. [Tool and retry rules](mcp.md#what-an-agent-can-do) · [Complete MCP settings](options.md#mcp)

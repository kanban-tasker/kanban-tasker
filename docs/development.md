# Build, test and debug

Run these commands from the repository root. Use a fresh checkout and a dedicated terminal without credentials for other installations. Choose **one** local setup at a time because the examples share ports.

## Build and test

[global.json](../global.json) specifies the .NET 10 SDK, starting at 10.0.100 with `latestFeature` roll-forward. Restore needs NuGet packages or a populated local cache. On Windows the solution checks and desktop compiler are separate steps.

~~~powershell
dotnet --version
dotnet sln KanbanTasker.slnx list
dotnet restore KanbanTasker.slnx
dotnet build KanbanTasker.slnx -c Release --no-restore -m:1
dotnet test KanbanTasker.slnx -c Release --no-build --no-restore -m:1
~~~

`-m:1` serializes projects to keep memory use down. After editing code, rebuild or omit `--no-build`. For a shorter API loop, use the two server checks from [CI](../.github/workflows/ci.yml).

~~~powershell
dotnet test src/KanbanTasker.Api.Tests -c Release
dotnet test src/KanbanTasker.Mcp.Tests -c Release
~~~

The [project map](architecture.md) lists all five suites. [Build Windows separately](windows.md) to catch XAML, package and platform integration issues. The tests do not install the desktop app or verify live sign-in and store purchases.

## Choose a development loop

| Setup | API runs in | Sign-in and persistence | React checkout |
| --- | --- | --- | --- |
| [Browser example](../README.md#container-quick-start) | Docker | Local Keycloak, PostgreSQL and private disk volume | Required |
| API-only Compose | Docker | Same dependencies, without a browser server | Optional |
| [Host debugger](#run-the-api-from-source) | `dotnet run` | Local Keycloak, PostgreSQL and Azurite containers | Optional |
| [Native Windows](windows.md) | Optional | SQLite in Local mode | Unused |

For the API-only Compose path use the same Docker and PowerShell prerequisites as the browser example. Run the generator once. Selecting the API also starts its dependencies. Without a React checkout, use a temporary web context in this shell and target only `api`.

~~~powershell
$env:BOARDS_WEB_DIR = '.'
./tools/New-LocalSandbox.ps1 -Compose
docker compose up -d --build api
docker compose ps
~~~

The API shares the identity container's network namespace so the browser and API agree on the loopback issuer. The identity health check requests the realm's discovery document. Wait for [API readiness](http://127.0.0.1:51470/health/ready) to return HTTP 200 before signing in, including when using Compose with `--wait`. Stop this example with `docker compose down` and keep the volumes.

To add the browser later, set `BOARDS_WEB_DIR` to the absolute React checkout path, then run `docker compose up --build -d api web` in the same project. Keep the API settings and volumes in place.

### Docker network addresses

If Docker reports that all predefined address pools are fully subnetted, use a [Compose override](https://docs.docker.com/compose/how-tos/multiple-compose-files/merge/). Check existing Docker network ranges, LAN and VPN routes first. Choose a free private subnet. Save the following as `../local-network.yaml` outside Git, replacing the example range if it overlaps.

~~~yaml
networks:
  default:
    ipam:
      config:
        - subnet: 10.210.240.0/27
~~~

Keep the generated settings. Pass the same files and project name for every operation. For example, start the API with `docker compose -f compose.yaml -f ../local-network.yaml up --build -d api`. Include any optional overlays between those two files. Leave unrelated networks in place.

## Run the API from source

Install PowerShell 7.4+, Docker with Linux containers and the .NET SDK. Leave ports 51470–51474 free. Check `docker ps -a --filter name=boards-local` first. If an older setup owns these names, use its original checkout or a separate Docker context. The [sandbox generator](../tools/New-LocalSandbox.ps1) without `-Compose` starts three containers and writes `src/KanbanTasker.Api/appsettings.Local.json` and the ignored `.community` directory. The API process runs directly on the host. The container-only settings use Docker hostnames and will not work here.

~~~powershell
./tools/New-LocalSandbox.ps1
docker ps --filter name=boards-local
~~~

Wait until the [discovery document](http://127.0.0.1:51471/realms/boards/.well-known/openid-configuration) returns JSON. Then start the API or use the equivalent project, environment and URL in your debugger.

~~~powershell
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run -c Release --no-launch-profile --project src/KanbanTasker.Api -- --urls http://127.0.0.1:51470
~~~

Check the following from a second terminal.

~~~powershell
curl.exe -fsS http://127.0.0.1:51470/health/live
curl.exe -fsS http://127.0.0.1:51470/health/ready
~~~

On Linux or macOS use `curl`. Both health endpoints should return HTTP 200. The Development API also serves [OpenAPI](http://127.0.0.1:51470/openapi/v1.json) and [Scalar](http://127.0.0.1:51470/scalar/v1). From a terminal with no session, `curl.exe -i http://127.0.0.1:51470/api/v1/workspaces` should return HTTP 401. This checks that workspace access still requires sign-in.

For the browser, run the React checkout using its local instructions on `http://127.0.0.1:51472` with the API above. Choose single sign-on and use the disposable credentials in `.community/realm.json`. For the Compose example the file is `.community/compose/realm.json` instead. Never copy either file into an issue or client.

To stop, exit the API first with Ctrl+C, then run the first command below. Use the second command on your next session, wait for discovery again, and restart the API without regenerating settings.

~~~powershell
docker stop boards-local-id boards-local-db boards-local-blob
docker start boards-local-db boards-local-id boards-local-blob
~~~

## Optional Compose examples

Start in the API checkout. The [base file](../compose.yaml) runs PostgreSQL, Keycloak, the API and React. Its `admin` profile adds a site. An override changes how existing services run. The API installation profile (`SelfHosted` or `SelfHostedWithBilling`) is a separate server setting.

| Goal | Select | Requirements |
| --- | --- | --- |
| [Default browser example](../README.md#container-quick-start) | `docker compose up --build -d` | Generate settings once. Uses Keycloak, disk storage and no Billing. |
| [Add Admin](#optional-admin-site) | `--profile admin` | Admin checkout and operator registration. Works with either user sign-in mode. |
| [Use Azurite](#blob-emulator) | [compose/azurite.yaml](../compose/azurite.yaml) | Generate settings with `-Compose -Azurite` in a fresh checkout. Uses the demo identity service's network. |
| [Connect the test catalog](#optional-billing-demo) | [compose/billing.yaml](../compose/billing.yaml) | Billing checkout and an existing Keycloak demo. Run the connector before starting the API. |
| [Run migrations separately](hosting.md#single-host-explicit-job) | [compose/explicit.yaml](../compose/explicit.yaml) | Run the upgrade job first. Use matching settings and storage for the API. |
| [Use your sign-in providers](#direct-sign-in) | [compose/providers.yaml](../compose/providers.yaml) | Fresh project, separate provider registrations and private settings. Removes Keycloak. |

Keep the same project name, settings, volumes and selected files when starting, inspecting or stopping a stack. Put `-f compose.yaml` first, followed by each `-f compose/<option>.yaml` and any `--profile admin` flag before the command. Relative paths are resolved from the repository root. Use `config --services` to preview services without printing expanded settings. Wait for [API readiness](http://127.0.0.1:51470/health/ready) before signing in.

Do not combine direct providers with the Azurite, S3 demo or Billing demo overrides. All three rely on the Keycloak container's network. With direct providers you can still configure separate [object storage](hosting.md#attachments-and-exports) or an [independent Billing service](independent-billing.md).

**Upgrading an existing example?** Keep the original checkout path and Compose project name. Replace each former root override argument `-f compose.<option>.yaml` with `-f compose/<option>.yaml`. For Admin, remove its extra file argument and retain `--profile admin`. Update local scripts and any `COMPOSE_FILE` list too. Existing credentials and volumes stay in place. Do not rerun the generator or remove volumes.

To check the merged definitions locally, run `pwsh -NoProfile -File tools/Test-ContainerSetup.ps1`. Add `-ProbeBuild` with a Linux Docker builder to test the workstation file exclusions. The probe builds a synthetic file tree without using real credentials or starting any services.

### Blob emulator

On a fresh installation, reserve port 51474. Use [Azurite](../compose/azurite.yaml) instead of disk. Retain its `blobs` volume. This cannot test real Azure permissions.

~~~powershell
./tools/New-LocalSandbox.ps1 -Compose -Azurite
docker compose -f compose.yaml -f compose/azurite.yaml up --build -d
~~~

### S3-compatible storage

Use a fresh, disposable installation. This example runs SeaweedFS in the same network namespace as the local API, with no host port for S3. It creates one private test bucket. Keep the API's `state` volume, the `objects` volume and the generated settings together. For a remote provider, use a private HTTPS origin, your own bucket and credentials with only the required object permissions. See [storage requirements](hosting.md#attachments-and-exports).

Run the following in PowerShell 7 from the API checkout. The generator refuses to replace an existing installation. All generated credentials stay under the ignored `.community/compose` directory.

~~~powershell
$ErrorActionPreference = 'Stop'
./tools/New-LocalSandbox.ps1 -Compose
$dir = '.community/compose'
$access = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
$secret = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
@{ identities = @(@{
    name = 'boards'
    credentials = @(@{ accessKey = $access; secretKey = $secret })
    actions = @('Read:boards', 'Write:boards', 'List:boards')
}) } | ConvertTo-Json -Depth 8 | Set-Content "$dir/s3.json"
$config = Get-Content "$dir/appsettings.Local.json" -Raw | ConvertFrom-Json -AsHashtable
$config.Attachments = @{
    Provider = 'S3Compatible'
    Root = '/state/s3index'
    S3 = @{
        Endpoint = 'http://127.0.0.1:8333'
        Bucket = 'boards'
        Prefix = 'objects'
        Region = 'us-east-1'
        ForcePathStyle = $true
        AccessKey = $access
        SecretKey = $secret
    }
}
$config | ConvertTo-Json -Depth 16 | Set-Content "$dir/appsettings.Local.json"
@'
services:
  seaweed:
    image: chrislusf/seaweedfs:4.45
    command: ["mini", "-dir=/data", "-bucket=boards", "-s3.config=/config/credentials.json", "-ip=127.0.0.1", "-ip.bind=127.0.0.1", "-filer.port=18888", "-volume.port=18080"]
    network_mode: service:identity
    volumes:
      - objects:/data
      - ./.community/compose/s3.json:/config/credentials.json:ro
  api:
    depends_on:
      seaweed: {condition: service_started}
volumes:
  objects:
'@ | Set-Content "$dir/s3.yaml"
docker compose -f compose.yaml -f "$dir/s3.yaml" up --build -d api
~~~

Add `web` after `api` for the React example. Wait for API readiness, then upload a small file, open it from the task and export the workspace. Check the downloaded bytes after a restart. API readiness alone does not verify bucket permissions. Use `docker compose -f compose.yaml -f .community/compose/s3.yaml down` to stop this example and preserve the volumes.

### Direct sign-in

The [direct provider walkthrough](installation-profiles.md#direct-loopback-rehearsal) removes the demo issuer and uses your own registrations. The overlay uses Compose's `!reset` and `!override` tags. Use Docker Compose 2.24.4 or later. Keep confidential settings in the API file and only public client values in the browser environment.

### Optional Billing demo

Start from the default running web example. Supply a compatible sibling `billing` checkout or set `BOARDS_BILLING_DIR`. This example uses a fictional product, in-memory SQLite and no real payments. Keep one active workspace for the initial check.

~~~powershell
docker compose stop api
docker compose -f compose.yaml -f compose/billing.yaml up --build -d --wait billing-demo
./tools/Connect-DemoBilling.ps1
docker compose -f compose.yaml -f compose/billing.yaml up -d api web
~~~

The [connector](../tools/Connect-DemoBilling.ps1) reads the demo's private handoff only after both catalog checks complete. It writes `.community/compose/connected.json`. A recreated demo has different credentials. Wait for it, rerun the connector and recreate the API with the same overlay. Verify plan limits and that a new account cannot gain connected access during an outage. To return to the **disposable** no-Billing example, use `docker compose -f compose.yaml -f compose/billing.yaml down` and then `docker compose up -d`. For real installations use [independent Billing](independent-billing.md).

### Optional Admin site

Follow the [Admin setup guide](https://github.com/kanban-tasker/kanban-tasker-admin-web/blob/main/docs/hosting.md) first. Use a sibling `kanban-tasker-admin-web` checkout or set `BOARDS_ADMIN_DIR`. Supply its ignored `community/operator.local`, the API tenant and operator IDs and the exact CORS origin. Start the Admin profile.

~~~powershell
docker compose --profile admin up --build -d
~~~

Open [Users](http://localhost:5176/users). Verify an authorized operator can sign in, an ordinary member is denied and revocation prevents further requests. Neither a workspace owner nor the first user is automatically an operator. Use `docker compose --profile admin stop admin` to stop only Admin, or `docker compose --profile admin down` to stop the whole example and retain its volumes.

## Troubleshooting

| Symptom | First checks |
| --- | --- |
| Existing installation or container name conflict | Identify which checkout, Compose project and volumes own the state. Reuse its settings or choose a fresh isolated installation. Never regenerate keys over a working database. |
| `Select an explicit installation profile` | Confirm that you generated the [right settings file](configuration.md#which-file-am-i-changing) for the way you started the API, selected Development for a local demo and matched `Installation__Profile` to `Billing__Enabled`. |
| API stays unavailable | Check `docker compose ps`, identity discovery, database readiness and migration status. Inspect logs privately. A killed API may need up to two minutes to release its admission lease. |
| Sign-in loops or email denied | Match the exact issuer, callback, browser origin and CORS. Use the generated account for this installation. The `denied` account returning 403 is intentional. |
| Wrong profile or stale connection string | Confirm the host environment and any User Secrets or environment overrides. See [load order](configuration.md#load-order-and-notation). |
| Attachments fail | Check the root or private container, browser CORS, free space, limits and clock. Keep signed URLs out of reports. |
| SQL or startup error after an upgrade | Stop writers. Compare provider, migration history and revision with the [upgrade guide](hosting.md#runtime-and-migrations). Keep the matched backup. |

Before sharing a failure, record the revision, SDK, OS, profile, storage choice and redacted error. [Support](../SUPPORT.md) explains the reporting process.

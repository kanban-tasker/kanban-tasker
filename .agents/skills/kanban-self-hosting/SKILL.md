---
name: kanban-self-hosting
description: Set up, verify or troubleshoot an independent Kanban API and React installation with Docker Compose, optional storage, identity providers or Billing.
---

# Verify a self-hosted installation

Choose the [installation profile](../../../docs/installation-profiles.md) before starting. `SelfHosted` has Billing disabled. `SelfHostedWithBilling` requires a reachable Billing service and a product configured for this installation. Login is independent of this choice. For a single offline Windows PC follow [Windows setup](../../../docs/windows.md) instead.

## Start a disposable example

Use a clean API checkout with a sibling React checkout, PowerShell 7.4+ and Docker running Linux containers. Check `docker compose ls`, the selected context and ports 51470–51472. Leave `COMPOSE_PROFILES` unset. Reserve a unique project name and reuse it in this shell for all commands, including the Billing connector. Keep the generated settings with their volumes.

~~~powershell
./tools/Test-ContainerSetup.ps1 -ProbeBuild
$env:COMPOSE_PROJECT_NAME = "boards-check-" + [guid]::NewGuid().ToString("N").Substring(0, 8)
./tools/New-LocalSandbox.ps1 -Compose
docker compose config --services
docker compose up -d --build
docker compose ps
~~~

Generate credentials only once in a fresh checkout. For Azurite choose the variant below before generation. Use `config --services` to check the model without printing resolved secrets. Wait for HTTP 200 on `http://127.0.0.1:51470/health/ready`. Open `http://127.0.0.1:51472` and follow the [container quick start](../../../README.md#container-quick-start). Do not expose this loopback example to the internet.

## Choose the relevant check

- **Default.** Sign in through the local Keycloak realm with the generated owner. Create a board, task and attachment. Reload and verify them. Check that a separate member cannot see the private board and the denied identity receives 403. Account preferences remain available without subscription or credit controls.
- **Storage.** For [Azurite](../../../docs/development.md#blob-emulator), add `-Azurite` to the generator and use `docker compose -f compose.yaml -f compose/azurite.yaml` throughout. Save a small attachment, wait for upload completion and compare downloaded bytes after restart. Use the separate [S3 instructions](../../../docs/development.md#s3-compatible-storage) for object storage.
- **Billing.** Follow the [demo connector](../../../docs/development.md#optional-billing-demo) with a sibling Billing checkout. Wait for the healthy demo before generating connected settings. Check access and the configured plan. Return to the original database without the overlay and confirm the task persists and offers disappear.
- **Direct providers.** Use a separate project and fresh database. Follow the [loopback registration steps](../../../docs/installation-profiles.md#direct-loopback-rehearsal). The providers overlay removes Keycloak. Neither the demo Billing nor Azurite overlay can share its network in this mode. Test with a separate reachable service when needed.
- **Admin.** Configure the [operator](../../../docs/development.md#optional-admin-site) first. Add `--profile admin` to the Compose invocation. Check ordinary-user denial independently of workspace access.
- **Explicit migrations.** Use [the CI sequence](../../../.github/workflows/ci.yml) with `compose/explicit.yaml` on a separate disposable database. Run the migrator twice, verify API readiness and compare persisted rows across upgrade.

Follow [first-run checks](../../../docs/first-run.md) for other clients. Use the same project, files and profiles for `docker compose down` and leave the data volumes intact. Report revisions, variants, statuses and untested paths without credentials. For a persistent deployment review [HTTPS and hosting](../../../docs/hosting.md) and [recovery](../../../docs/recovery.md) separately.

# Back up, restore and change storage

A workspace ZIP is useful for reading and exporting data. A server restore also needs the identity records, application keys, object metadata and database state.

Review [migration modes](hosting.md#runtime-and-migrations) and [desktop data locations](windows.md#settings-reference) before choosing a restore target.

## Before an upgrade

1. Inventory the exact API, worker, web and client revisions, migration state, enabled features and storage provider. Keep the prior images or builds available.
2. Try a restore in a separate environment before scheduling a write pause. Use separate volumes and database names. Block outbound mail, jobs, provider events, notifications and payments on the rehearsal copy.
3. Pause new writes. Stop the API, workers and any additional writers after draining outstanding uploads, deletion jobs, exports and transfer leases. Keep the database and object service available for the backup.
4. Capture one consistent recovery point. Keep the PostgreSQL dump, roles and extensions, all objects, filesystem indexes, data protection key ring and any keys required to unlock it, private configuration, identity provider state and recovery instructions together. Store the backup encrypted outside the checkout and test access from a separate machine. Back up a connected Billing database and its configuration separately at the same boundary.
5. For local Windows data close the application first, then back up the complete application data directory, including the SQLite database and any journal side files. Preserve the package identity and publisher across updates.

### Restarting behind a reverse proxy

Record the trusted proxy addresses and networks before the first start. They form part of the API's configuration identity. Preserve them on the recovery host or complete the supported topology transition before changing them. A different network can prevent admission even when no instance is running. Do not clear the recorded identity or broaden proxy trust to force a restart.

For a custom stack, stop ingress first. Drain the API and workers while PostgreSQL and object storage are still reachable. Stop the identity service while its database is available. Confirm the previous API has released its membership before taking the snapshots. If the database went down first, check the recorded lease expiry and confirm the old instance has stopped. Wait for the lease to expire before restarting the replacement.

## Practice with the default Compose example

These PowerShell 7 commands cover the disposable disk-backed example only. Start from the original API checkout with the intended Compose project selected. Use a fresh private backup directory on an encrypted volume. The sample contains generated account passwords and private signing material. Use a dedicated shell. Never print or commit its contents.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$backup = Read-Host 'New absolute backup directory'
if (![IO.Path]::IsPathFullyQualified($backup) -or (Test-Path $backup)) { throw 'Choose a fresh absolute path.' }
New-Item -ItemType Directory -Path $backup | Out-Null
docker compose stop api
docker compose exec -T db pg_dump -U postgres -d boards -Fc -f /tmp/boards.dump
docker compose cp db:/tmp/boards.dump "$backup/boards.dump"
docker compose exec -T db rm /tmp/boards.dump
Copy-Item .community/compose -Destination "$backup/config" -Recurse
$state = docker inspect (docker compose ps -aq api) --format '{{range .Mounts}}{{if eq .Destination "/state"}}{{.Name}}{{end}}{{end}}'
if (!$state) { throw 'No Compose state volume.' }
docker run --rm --network none --mount "type=volume,src=$state,dst=/state,readonly" --mount "type=bind,src=$backup,dst=/out" --entrypoint tar postgres:18 -cpf /out/state.tar -C /state .
docker compose stop web identity db
```

For the trial, use a fresh checkout of the **same** revision and its sibling web client. Keep the old stack stopped as it uses the same loopback ports. Do not rerun the sandbox generator. The sample realm is regenerated from the original account file. That file cannot restore later changes to a real identity service.

```powershell
$env:COMPOSE_PROJECT_NAME = 'boards-restore-' + [guid]::NewGuid().ToString('N').Substring(0,8)
if (Test-Path .community) { throw 'Use an empty checkout.' }
New-Item -ItemType Directory .community | Out-Null
Copy-Item "$backup/config" -Destination .community/compose -Recurse
docker compose build api web
docker compose up -d --wait db identity web
docker compose create api
docker compose cp "$backup/boards.dump" db:/tmp/boards.dump
docker compose exec -T db pg_restore -U postgres -d boards --exit-on-error --single-transaction /tmp/boards.dump
docker compose exec -T db rm /tmp/boards.dump
$target = docker inspect (docker compose ps -aq api) --format '{{range .Mounts}}{{if eq .Destination "/state"}}{{.Name}}{{end}}{{end}}'
if (!$target -or $target -eq $state) { throw 'Expected a separate state volume.' }
docker run --rm --network none --mount "type=volume,src=$target,dst=/state" --mount "type=bind,src=$backup,dst=/in,readonly" --entrypoint tar postgres:18 -xpf /in/state.tar -C /state
docker run --rm --network none --mount "type=volume,src=$target,dst=/state,readonly" --mount "type=bind,src=$backup,dst=/in,readonly" --entrypoint tar postgres:18 -df /in/state.tar -C /state
docker compose up -d api
```

Keep the original and restored installations apart. Record the recovery project name. Wait for the [API readiness endpoint](http://127.0.0.1:51470/health/ready) to return HTTP 200 even if Compose already reports running containers. Then sign in, compare account IDs, default workspace IDs, memberships, row counts and content. Open a previous attachment, download a completed export before it expires, compare hashes, upload a new file and repeat after a restart. Confirm a second user cannot read the first user's files. Check at least one archived workspace. Test an upgrade and a second start against the copy. An explicit migration job must exit successfully before the API or workers start.

### Prove the keys and objects survived

* For a short rehearsal, request a one-item page from an account with at least two workspaces. Keep its protected next cursor private. After restoring, request the next page with that cursor under the same account, filters and ordering. The [cursor expires after 15 minutes](../src/KanbanTasker.Api/Paging/DataProtectionPageCursorCodec.cs). An expired cursor tells you nothing about key recovery. For a longer rehearsal, use a dedicated recovery probe that protects and unprotects synthetic data with the same application name, key store and test purpose. A new sign-in alone cannot show that the old key ring is readable.
* For an emulator with its own data volume, stop it after the API and before copying the volume. Restore the volume **before** starting the emulator. Keep the same image version and account settings for the first start. A snapshot of the API's `/state` volume alone omits the emulated blob payloads.
* For a remote bucket, verify the restored object data through the configured storage adapter as well as through the authenticated client. Use a separate destination and private credentials. Keep the original prefix and path style unless you have a verified object migration. Avoid a test configuration that silently reads from the original bucket.
* Repeat on another host before relying on machine recovery. Separate Compose projects on one host exercise new networks, volumes and containers, while sharing the operating system and Docker engine. Check that the backup's encryption method works on the recovery host before retiring the source.

## Changing providers

The application does not move objects automatically. The examples above only copy disk state. Extra volumes or external buckets require separate backups.

| Provider | Preserve |
|---|---|
| Local filesystem | Complete private root including provider marker, type, claim and lifecycle metadata |
| S3-compatible | Bucket, prefix, object bytes, metadata and matching persistent local index. Keep endpoint, region and path style consistent |
| Azure Blob | Private container, object content and headers, access configuration and encryption dependencies. Check CORS and delegation permissions independently |
| Azurite | Blob data volume, generated account configuration and the matching Compose overlay |

1. Pause all writers again. Inventory active objects, unexpired exports, feedback files and any pending cleanup. Record logical key, MIME type, size and SHA-256. Stop if a class of object cannot be accounted for.
2. Use a separate private destination. Have a migration client read via the source provider and write via the destination provider. Preserve logical keys. Use the export artifact creation and lease protocol for ZIPs. An S3 index alone contains no remote payloads.
3. Dry-run the complete manifest. Refuse conflicting content, missing source objects or changed records. Copy missing objects, read each back and compare length, type and hash. A repeated copy should produce zero new writes.
4. Compare the manifest with the database again. Start only the destination. Verify reads, exports, denials and new uploads from a client. Leave the original closed to writes.
5. If rollback becomes necessary after a write, pause again and reconcile additions, updates and deletions back to the old provider before redirecting traffic. Never silently discard writes by restoring a stale snapshot. For incompatible schema changes restore the matched application and data snapshot and reconcile newer writes separately.

### Implementing a transfer

Use the logical blob name stored by the application. The [disk and S3 adapters](../src/KanbanTasker.Api/Attachments/DiskStorage.cs) derive physical filenames from the logical name. The S3 adapter also records lengths and content types in a local index. A generic directory copy between different providers loses these relationships. Give each provider its own empty private root and preserve the original root during rollback.

For a paused installation, a transfer client should complete a read-only comparison of the entire manifest first. Require an exclusive destination and stop on any mismatch. This repository does not ship an automatic cross-provider copier.

| Operation | Application contract |
| --- | --- |
| Read and compare | Use [`IAttachmentStorage.OpenReadAsync`](../src/KanbanTasker.Application/Attachments/IAttachmentStorage.cs) and compare actual bytes, length, content type and SHA-256 on both sides. Treat only a confirmed missing object as eligible for copying. |
| Copy an attachment or feedback file | Use `IAttachmentStorage.WriteAsync` with the original key and content type. Reopen the destination and compare the full object. Include persisted feedback and active transfer state in the inventory. |
| Copy an unexpired workspace ZIP | Use [`IWorkspaceExportArtifactStorage`](../src/KanbanTasker.Application/Workspaces/IWorkspaceExportArtifactStorage.cs). Create the destination artifact, acquire a fresh lease, renew it during long copies and write with that lease. Keep the original job and artifact records. |
| Verify rollback | Add a file on the destination, pause again and repeat the comparison in reverse. Confirm that the new file and the original ZIP both open after returning to the previous provider. |

Reissue download links through the API after switching. Old transfer grants and provider URLs can still point at the original store. Keep the previous store private, block writes and allow outstanding links to expire before decommissioning it.

### Exercise a round trip with disposable data

Use one isolated installation and a migration client implementing the contracts above. Keep the same database, account identities and encryption keys through each switch. Use the [local sign-in example](../README.md#container-quick-start), [Azurite](development.md#blob-emulator) and [a private S3 test bucket](development.md#s3-compatible-storage). Keep each provider's configuration separate. Do not regenerate the sandbox between switches.

1. On disk, create one private task with a small text file, submit feedback with a PNG to a [local capture mailbox](hosting.md#verify-feedback-routing) and request a workspace export. Download the ZIP before it expires. Record all three files' lengths and hashes. For example, run `Get-FileHash -Algorithm SHA256 -LiteralPath ./example.zip` on a downloaded copy.
2. Pause writes and copy to Azurite. Repeat the comparison. Expect no additional writes. Sign back in through the web client, reload and compare the original file and the same export job's ZIP. Add a second file and a distinct feedback screenshot. Open the new link from the capture mailbox.
3. Repeat with S3 and its own empty metadata directory. Add a third file and screenshot. Pause again and reconcile back to disk. Check for existing identical files and conflicting objects before writing any additions.
4. On disk, verify all three task files, all retained screenshots and the original ZIP against the manifest. Sign in as the separate member. Confirm that requesting a new download link for the owner's attachment fails. A previously issued signed URL does not test workspace authorization.
5. Take a fresh backup of the reconciled installation. [Restore to separate volumes](#practice-with-the-default-compose-example), verify the key ring and repeat the owner and member checks. Only use this small trial to validate the file classes it exercised. Test interrupted uploads, outstanding deletions and large exports separately if applicable.

# Working on Kanban Tasker

Start with the [architecture and project map](docs/architecture.md). Follow its dependency boundaries and the existing practices in the nearest implementation and tests. Read [CONTRIBUTING.md](CONTRIBUTING.md) before preparing a change.

## Trace the affected behavior

- For an API change, follow the controller into the application service and repository. Keep identity, access and workspace membership checks distinct. Preserve compatibility with existing clients when changing shared contracts.
- For Windows, trace the view model through both Local SQLite and the Cloud API client. Local work must remain usable offline. A checkout callback requires server confirmation before access changes.
- For schema changes, update the affected provider migrations and test both a clean install and an upgrade. Attachments have separate metadata and payloads. Verify that the saved file opens after a reload.
- For settings, update the [configuration reference](docs/configuration.md) and check the affected [installation profiles](docs/installation-profiles.md). Keep generated settings, credentials, local databases and signing files out of Git.

## Verify the change

- Use [local development](.agents/skills/kanban-local-development/SKILL.md) for API builds, unit tests and Windows Local or Cloud behavior.
- Use [self-hosting](.agents/skills/kanban-self-hosting/SKILL.md) for independent installation, Compose variants and cross-client acceptance.
- Use [MCP testing](.agents/skills/kanban-mcp-testing/SKILL.md) for a real agent connection, consent, workspace access and disconnection.

Add a regression test for a fix. The solution tests and the [Windows build](docs/windows.md) are separate checks. Report which profiles, databases and client modes you exercised and which need follow-up.

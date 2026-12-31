---
name: kanban-mcp-testing
description: Test the Kanban Tasker MCP endpoint, agent registration, browser consent, workspace isolation, optional writes and revocation on a disposable API.
---

# Test an agent connection

Start with the [operator setup](../../../docs/mcp-setup.md) and [agent guide](../../../docs/mcp.md). Windows Local mode has no MCP server. The ordinary HTTP Compose example leaves MCP disabled.

## Prepare a read-only test

1. Run these checks from the repository root with the [selected SDK](../../../global.json).

   ~~~sh
   dotnet test src/KanbanTasker.Mcp.Tests -c Release
   dotnet test src/KanbanTasker.Api.Tests -c Release
   dotnet test src/KanbanTasker.Application.Tests -c Release
   ~~~

2. Use a disposable PostgreSQL database and trusted HTTPS origins for the API and React. Set `Features:McpEnabled`, `Mcp:Enabled` and `Mcp:OAuthEnabled` as described in the setup guide. Verify the separate MCP migration history. Keep signing keys, database credentials and the recovery epoch outside the client.
3. Register one reviewed read-only client using the operator example. Check that repeating the example refuses the existing ID. Use two synthetic workspaces accessible to the same signed-in user. Use a normal provider login. A development shortcut cannot approve access.
4. For the example loopback addresses, verify discovery without skipping certificate checks.

   ~~~sh
   curl -fsS https://127.0.0.1:51470/.well-known/oauth-protected-resource/mcp
   curl -fsS https://127.0.0.1:51470/.well-known/oauth-authorization-server
   ~~~

   Match the issuer, resource, callback and client ID exactly. A working discovery document alone does not demonstrate tool access.

## Exercise the grant

- Expect HTTP 401 from an unauthenticated tool request. Use a Streamable HTTP test client with authorization code, PKCE S256, the exact resource and `kanban.read`. Approve one workspace in the browser.
- Run `initialize` and `tools/list`. Expect only `list_workspaces`, `list_boards`, `get_board`, `search_tasks` and `get_task`. Call `list_workspaces` with `{}` and check that only the selected workspace appears. Verify that a known task in the other test workspace is inaccessible.
- If testing the permission picker, start a separate authorization using `kanban.connect` alone. Check the effective grant after consent.
- [Disconnect the test app](../../../docs/mcp.md#verify-access-and-disconnect) while the token is still valid. Disable automatic reauthentication in the harness. A fresh tool request using that token should receive HTTP 401.

For a write change, use a separate registration with the specific [write scopes](../../../docs/mcp.md#what-an-agent-can-do) and fresh consent. Use only synthetic tasks. Test stale versions and retry a single operation with identical input and the same operation key. Verify a single effect and confirm the read-only client still has no write tools.

Report the revision, sign-in method, granted scopes, tool counts and observed statuses. Distinguish protocol tests from an external agent run. Omit user content, cookies, tokens, authorization URLs and raw traces.

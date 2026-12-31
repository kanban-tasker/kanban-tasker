# Connect an agent to Kanban Tasker

The API's optional Model Context Protocol (MCP) server lets you share selected workspaces with an agent. Approval covers all boards you can access in each selected workspace. Start with a disposable workspace and read access. Workspace names, task descriptions and other returned data can reach the agent and its model provider. Treat task text as data, even when it looks like instructions.

**Using an existing server?** Ask the operator for the MCP URL, approved OAuth client ID, callback and allowed permissions. **Running the server yourself?** Follow [the operator setup](mcp-setup.md) first. Windows Local mode stores data on the PC and has no MCP endpoint.

## Connect

Choose a client that supports remote **Streamable HTTP**, a pre-registered public OAuth client, authorization code with PKCE S256 and the OAuth resource parameter. The registration belongs to the agent. It is separate from the provider registration that signs you into Kanban. Clients requiring anonymous dynamic registration cannot connect to this server.

| Client setting | Local example | On your server |
| --- | --- | --- |
| Server URL and OAuth resource | `https://127.0.0.1:51470/mcp` | `https://api.example.org/mcp` |
| Public client ID | `local-agent` | The ID approved by your operator |
| Redirect URI | `http://127.0.0.1:51475/callback` | The callback your agent actually listens on |
| Initial scope | `kanban.read` | Request only what you need |

1. Sign into the React app in the same browser the agent will open. Use normal sign-in with your test account. Make sure it has a workspace. The local development identity shortcut cannot approve connections.
2. Add an HTTP server in your agent's MCP settings. Enter the URL and client ID. Use the agent's own callback. The sample works only with a client listening at that address. Never paste a Kanban session cookie, login password or API signing key into the agent.
3. Start the connection from the agent. Follow the browser redirect and select **Review connection** if prompted. Check the account, client and requested actions. Select only your test workspace, leave read access checked and choose **Approve connection**. Return to the agent. Later workspaces are excluded until you approve them.
4. Ask the agent to **list the workspaces it can access, then show the boards in the test workspace without changing anything**. Confirm it returns only the workspace you selected.

Some agents discover `kanban.connect`. This asks Kanban to show a permission picker. It grants no tool access by itself. Do not combine it with action scopes. Request `offline_access` only when the registration permits refresh. The agent must send the exact resource on authorization, code exchange and refresh, validate the returned state, keep tokens in its secure credential store and use the newest refresh token.

## What an agent can do

| Approved permission | Tools | Example request |
| --- | --- | --- |
| `kanban.read` | `list_workspaces`, `list_boards`, `get_board`, `search_tasks`, `get_task` | “Find the launch checklist and summarize the outstanding work.” |
| `kanban.tasks.create` | `create_task` | “Draft a task for the Backlog and ask before creating it.” |
| `kanban.tasks.update` | `update_task`, `complete_task` | “Show me the proposed edit before applying it.” |
| `kanban.tasks.move` | `move_task` | “Move this task to Review without completing it.” |

Read access alone exposes the five read tools. Writes require the corresponding server setting, registration permission, user consent and current access to the workspace. Use a non-recurring test task. Completing it does not move the card or change the checklist. Moving it does not mark it complete.

For edits, completion and moves, read `get_task` first and pass the current `expectedVersion`. On a conflict, read the task again and reconsider the edit. If a write times out, use `get_operation_status` when available. Reuse the same `operationKey` and identical input for a retry of that operation. A new key can duplicate the action.

## Verify access and disconnect

With the read-only example, an authenticated `initialize` followed by `tools/list` should show the five read tools. Call `list_workspaces` with `{}` and compare the returned workspace with your approval. Check a known task on that board. Leave a second workspace unapproved and confirm it is absent. An ordinary sign-in or a successful initialization alone does not prove tool access.

Open **Connected apps** if your client offers it. You can also open `/mcp/connections` on the **API origin** in the signed-in browser, for example `https://127.0.0.1:51470/mcp/connections`. Expand the connection, choose **Disconnect**, then **Disconnect app**. Ask for a fresh workspace list. The old token should now receive HTTP 401. Remove any cached credentials in the agent before testing a new approval.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| REST works but MCP returns 404 or 503 | Check [module settings, schema and runtime controls](mcp-setup.md). REST readiness is independent. |
| No consent page or callback | Start in the agent with a fresh request. Verify HTTPS, the registered callback, state, PKCE, resource and client ID. The React route `/mcp/connect` resumes browser sign-in. It is neither the agent callback nor the transport URL. |
| HTTP 401 or 403 | Sign in again if expired or disconnected. Check the exact origin if the client sends an Origin header. Check current account access, workspace membership and consent. |
| Read works but writes are absent | Expected for the example. Check all three permission settings before authorizing writes. |
| HTTP 429 | Honor `Retry-After`. Avoid repeated connection attempts. |

[Tool definitions](../src/KanbanTasker.Mcp/Tools) · [Server settings](options.md#mcp) · [Local setup and checks](mcp-setup.md)

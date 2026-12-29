using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;

namespace KanbanTasker.Api.Mcp.Consent;

internal static class McpConnectionsPage
{
    public static Task WriteAsync(HttpContext http, ConnectedAppPage page, string csrf, string resource, string? cursorId)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        var config = JsonSerializer.Serialize(new { page, csrf }, JsonSerializerOptions.Web);

        var cursorLink = string.Empty;
        if (cursorId is not null)
        {
            var entry = JsonSerializer.Serialize(new { url = resource, auth = new {
                CLIENT_ID = cursorId, scopes = new[] { Authentication.McpConnectionConsent.Scope, "offline_access" } } });
            var encoded = Uri.EscapeDataString(Convert.ToBase64String(Encoding.UTF8.GetBytes(entry)));
            cursorLink = $"<a class=\"install\" href=\"https://cursor.com/install-mcp?name=kanban-tasker&amp;config={encoded}\">Add to Cursor Desktop</a>";
        }
        return http.Response.WriteAsync($$"""
            <!doctype html>
            <html lang="en"><head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Connected apps — Kanban Tasker</title>
              <style nonce="{{nonce}}">
                {{McpPageTheme.Styles}}
                .row { overflow: clip; }
                .row summary { display: grid; grid-template-columns: 1fr auto 1rem; align-items: center; gap: 1rem;
                  padding: 1rem 1.25rem; list-style: none; }
                .row summary::-webkit-details-marker { display: none; }
                .row summary::after { content: ''; width: .45rem; height: .45rem; border: solid currentColor;
                  border-width: 0 1.5px 1.5px 0; transform: rotate(45deg); justify-self: center; }
                .row[open] summary::after { transform: rotate(225deg); }
                .row summary:focus-visible { outline-offset: -4px; }
                .app { display: block; font-size: 1.12rem; font-weight: 650; }
                .metadata { display: block; margin-top: .2rem; color: var(--muted); font-size: .88rem; }
                .chip { font-size: .8rem; font-weight: 650; background: var(--soft); color: var(--muted);
                  padding: .2rem .65rem; border-radius: 2rem; }
                .chip.active { color: var(--good); background: var(--good-bg); }
                .detail { border-top: 1px solid var(--line); }
                .detail h2 { margin: 0 0 .4rem; }
                .columns { display: grid; grid-template-columns: repeat(auto-fit,minmax(min(14rem,100%),1fr)); gap: 1rem; }
                ul { margin: 0; padding-left: 1.25rem; }
                li { margin: .25rem 0; }
                .dates { margin: 1.25rem 0 0; display: flex; flex-wrap: wrap; gap: .7rem 1.5rem; }
                dt { color: var(--muted); font-size: .84rem; }
                dd { margin: 0; font-size: .9rem; }
                .disconnect { border-top: 1px solid var(--line); padding-top: 1rem; margin-top: 1rem; }
                .disconnect p { margin: 0 0 .8rem; }
                #more { margin-top: 1rem; }
                .setup { padding: 1rem 1.25rem; }
                .setup summary { font-weight: 650; }
                .setup code { user-select: all; }
                .install { display: inline-block; margin-top: .5rem; color: var(--accent); }
                @media (max-width: 420px) { .row summary { gap: .4rem; padding: .85rem; } }

              </style>
            </head><body><main>
              {{McpPageTheme.Brand}}
              <h1>Connected apps</h1>
              <p class="intro">Manage the apps you’ve authorized to access your Kanban workspaces. Select a connection to review its access.</p>
              <p id="message" class="notice" role="status" aria-live="polite"></p>
              <section id="connections" aria-label="Your app connections"></section>
              <button id="more" type="button" hidden>Load more connections</button>
              <details class="panel setup"><summary>Connect an editor</summary>
                <p>In VS Code, add an HTTP MCP server using this URL.</p>
                <code>{{WebUtility.HtmlEncode(resource)}}</code>
                <div>{{cursorLink}}</div>
              </details>
              <noscript>Enable JavaScript to manage connections securely with your session token.</noscript>
              <script nonce="{{nonce}}">
                const config = {{config}};
                const list = document.getElementById('connections');
                const message = document.getElementById('message');
                const more = document.getElementById('more');
                const scopes = {
                  'kanban.read': 'Read boards and tasks',
                  'kanban.tasks.create': 'Create tasks',
                  'kanban.tasks.update': 'Edit and complete tasks',
                  'kanban.tasks.move': 'Move tasks',
                  'offline_access': 'Continuing access'
                };

                function text(parent, tag, value) {
                  const element = document.createElement(tag);
                  element.textContent = value;
                  parent.append(element);
                  return element;
                }

                const statusLabels = { active: 'Active', expired: 'Expired', disconnected: 'Disconnected' };

                function connectionRow(item) {
                  const row = document.createElement('details');
                  row.className = 'panel row';
                  const summary = document.createElement('summary');
                  row.append(summary);
                  const heading = document.createElement('span');
                  summary.append(heading);
                  text(heading, 'span', item.clientName).className = 'app';
                  const count = item.workspaces.length;
                  const lastUse = item.lastUsedAt ? 'Last used ' + new Date(item.lastUsedAt).toLocaleDateString() : 'Not used yet';
                  text(heading, 'span', count + (count === 1 ? ' workspace' : ' workspaces') + ' · ' + lastUse).className = 'metadata';
                  const badge = text(summary, 'span', statusLabels[item.status] ?? 'Unknown');
                  badge.className = item.status === 'active' ? 'chip active' : 'chip';
                  const detail = document.createElement('div');
                  detail.className = 'padded detail';
                  row.append(detail);
                  const columns = document.createElement('div');
                  columns.className = 'columns';
                  detail.append(columns);
                  addList(columns, 'Workspaces', item.workspaces.map(workspace => workspace.name === null
                    ? 'Workspace no longer accessible' : workspace.name + ' (ID ' + workspace.id + ')'));
                  addList(columns, 'Permissions', item.scopes.map(scope => scopes[scope] ?? 'Unknown permission'));
                  const dates = document.createElement('dl');
                  dates.className = 'dates';
                  detail.append(dates);
                  for (const [label, date] of [['Connected', item.createdAt], ['Last used', item.lastUsedAt], ['Expires', item.expiresAt]]) {
                    const pair = document.createElement('div');
                    dates.append(pair);
                    text(pair, 'dt', label);
                    text(pair, 'dd', date ? new Date(date).toLocaleString() : 'Not used yet');
                  }
                  if (item.status === 'active') addDisconnect(detail, item, badge, summary);
                  return row;
                }

                function addList(parent, title, values) {
                  const group = document.createElement('section');
                  parent.append(group);
                  text(group, 'h2', title);
                  const list = document.createElement('ul');
                  group.append(list);
                  for (const value of values) text(list, 'li', value);
                }

                function addDisconnect(detail, item, badge, summary) {
                  const area = document.createElement('div');
                  area.className = 'disconnect';
                  detail.append(area);
                  const open = text(area, 'button', 'Disconnect');
                  open.className = 'danger';
                  const confirm = document.createElement('div');
                  confirm.hidden = true;
                  area.append(confirm);
                  text(confirm, 'p', 'Disconnect ' + item.clientName + '? This stops future access for this connection. Data already received and completed actions are kept.');
                  const actions = document.createElement('div');
                  actions.className = 'actions';
                  confirm.append(actions);
                  const cancel = text(actions, 'button', 'Keep connected');
                  const revoke = text(actions, 'button', 'Disconnect app');
                  revoke.className = 'danger';
                  open.onclick = () => {
                    open.hidden = true;
                    confirm.hidden = false;
                    cancel.focus();
                  };
                  cancel.onclick = () => {
                    confirm.hidden = true;
                    open.hidden = false;
                    open.focus();
                  };
                  revoke.onclick = async () => {
                    revoke.disabled = cancel.disabled = true;
                    try {
                      const response = await fetch('/mcp/connections/disconnect', {
                        method: 'POST', credentials: 'same-origin', redirect: 'error',
                        headers: { 'X-Kanban-Csrf': config.csrf },
                        body: new URLSearchParams({ connection: item.connectionId })
                      });
                      if (!response.ok) throw new Error();
                      badge.textContent = 'Disconnected';
                      badge.className = 'chip';
                      area.remove();
                      summary.focus();
                      message.textContent = item.clientName + ' disconnected. Your other connections and Kanban sign-in stay active.';
                    } catch {
                      revoke.disabled = cancel.disabled = false;
                      message.textContent = 'Could not confirm disconnection. Refresh to see the current status.';
                    }
                  };
                }

                function append(page) {
                  for (const item of page.items) list.append(connectionRow(item));
                  config.page.nextAfter = page.nextAfter;
                  more.hidden = page.nextAfter === null;
                  if (!list.childElementCount) message.textContent = 'You have no connected apps. To connect one, start from an app such as ChatGPT or Cursor and choose Kanban Tasker.';
                }

                more.addEventListener('click', async () => {
                  more.disabled = true;
                  try {
                    const query = new URLSearchParams({ after: config.page.nextAfter });
                    const response = await fetch('/mcp/connections/list?' + query, { credentials: 'same-origin', redirect: 'error' });
                    if (!response.ok) throw new Error();
                    append(await response.json());
                  } catch {
                    message.textContent = 'Could not load more connections. Try again or refresh this page.';
                  } finally {
                    more.disabled = false;
                  }
                });

                append(config.page);
              </script>
            </main></body></html>
            """, http.RequestAborted);
    }
}

using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using KanbanTasker.Application.DelegatedAccess;

namespace KanbanTasker.Api.Mcp.Consent;

internal static class McpConsentPage
{
    public static void SetPrivacyHeaders(HttpResponse response)
    {
        response.Headers.CacheControl = "no-store";
        response.Headers["Referrer-Policy"] = "no-referrer";
        response.Headers["X-Content-Type-Options"] = "nosniff";
        response.Headers["X-Frame-Options"] = "DENY";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
    }

    public static Task WriteAsync(HttpContext http, string client, string? account, string handle, string csrf,
        IEnumerable<string> scopes, DelegatedWorkspaceChoicePage workspaces, Uri validatedRedirectUri, Uri workspaceSetupUri)
    {
        // Show the validated destination in ASCII to avoid visually confusable IDN labels.
        var redirectHost = validatedRedirectUri.IdnHost;
        var localWarning = validatedRedirectUri.IsLoopback
            ? "<p>A local callback cannot verify which app is listening on your device. Approve only if you started this connection in the app you trust.</p>"
            : string.Empty;
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        http.Response.Headers.ContentSecurityPolicy = $"default-src 'none'; script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; connect-src 'self'; img-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        http.Response.ContentType = "text/html; charset=utf-8";
        var permissions = string.Join("", scopes.Select(scope => $"""
            <label><input type="checkbox" name="scopes" value="{E(scope)}" {(scope == DelegatedScopes.Read ? "checked" : "")}> {E(ScopeLabel(scope))}</label>
            """));
        var choices = string.Join("", workspaces.Items.Select(workspace => $"""
            <label><input type="checkbox" name="workspaces" value="{workspace.Id}"> {E(workspace.Name)}</label>
            """));
        var emptyWorkspaces = workspaces.Items.Count == 0
            ? $"""
              <p>No workspaces are available to connect. Open Kanban Tasker with the same account to set up a workspace, then start a new connection from your app.</p>
              <a class="setup-link primary" href="{E(workspaceSetupUri.AbsoluteUri)}" target="_blank" rel="noopener noreferrer">Open Kanban Tasker <span>(new tab)</span></a>
              """
            : string.Empty;
        var configuration = JsonSerializer.Serialize(new { handle, csrf, client, nextAfter = workspaces.NextAfter });

        return http.Response.WriteAsync($$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>Connect an app — Kanban Tasker</title>
              <style nonce="{{nonce}}">
                {{McpPageTheme.Styles}}
                .setup-link { display: inline-block; margin: .25rem 0; padding: .55rem 1rem; border: 1px solid transparent; border-radius: .55rem; font-weight: 600; text-decoration: none; }
                .setup-link span { font-weight: 400; }
                main { max-width: 45rem; }
                .picker { padding: 1.15rem 1.35rem; }
                fieldset { border: 0; padding: 0; margin: 0; min-width: 0; }
                fieldset + fieldset { border-top: 1px solid var(--line); margin-top: 1.25rem; }
                fieldset + fieldset legend { float: left; width: 100%; padding-top: 1rem; }
                legend { padding: 0; margin-bottom: .45rem; }
                label { clear: both; display: flex; align-items: baseline; gap: .65rem; padding: .55rem .35rem; cursor: pointer; }
                label:hover { background: var(--soft); border-radius: .4rem; }
                input { flex: none; accent-color: #2563eb; width: 1.05rem; height: 1.05rem; margin: 0; }
                .policy, .details { font-size: .9rem; color: var(--muted); }
                .details { margin: .85rem 0; }
                .details summary { width: fit-content; color: var(--accent); }
                .decision h2 { margin: 0 0 .35rem; }
                .decision .actions { margin-top: 1rem; }
                #message:focus { outline-offset: 4px; }
              </style>
            </head>
            <body><main>
              {{McpPageTheme.Brand}}
              <h1>Connect {{E(client)}} to Kanban Tasker</h1>
              <p>Signed in as <strong>{{E(account ?? "your Kanban account")}}</strong>.</p>
              <p class="intro">Continue only if you started this request in {{E(client)}}. The app and its AI provider can receive data from the workspaces you choose and perform the actions you approve.</p>
              <details class="details"><summary>Connection details and safety</summary>
                <p>Callback hostname: <strong>{{E(redirectHost)}}</strong>.</p>
                <p>Only connect an app you trust. A public client ID does not verify the software running on your device.</p>
                {{localWarning}}
              </details>
              <form id="consent">
                <div class="panel picker"><fieldset><legend>Workspaces you can access</legend><div id="workspaces">{{choices}}</div>
                  {{emptyWorkspaces}}
                  <button type="button" id="more" {{(workspaces.NextAfter is null ? "hidden" : "")}}>Load more workspaces</button>
                  <p class="policy">Choose at least one workspace, up to 100. Future workspaces are not included automatically.</p>
                </fieldset>
                <fieldset><legend>Permissions</legend>
                  <p class="policy">Choose what {{E(client)}} can do in the selected workspaces. Only checked permissions will be granted.</p>
                  {{permissions}}
                </fieldset></div>
                <p class="policy">Connections expire after 90 days, or 30 days without use. You can disconnect later. Apps keep data they already received.</p>
                <div class="panel padded decision"><h2>Review your selection</h2>
                <p id="selection" aria-live="polite">Choose a workspace to continue.</p>
                <div class="actions">
                <button type="submit" class="primary" id="approve" name="decision" value="approve" disabled>Approve connection</button>
                <button type="submit" name="decision" value="decline">Decline</button>
                </div></div>
                <p id="message" class="notice" tabindex="-1" role="status" aria-live="polite"></p>
              </form>
              <noscript>JavaScript is required to send the session security token. No connection has been approved.</noscript>
              <script nonce="{{nonce}}">
                const config = {{configuration}};
                const form = document.getElementById('consent');
                const message = document.getElementById('message');
                const more = document.getElementById('more');
                const approve = document.getElementById('approve');
                let decisionSent = false;

                function updateApprovalAvailability() {
                  const selectedNames = group => Array.from(form.querySelectorAll('input[name="' + group + '"]:checked'),
                    input => input.closest('label').textContent.trim());
                  const workspaces = selectedNames('workspaces');
                  const permissions = selectedNames('scopes');
                  const hasTaskPermission = form.querySelector('input[name="scopes"]:checked:not([value="offline_access"])');
                  approve.disabled = decisionSent || !workspaces.length || workspaces.length > 100 || !hasTaskPermission;
                  const selection = document.getElementById('selection');
                  if (!workspaces.length) selection.textContent = 'Choose a workspace to continue.';
                  else if (workspaces.length > 100) selection.textContent = 'Choose up to 100 workspaces.';
                  else if (!hasTaskPermission) selection.textContent = 'Choose a board or task permission to continue.';
                  else selection.textContent = config.client + ' will have access to ' + workspaces.join(', ') + '. Permissions: ' + permissions.join('; ') + '.';
                }
                form.addEventListener('change', updateApprovalAvailability);

                form.addEventListener('submit', async event => {
                  event.preventDefault();
                  const decision = event.submitter?.value;
                  if (decisionSent || (decision !== 'approve' && decision !== 'decline')) return;
                  if (decision === 'approve' && !form.querySelector('input[name="workspaces"]:checked')) {
                    message.textContent = 'Choose at least one workspace before approving this connection.';
                    return;
                  }
                  if (decision === 'approve' && approve.disabled) return;
                  const body = new URLSearchParams(new FormData(form));
                  body.set('decision', decision);
                  body.set('kanban_request', config.handle);
                  decisionSent = true;
                  form.querySelectorAll('button, input').forEach(control => control.disabled = true);
                  message.textContent = 'Checking your connection…';
                  let redirect;
                  try {
                    const response = await fetch('/connect/authorize', {
                      method: 'POST', credentials: 'same-origin', redirect: 'error',
                      headers: { 'X-Kanban-Csrf': config.csrf }, body
                    });
                    const result = await response.json();
                    if (!response.ok || typeof result.redirect !== 'string' || !result.redirect) {
                      throw new Error('This connection could not be completed. Start a new connection from your app.');
                    }
                    redirect = result.redirect;
                  } catch {
                    message.textContent = 'This connection could not be completed. Start a new connection from your app.';
                    return;
                  }
                  message.textContent = decision === 'approve'
                    ? 'Approved. Return to ' + config.client + ' to finish connecting.'
                    : 'Declined. Return to ' + config.client + '.';
                  form.querySelector('.decision').hidden = true;
                  form.querySelector('.picker').hidden = true;
                  message.focus();
                  window.location.assign(redirect);
                });

                more.addEventListener('click', async () => {
                  more.disabled = true;
                  try {
                    const query = new URLSearchParams({ kanban_request: config.handle, after: String(config.nextAfter) });
                    const response = await fetch('/mcp/consent/workspaces?' + query, { credentials: 'same-origin' });
                    if (!response.ok) throw new Error();
                    const page = await response.json();
                    if (decisionSent) return;
                    for (const workspace of page.items) {
                      const label = document.createElement('label');
                      const input = document.createElement('input');
                      input.type = 'checkbox';
                      input.name = 'workspaces';
                      input.value = String(workspace.id);
                      label.append(input, document.createTextNode(' ' + workspace.name));
                      document.getElementById('workspaces').append(label);
                    }
                    config.nextAfter = page.nextAfter;
                    more.hidden = page.nextAfter === null;
                  } catch {
                    if (!decisionSent) message.textContent = 'Could not load more workspaces. Try again or reconnect.';
                  } finally {
                    more.disabled = decisionSent;
                  }
                });
              </script>
            </main></body></html>
            """, http.RequestAborted);
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);

    private static string ScopeLabel(string scope) => scope switch
    {
        DelegatedScopes.Read => "Read boards and tasks",
        DelegatedScopes.CreateTask => "Create tasks",
        DelegatedScopes.UpdateTask => "Edit and complete tasks",
        DelegatedScopes.MoveTask => "Move tasks between existing columns and boards",
        "offline_access" => "Allow continuing access without signing in each time",
        _ => "Unsupported permission"
    };
}

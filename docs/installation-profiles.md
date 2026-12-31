# Installation profiles and client acceptance

The server selects its installation policy at startup. Build the API once and configure each installation privately. Keep the database, token keys, data protection ring, client origins and authentication registrations separate. Start with the [worked example](hosting.md#example-settings) and [configuration reference](configuration.md).

| Installation__Profile | Billing__Enabled | Access and user interface |
| --- | --- | --- |
| SelfHosted | false | Allowlisted OIDC or direct providers. No subscription, plan quota or payment UI. Preserve roles, membership checks, storage safety limits and explicit operator limits. |
| SelfHostedWithBilling | true | Same login choices. Independent Billing catalog with explicit entitlements, caps and service credentials. No managed quota fallback. |
| Managed | true | Hosted login providers, Billing checks, Free and paid plans, credits, payment management and restore remain part of the product. |

The installation profile is independent of the ASP.NET Core environment. For older local settings, replace `Community` with `SelfHosted` or `CommunityWithBilling` with `SelfHostedWithBilling` only in `Installation:Profile`. Keep package identities, redirects, key-ring names, settings namespaces and database names stable. The [Windows package](windows.md) still uses its established callback scheme.

## Choosing a login service

| Installation | What the user sees | What to configure |
| --- | --- | --- |
| Windows Local only | Local boards with no sign-in | Use [Local only](windows.md#run-only-on-this-device). No identity server is required. |
| SelfHosted or SelfHostedWithBilling with OIDC | One single sign-on button, followed by the issuer's page | Select OIDC on the server and every client. A broker can offer its own provider choices. |
| SelfHosted or SelfHostedWithBilling with direct providers | Buttons for the providers enabled on that client | Select Providers on the API and the corresponding direct mode on each client. Register each client and callback under your own provider accounts. |
| Managed | The publisher's configured provider buttons | Match each environment to its reviewed client registration and installed package signature. Keep the server credentials and Billing configuration in the matching environment. |

Account creation and sign-in still require the server's identity and admission checks in either independent mode. A valid sign-in does not give administrator privileges. Client configuration only selects which flows to offer. Test the [operator application](development.md) separately with an operator and an ordinary member.

The local walkthrough starts Keycloak as a disposable OpenID Connect provider. Its sign-in page at `127.0.0.1:51471/realms/boards/...` belongs to the local demo. Use only the generated test accounts there. The realm runs in development mode and is recreated from the example when the container is replaced. Do not expose that example to the internet.

For a lasting installation, choose the default `Authentication__Mode=Oidc` with one compatible OpenID Connect issuer, or choose `Providers` below. You can use an existing service without installing Keycloak. With OIDC, both self-hosted profiles use the same browser-based login flow. Configure `Authentication__Oidc__Authority`, `ClientId`, `ClientSecret` if required, `ApiOrigin` and `WebOrigin` under the same section. Allow the exact web origin in CORS. Register the API origin followed by `/signin-oidc` as the redirect. Keep secrets on the server. Use HTTPS outside the disposable loopback demo.

- Verify discovery and issuer matching, authorization code with PKCE, query response mode, the login prompt and the requested scopes. The ID token must contain a stable subject, an email and a true `email_verified` claim. Also configure the installation's email allowlist. An email address alone is insufficient.
- For several login choices use an identity provider that brokers them. For example, [Keycloak's guide](https://www.keycloak.org/docs/latest/server_admin/index.html#_identity_broker) describes Google and Microsoft registrations. Configure each registration at the broker using the operator's identifiers and its own callback. Verify the resulting claims before admitting users. Apple requires an Apple-compatible integration and [its own web setup](https://developer.apple.com/help/account/capabilities/configure-sign-in-with-apple-for-the-web/). The demo tests only the local issuer.
- OIDC exposes a single sign-in choice. Enabling Billing does not select those providers. Admin operator access is configured separately. Plan an identity migration before replacing a live issuer. Back up the identity database as well as application data. A matching email does not transfer a user's identity.

### Direct provider registrations

You can run the API without Keycloak. Use the same image and select `Authentication__Mode=Providers` on either independent profile. Omit the OIDC authority. Enable only the providers your installation owns. Keep the environment email allowlist, CORS, browser session origins and private session keys configured. Use a unique API origin and identity registrations for each installation. Never change the authority of an existing installation in place without planning how existing users will retain access.

Set `Installation__ApiOrigin=https://api.boards.example.invalid` to the externally reachable API origin for disk and S3 attachment and export transfers. Use the origin alone, without a path or trailing slash. Existing OIDC installations can continue using `Authentication__Oidc__ApiOrigin`. Set `Cors__AllowedOrigins__0=https://boards.example.invalid` for the exact web origin. Browser sessions inherit this list unless you set `Authentication__BrowserSessions__AllowedOrigins__0` and any additional entries separately. Use your own hosts in place of these examples.

| Provider | API configuration | Where users return |
| --- | --- | --- |
| Microsoft | Set `Authentication__Microsoft__Enabled=true`. Set `AzureAd__Instance=https://login.microsoftonline.com/`, `AzureAd__TenantId` and `AzureAd__ClientId` for your API. Use a nonempty GUID for the client. The tenant must be a GUID, `common`, `organizations` or `consumers`. Use its exact audience if `AzureAd__Audience` is set. Register each client separately and grant the API's delegated `access_as_user` permission. | Register each platform's redirect with Microsoft. Admin operator access is separate. An Admin-only registration never enables end-user Microsoft sign-in. |
| Google | Set `Authentication__Google__Enabled=true`. Under `Authentication__Google`, supply `ServerClientId` and the applicable `AllowedAuthorizedPartyClientIds` array. The React credential flow uses the server client ID. Register the native clients and list their authorized parties. Google sign-in on Apple devices sends an authorization code. Set `Authentication__Google__ServerClientSecret` on the API for that exchange and for Windows browser redirects. Windows also needs `CallbackUrl`, `DefaultReactReturnUrl` and exact `AllowedReturnUrls`. Keep the secret out of browser and native settings. | Register the API's `/api/v1/auth/google/callback`. For Windows allow `kanban-community://auth/google`. |
| Apple | Set `Authentication__AppleSignIn__Enabled=true`. Under `Authentication__AppleSignIn`, supply `TeamId`, `ClientId` (Services ID), `KeyId`, `PrivateKey`, `CallbackUrl`, `DefaultReactReturnUrl` and exact `AllowedReturnUrls`. Set `BundleId` for native Apple sign-in and revocation. | Register HTTPS `/api/v1/auth/apple/callback` on the API. Allow the web origin's `/auth/callback` and `/account` for the relevant flows. Keep `WinUiReturnUrl` set to `kanban-community://auth/apple` and leave `AllowedReturnUrlPrefixes` empty. Use the exact `kanban-community://auth/apple-link` callback for linking when applicable. Android requires a verified HTTPS App Link at `/mobile/callback` and a per-attempt state. |

Use indexed environment variables for arrays, for example `Authentication__Google__AllowedReturnUrls__0`. Keep all provider secrets on the API host. The apps need only public IDs, the correct endpoints and registered callbacks. Don't enable a platform until you have tested its redirect, a fresh login, cancellation, reload, account switch, logout and removal using your own sandbox registration. The loopback demo cannot prove external provider approval or callback ownership.

#### Direct loopback rehearsal

Use Docker Compose with support for `!reset` and `!override`. Start with unused loopback ports and a fresh sandbox. Keep the default demo in a separate project with its own database.

1. Run `./tools/New-LocalSandbox.ps1 -Compose` once. Copy the generated private `.community/compose/appsettings.Local.json` to `.community/compose/providers.json`. Keep the original file. Remove the entire `Authentication.Oidc` section from the copy, set `Installation.ApiOrigin` to `http://127.0.0.1:51470` and set `Authentication.Mode` to `Providers`. Configure the provider sections above and replace the example allowed emails with your test accounts. Use a dedicated sandbox registration.
2. In `.community/compose/browser.env` set the enabled flags and corresponding **public** IDs and scopes from the React guide. For example Google alone uses `VITE_GOOGLE_SIGN_IN_ENABLED=true` and `VITE_GOOGLE_CLIENT_ID` matching the API's server client ID. Set `BOARDS_WEB_DIR` if needed. The web origin is `http://127.0.0.1:51472`. Providers requiring verified HTTPS callbacks still require a separate operator-owned HTTPS test environment.
3. Run `docker compose -p boards-direct --env-file .community/compose/browser.env -f compose.yaml -f compose/providers.yaml up --build -d`. Only PostgreSQL, the API and React start. Rebuild React after changing client IDs. Use the same command with `down` in place of `up --build -d` to stop this project while retaining data.
4. The settings copy starts with Billing disabled. To connect an existing independent Billing service, use the connected profile and a reachable Billing HTTPS origin with its own credentials as described below. The [Billing and blob demos](development.md#optional-compose-examples) share Keycloak's network. Use them only with the default OIDC walkthrough.

For Windows put public overrides in the package's local `KanbanTaskerCommunity/appsettings.Local.json` outside the checkout. Include the operator's own HTTPS API and web origins. For example, Google and Apple together use

```json
{
  "Backend": { "BaseUrl": "https://api.boards.example.invalid" },
  "ClientEnvironment": { "WebBaseUrl": "https://boards.example.invalid" },
  "Authentication": {
    "Mode": "Providers",
    "Google": { "Enabled": true },
    "AppleSignIn": { "Enabled": true }
  }
}
```

For Microsoft also enable `Authentication.Microsoft.Enabled`, set `Graph.ClientId` to the **desktop** client ID and `Backend.Scopes` to an array containing the delegated API scope. Register the desktop broker and loopback redirects. For single-tenant sign-in set `Graph.Authority` to the matching Microsoft tenant authority. Use the corresponding independent build options in each client guide. Keep the managed builds on their reviewed private inputs.

Provider buttons and checkout are separate. Choose `SelfHosted` to omit Billing or `SelfHostedWithBilling` to enforce your service's limits. Enabling a login provider cannot unlock subscriptions or make a community package eligible for the official store's purchases.

## Connected installations

Use [the optional demo](development.md#optional-billing-demo) for local evaluation. Run independent installations with a dedicated service identity and catalog. Set `workspace_access` explicitly as a boolean entitlement. Only Managed accepts the legacy Free fallback for a missing feature. Explicit denial takes precedence even when plan capacity remains. Keep owner export recovery accessible when plan access is blocked.

Supply Billing__BaseUrl as a secure origin without a path. Independent installations permit HTTP only on loopback during Development. For independent Billing set Billing__ClientId, Billing__ClientSecret and Billing__Scope from the private operator configuration. Omit Billing__TokenUrl. Set Billing__ReturnEnvironment to the ASP.NET environment and configure Billing__ReturnDestinations__Development__0 or the corresponding array for that environment with approved frontend return destinations. Check the demo product in the Billing repository. Do not reuse an account namespace across installations.

See [Connecting an independent catalog](independent-billing.md) for product binding, authenticated events, desktop returns and the release checklist.

For Managed supply Billing__Catalog with all eight settings below through private configuration. These sample values are fictional. Keep catalog seeds, live product IDs, secrets and hosted values out of the client and repository.

```json
{
  "Billing": {
    "Catalog": {
      "PaidPlanCode": "example_plus",
      "MonthlyCredits": 20,
      "MinimumAttachmentBytes": 1000000000,
      "FreeWorkspaces": 2,
      "FreeBoards": 4,
      "FreeTasks": 40,
      "FreeLists": 2,
      "FreeListItems": 10
    }
  }
}
```

The paid plan must have workspace, attachment, Microsoft To Do integration and AI access, the expected monthly credits, enough storage and explicit null limits for workspaces, boards, tasks, lists and list items. Keep the real plan code consistent with deployed clients and their provider mappings. Changing this validator does not configure a storefront. Missing required paid features fail closed. Explicit false always beats a legacy fallback. Do not pass a managed catalog to either independent profile.

Pin each environment independently under Installation__Authorities__<Environment>__ using BillingOrigin (exact origin), ApiHost (canonical host for forwarding diagnostics), CheckoutScheme (matches BillingCheckoutReturn__ProtocolScheme and the registered desktop callback), FcmProject and indexed FcmAudiences__0 and following entries when using workload identity. Development accepts a loopback Billing origin. A local service token URL must use the same origin and /oauth/token. Entra uses the separately configured tenant. A push identity requires its own project and credentials. Verify these settings against the private deployment before considering a hosted release.

## Client contract

1. Authorize the caller and require a successful startup access response before workspace discovery. Keep membership and account checks on the server. Billing being off never confers an admin role.
2. Read the authenticated overview for the current server and account. An explicit billingEnabled=false with status.subscriptionStatus=disabled and entitlements.features.workspace_access=true allows unmetered use. For older APIs without the flag recognize the historical disabled status. Treat contradictory flags, denial, missing modern grants and network errors as unavailable or denied. Keep data export recovery available. Invalidate old state when changing account or host.
3. In that mode remove plan comparison, upgrade buttons, Billing email, credit balances, purchase and restore actions and checkout processing. Display operator limits without selling a plan. Honor attachments.enabled, storage quotas and ai_assistant. A server without a configured AI provider cannot supply hosted inference. Windows local storage and local AI remain separate.
   - In `SelfHosted` only, read `attachments.max_file_size_bytes` from the entitlement features. Zero means no operator file limit. When the key is absent, let the server validate the file.
   - If attachments are enabled and the account quota is uncapped, `attachments.storage_bytes` is null and the storage snapshot reports zero for `limitBytes`, `availableBytes` and `percentUsed`. Show the actual used and reserved bytes without a quota meter. A separate installation limit can still reject reservations. Never interpret a zero paid-plan allowance as unlimited.
   - Upload sessions and import preflight responses preserve positive numeric bounds for existing clients. The upper wire value is 9,007,199,254,740,991 bytes, the largest safe integer in JavaScript. Treat it as a comparison bound only. Stream the file using the returned transfer mode and block size.
4. With Billing enabled preserve provider-specific flows. Test Free, paid, canceled through period end, expired, explicit denial, service outage and retry. Keep authentication failures distinct from payment failures. Never call a store to decide whether to grant workspace access.
5. Before native distribution run both modes on Windows, Android and Apple, including sign-out, account switching, offline launch, Settings, Today, boards, imports, attachments, AI and deep links. Verify no store calls in unmetered mode and successful sandbox purchase and restore in managed mode. Official builds retain their existing trusted endpoints. Test each [native callback](windows.md#connect-to-your-own-server) independently, including cancellation and a stale callback after sign-out.

## Local acceptance

Use separate disposable PostgreSQL databases for Kanban and Billing. Run the browser smoke test with the independent profile while Billing is stopped. Confirm a second workspace can be created, archived and the remaining workspace reloaded. With Billing connected and a one-workspace fixture run the capped variant. Check concurrent default creation, unauthorized sign-in, an edited task, file bytes, ZIP contents and cleanup. On a separate Managed fixture verify paid access past cancellation until expiry. Ensure a cold Billing outage returns 503 and leaves the workspace and membership counts unchanged. Warm cached decisions may last up to a minute. Do not use real payment credentials for these tests.

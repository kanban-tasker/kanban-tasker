# Windows desktop development

[Choose a build and configuration](build-profiles.md)

The [WinUI project](../src/KanbanTasker.WinUI/KanbanTasker.WinUI.csproj) is built separately from the main solution. Local mode uses an on-device SQLite database. You can build and use that mode without Docker, a server, a Store account or a Billing installation.

## Build and launch

Use Windows with the .NET 10 SDK, Windows SDK and Windows App SDK development tools. The project targets `net10.0-windows10.0.19041.0`. From the repository root, run the unsigned x64 build used by CI.

~~~powershell
dotnet build src/KanbanTasker.WinUI -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=false -p:AppxPackageSigningEnabled=false
~~~

This compiles the executable and generates an app manifest. It does not install an app or produce a signed update. For routine debugging, open the project in Visual Studio, select x64 and deploy the packaged app to a test Windows profile with Developer Mode enabled. For a loose developer registration, first inspect the generated identity and executable.

~~~powershell
$folder = 'src/KanbanTasker.WinUI/bin/x64/Release/net10.0-windows10.0.19041.0'
$manifest = (Resolve-Path "$folder/AppxManifest.xml").Path
[xml]$package = Get-Content -LiteralPath $manifest -Raw
$package.Package.Identity | Select-Object Name, Publisher, Version
Get-AppxPackage -Name Community.KanbanTasker | Select-Object Name, Version, InstallLocation
~~~

The [independent manifest](../src/KanbanTasker.WinUI/Package.appxmanifest) uses `Community.KanbanTasker` with publisher `CN=Community.KanbanTasker`. If that identity is already installed, preserve its data and review the installation path before replacing it. For a fresh test profile with the package dependencies installed and the expected identity, run `Add-AppxPackage -Register $manifest`. Launch from Start. Keep that output folder intact while the loose package is registered.

Choose Local mode. A fresh local database starts with **My Workspace**, a **Personal Tasks** board and two sample tasks. Create a board, a task and a step. Close the app completely and reopen it with the API unavailable. The same task should remain editable. Close the app before backing up its complete data directory, including SQLite journals and attachment files.

## Run only on this device

The independent Windows app normally lets you choose between SQLite and a server. To remove account setup entirely, close the app and create the following file **outside your checkout**. This also works before first launch. If the file already exists, merge the setting into it instead of replacing other preferences.

~~~powershell
$folder = Join-Path $env:LOCALAPPDATA 'KanbanTaskerCommunity'
New-Item -ItemType Directory -Path $folder -Force | Out-Null
$settings = Join-Path $folder 'appsettings.Local.json'
if (!(Test-Path -LiteralPath $settings)) {
    New-Item -ItemType File -Path $settings -Value '{"CloudWorkspace":{"Enabled":false}}' | Out-Null
}
~~~

Launch the independent app. Boards, lists, tasks, steps, attachments and local reminders use this device. No API, identity provider, server health check or Billing service is required. The app hides Account, sign-in, plans, server feedback, Microsoft To Do and OneDrive setup. Server callbacks are ignored. Optional local Kora can still send requests to its AI provider when you choose to use it with your own key.

Switching this setting does not copy a cloud workspace to SQLite. To keep an offline copy of cloud work, save it locally and verify it before disabling server access. The local-only profile uses separate preferences and leaves existing server sessions and pending checkout returns in their original scope. Your local SQLite file and attachments stay in place. Remove the setting or set it to `true` and restart to return to the original configuration. Managed packages do not read this override.

## Connect to your own server

[ServiceConfiguration](../src/KanbanTasker.WinUI/Services/ServiceConfiguration.cs) loads [the packaged settings](../src/KanbanTasker.WinUI/Configuration/appsettings.json) followed by `KanbanTaskerCommunity/appsettings.Local.json` under the running app's local application data directory. Windows may redirect the packaged app's writes under its package's `LocalCache/Local`. Check where `kanban-tasker.db` was created. Put the optional override alongside it and restart the app. The client configuration builder reads JSON files, so API environment variables and User Secrets do not configure this app.

The independent client scopes its saved session, workspace choices, migration state and pending checkout returns by the API origin and sign-in mode. Switching origins or moving from an older installation without a known OpenID Connect origin requires a fresh sign-in. Returning to a previously configured origin can restore its own session if still valid. The local SQLite database, attachments and backup folders stay in place. Keep different operators on different API origins.

When connected, your server decides which attachments and file sizes it accepts. An independent installation does not assume the hosted upload limit. Server and reverse proxy limits still apply. If your server has no storage quota, the Windows client shows used space without a percentage bar.

With Billing disabled the Account page retains access refresh, workspace management and storage information. Plans and credit controls stay hidden. A prior payment return is held for the same user and session until the server confirms checkout support again. A return link alone cannot change access. The API operator can [enable Kora](configuration.md#operator-funded-kora) without distributing a key to clients.

The defaults already point to the loopback demo. For an independent HTTPS server using generic OpenID Connect, replace the sample hosts with your own origins. Use no trailing slash or path.

~~~json
{
  "Backend": { "BaseUrl": "https://api.boards.example.invalid" },
  "ClientEnvironment": { "WebBaseUrl": "https://boards.example.invalid" }
}
~~~

Use single sign-on. The issuer returns to the API's `/signin-oidc` callback. The API then returns a one-use ticket to `kanban-community://auth/callback`. The native login starts at `/signin/native` with a per-attempt state and S256 challenge. The protected ticket lasts five minutes and requires the matching verifier. Never log ticket URLs or session material. The other independent native callbacks are `boards-android://auth/callback` and `boards-apple://auth/callback`.

For separate provider buttons, follow [direct provider registrations](installation-profiles.md#direct-provider-registrations). Enabling those buttons does not enable checkout. For a connected server, follow [desktop checkout](independent-billing.md#enable-windows-checkout-explicitly) separately. The callback prefix is deliberately distinct from other installations. Custom protocol activations are routing information, never proof of a payment.

## Settings reference

Use colon-separated names below as nested JSON objects. These are public client values only. Never include confidential OAuth keys, API service credentials or payment secrets.

| Key | Default and meaning |
| --- | --- |
| `ClientEnvironment:Name` | Inherits the build environment and must match it. Debug uses Development and a standard Release uses Production. This does not select a hosted API. |
| `ClientEnvironment:DisplayName` | `Kanban Tasker (Self-hosted)` from the packaged file. |
| `ClientEnvironment:ShowEnvironmentBadge` | false. Optional visual reminder of the selected environment. |
| `ClientEnvironment:SettingsNamespace` | `Community`. Fixed independent preferences namespace. |
| `ClientEnvironment:ProtocolScheme` | `kanban-community`. Must match the registered package protocol. |
| `ClientEnvironment:DataRoot` | `%LOCALAPPDATA%\KanbanTaskerCommunity`. The independent build checks the resolved directory. |
| `ClientEnvironment:WebBaseUrl` | `http://127.0.0.1:51472`. Public web origin for this installation. |
| `DatabaseType` | `SQLite`. The independent client rejects other values, even if a shared library references a different provider. |
| `ConnectionStrings:SQLite` | `Data Source=%LOCALAPPDATA%\KanbanTaskerCommunity\kanban-tasker.db`. Must resolve to this file in the expected data directory. |
| `ConnectionStrings:SqlServer` | Legacy alternate path in service registration. Unsupported by the independent build's startup validation. |
| `LegacyMigration:Enabled` | true. Controls legacy import availability. Test with a copy of the source database. |
| `WorkspaceDataModeDefault` | `Local` when no selection is stored. |
| `CloudWorkspace:Enabled` | `true` by default. Set `false` for [local-only use](#run-only-on-this-device). Backend and sign-in settings are unnecessary in that mode. |
| `CloudWorkspace:ShowBackendDiagnostics` | false. Optional availability diagnostics when the server is unreachable. |
| `Backend:BaseUrl` | `http://127.0.0.1:51470`. Use HTTPS off loopback. |
| `Backend:UseHttpsForLocalApi` | false. Local URL handling for HTTPS development. Check the selected origin and certificate. |
| `Backend:TimeoutSeconds`, `Backend:AiTimeoutSeconds` | 10 and 120 seconds respectively for ordinary requests and AI operations. |
| `Backend:HealthPath`, `Backend:HealthTimeoutSeconds` | `/health` and 3 seconds. Probe timeout is constrained to 1–30 seconds. |
| `Authentication:Mode` | `Oidc` or `Providers`. Use one mode and match the API. |
| `Authentication:Microsoft:Enabled`, `Authentication:Google:Enabled`, `Authentication:AppleSignIn:Enabled` | false by default. In Providers mode turn on at least one. In OIDC mode leave all off. |
| `Backend:Scopes` | For Microsoft, the first array entry (`Backend:Scopes:0`) must end in `/access_as_user`. |
| `Graph:ClientId`, `Graph:Authority` | Desktop client GUID for Microsoft. Authority defaults to `https://login.microsoftonline.com/common`. |
| `Graph:UseBroker`, `Graph:FallbackToBrowser` | false and true respectively. Control broker use and browser fallback. |
| `Graph:BrokerRedirectUri`, `Graph:BrowserRedirectUri` | Derived from the desktop client ID for the broker and `http://localhost` for the browser. Match the registration. |
| `Graph:OneDriveBackupTimeoutSeconds` | 600 seconds. Backup timeout for OneDrive. |
| `Billing:ProductCode`, `Billing:CheckoutReturnMode`, `Billing:CheckoutProvider` | No purchase flow without matching product and return mode. Choose `DesktopBridge` or `Web`. Only Stripe is supported here. |
| `Billing:FallbackCheckoutSuccessUrl`, `Billing:FallbackCheckoutCancelUrl`, `Billing:FallbackPortalReturnUrl` | Optional Web-mode overrides. Otherwise the web origin's `/account` is used. Approve the corresponding destination bases on both servers. |
| `Billing:CheckoutSuccessUrl`, `Billing:CheckoutCancelUrl`, `Billing:PortalReturnUrl` | Legacy non-Web overrides. Use the approved HTTPS bridge for independent desktop checkout instead of arbitrary protocol destinations. |
| `Notifications:CloudPush:Enabled`, `Notifications:CloudPush:Windows:Enabled`, `Notifications:CloudPush:WindowsObjectId` | Global switch defaults to true. The Windows switch must stay false in this build. The optional Windows object ID belongs to separately provisioned push registration. |
| `Board:MinColumnWidth`, `Board:DefaultColumnWidth`, `Board:MaxColumnWidth` | 260, 300 and 380 respectively. Keep the default between the limits. |
| `RestoreWindowPlacement`, `ResetWindowPlacement` | Restore defaults to true. Reset defaults to false. Use reset temporarily if a window opens off-screen. |
| `OpenAI:LocalModel`, `OpenAI:Model` | Preferred local model identifier, then fallback model, then the built-in model catalog default. These are not keys. |

## Avoid data loss during an upgrade

Validate [the independent identity checks](../src/KanbanTasker.WinUI/Configuration/ClientEnvironmentOptions.cs) before changing a package. For a distributed fork, coordinate identity, publisher, protocol registration, validators and storage paths together. Keep them stable across upgrades. A signed MSIX needs a trusted signing certificate matching the publisher. Keep signing material outside the checkout.

Test the update in place without uninstalling. Reopen a known local task, connect to a disposable account, choose **Stay local**, and create a workspace from a second device. Reopen Windows and inspect the available destinations before importing. Do not use a populated workspace as a disposable target. Verify the intended workspace ID, task counts, attachment bytes and restart behavior. Preserve the local backup and confirm switching accounts cannot reuse the prior account's choice. Test protocol activation through the installed package separately from compilation.

# Choose a build and configuration

For everyday development, open [the Windows project](../src/KanbanTasker.WinUI/KanbanTasker.WinUI.csproj) directly in Visual Studio. An independent clone is ready for local development. It never selects a publisher just because another repository exists nearby.

| Goal | Set up first | What you will see |
| --- | --- | --- |
| Work offline | Windows with SQLite. Use [Local only](windows.md#run-only-on-this-device) to hide all connection choices. | No API or account required |
| Connect to a private server | [Install the API](hosting.md) with `Installation__Profile=SelfHosted`. Supply the server URL and identity configuration from [Windows settings](windows.md#connect-to-your-own-server). | Account and workspace controls. No paid plan, purchase flow or credit balance |
| Use your own Billing service | Set `Installation__Profile=SelfHostedWithBilling` on the API. Configure service authentication, catalog, trusted return URLs and event handling. | The server determines plan access. An unavailable Billing service cannot grant paid rights. |
| Build an operator's existing distribution | Use only that publisher's reviewed identity, settings and signing authority. Keep these in a dedicated worktree. | The package retains the operator's identity, callbacks, update path and data location. |

## Do I need a Staging configuration?

You can develop locally and run an independent server without Staging. These choices serve different purposes.

- **Windows build configuration** — Use Debug or Release. An operator can supply a separate build with the `STAGING` symbol. [Client startup](../src/KanbanTasker.WinUI/Services/ServiceConfiguration.cs) selects the host environment separately from the URLs in the settings files. Selecting Release in a new clone does not connect it to a hosted account.
- **API host environment** — Development enables [local overrides](configuration.md#load-order-and-notation). A persistent installation should follow the [hosting guide](hosting.md). If you operate a separate test environment, give it independent origins, provider callbacks, data stores and credentials.
- **API installation profile** — `SelfHosted` and `SelfHostedWithBilling` select whether to use your own Billing service. `Managed` is an operator deployment profile requiring Billing and provider authentication.
- **Windows storage choice** — Local keeps tasks on this PC. Cloud uses the selected server. You can [disable Cloud](windows.md#run-only-on-this-device) without configuring a server.

## One-time setup

**No configuration script is required.** Pick the smallest setup that matches your goal. A private distribution profile is optional. Forking the project, connecting to your own server, and using independent Billing all work without one.

| Where to run | What to set on this machine | How to check |
| --- | --- | --- |
| Windows with local tasks | Open the WinUI project. To hide connection choices, follow [Local only](windows.md#run-only-on-this-device). | Launch with the API stopped and create a local task. |
| Windows with your API | Put your public API and web origins in the independent client's [external override](windows.md#connect-to-your-own-server). Leave the checked-in client JSON alone. | Restart and check which provider and workspace you see. A new API origin can require a new sign-in. |
| API for independent Development | Use the [local demo](../README.md#container-quick-start) or the [server example](hosting.md#example-settings). For a source run in Development, put nonsecret overrides in `src/KanbanTasker.Api/appsettings.Local.json`. Supply private inputs via the API project's User Secrets or the process environment. | Restart and check readiness. Confirm that unauthenticated requests for workspaces are refused. |
| Independent deployment | Supply the settings from the [hosting guide](hosting.md) outside the image. Configure [Billing](independent-billing.md) only if you run it. | Confirm your own URLs, callbacks and database. Test login, sign-out and a task save. Check which plan controls are visible. |
| Existing publisher distribution | Use the [trusted checkout](#connect-an-existing-publisher-profile) below only when the publisher supplies the matching targets. | Verify package identity, selected server and protocol before running or archiving. |

For independent API development, the local JSON overrides the standard settings. User Secrets and then environment variables have higher priority. Clear stale shell and launch-profile overrides if the app appears to ignore a file. See [load order](configuration.md#load-order-and-notation). The Windows client reads its own JSON. It does not inherit the API's secrets.

## Configure an independent installation

Use the [configuration reference](configuration.md) for authentication, attachments, Kora, region checks and database settings. Development reads a local API configuration file, then .NET User Secrets and environment variables. Keep the User Secrets ID from your actual project. User Secrets live outside Git and require a separate backup. Use service credentials only on the server.

Self-hosted servers can use an OIDC provider or explicitly configure supported providers. A single sign-on button is expected for generic OIDC. For Billing-disabled deployments the operator funds any configured AI provider. Network, storage, upload and provider limits can still apply. The [Windows guide](windows.md) covers the differences between a server connection and using SQLite alone.

## Publish a Windows distribution

For an independent release, set your own identity, artwork and protocol. Keep the app's registered schemes consistent with [PackageDefaults](../src/KanbanTasker.Shared/Distribution/PackageDefaults.cs), the WinUI manifest, sign-in redirects and API checkout policy. Never point a fork at another publisher's services or credentials. Review the [artwork terms](../ARTWORK.md).

In Visual Studio select the WinUI project, **Release**, then **Publish → Create App Packages**. Select the intended Store association and architectures. Review the generated package identity, publisher, version, protocol and packaged settings before submission. Preserve the identity for upgrades. Test with an isolated Windows account before installing a build that could replace a working package.

Only public client configuration belongs in an application package. Never add server credentials, private signing keys or administrator tokens. Keep backups of the operator's nonsecret configuration under private version control and store private keys separately.

## Keep your own configuration in a separate repository

For multiple machines, a private **configuration repository** can hold your nonsecret settings, public client registrations and example launch profiles. Use a sibling directory outside the application checkout and Docker build context. Choose the [login mode](installation-profiles.md#choosing-a-login-service) before preparing any client configuration.

- **Self-hosting**. Keep separate templates per environment. Copy your Development API settings to the ignored local file above and your Windows settings to the [user settings location](windows.md#connect-to-your-own-server). Refresh those copies when you change the templates. On a server, use external configuration and secret storage. An independent install does not need custom build targets.
- **Maintaining a separate distribution**. Use the optional pointer below if you also supply the publisher targets. These files are read at build time. The installed app does not need repository access.
- **Contributing upstream**. Use a clean checkout without local publisher settings. Never include these files, personal registrations or machine paths in a pull request, even from your own fork.

## Connect an existing publisher profile

1. Use a dedicated clone of reviewed source. Keep the matching, reviewed publisher configuration **outside** that checkout. Do not open untrusted projects with private files, credentials or signing access available. Imported MSBuild targets execute code.
2. Close Visual Studio. Copy the publisher's pointer template to `src/KanbanTasker.Local.props` in this checkout. If the external folder is called `private-profiles` and sits beside the repository, an equivalent example is below. Both properties are required, even for a desktop build.

~~~xml
<Project>
  <PropertyGroup>
    <KanbanWindowsProfile>$(MSBuildThisFileDirectory)..\..\private-profiles\windows</KanbanWindowsProfile>
    <KanbanApiProfile>$(MSBuildThisFileDirectory)..\..\private-profiles\api</KanbanApiProfile>
  </PropertyGroup>
</Project>
~~~

3. Check that the Windows folder has `Publisher.targets` and `Libraries.targets` and the API folder has `Publisher.targets`. The two paths are relative to the directory containing the pointer. The publisher must also provide the identities, resources and settings referenced by those files. Creating empty targets will not produce a valid distribution.
4. For a publisher API run, copy only approved local launch profiles into the ignored `src/KanbanTasker.Api/Properties/launchSettings.json`. Keep the API in Development with isolated data and local Billing. Use its own Development credentials. The workstation profile blocks a hosted API publish.
5. Reopen the project and build normally. Check the package manifest and selected environment settings before deployment. A debug build can share an installed Store identity. Use an isolated Windows account to avoid replacing a real installation.

Switching Git branches leaves ignored files in place. To return to independent development, use a clean clone without the pointer or launch overrides. Use a separate installation identity for an independent distribution.

## Before you push

From the repository root, run these optional Git checks. They do not configure the app.

~~~sh
git check-ignore -v src/KanbanTasker.Local.props src/KanbanTasker.Api/appsettings.Local.json src/KanbanTasker.Api/Properties/launchSettings.json
git ls-files -- src/KanbanTasker.Local.props src/KanbanTasker.Api/appsettings.Local.json src/KanbanTasker.Api/Properties/launchSettings.json
git status --short
git diff --cached --name-only
git diff --name-only upstream/develop...HEAD
~~~

The first command should show an ignore rule for each override. The second should print nothing. Replace `upstream/develop` with the actual PR base if your remote has another name. Review the staged changes and every commit since the base. Use fictional domains and blank credentials in examples. Exclude local settings, certificates, keys, Store association files, databases, generated packages and real user data from pushes, logs, screenshots and pull requests. This applies to a personal fork too.

Git ignore rules do not protect a tracked file. Avoid `git add -f` for local overrides. To unstage a new file without deleting it, run `git restore --staged -- <path>`. If a secret has already been shared, revoke or rotate it and follow the [security policy](../SECURITY.md).

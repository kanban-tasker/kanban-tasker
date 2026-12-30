# Choose a build and configuration

For everyday development, open [the Windows project](../src/KanbanTasker.WinUI/KanbanTasker.WinUI.csproj) directly in Visual Studio. An independent clone is ready for local development. It never selects a publisher just because another repository exists nearby.

| Goal | Set up first | What you will see |
| --- | --- | --- |
| Work offline | Windows with SQLite. Use [Local only](windows.md#run-only-on-this-device) to hide all connection choices. | No API or account required |
| Connect to a private server | [Install the API](hosting.md) with `Installation__Profile=SelfHosted`. Supply the server URL and identity configuration from [Windows settings](windows.md#connect-to-your-own-server). | Account and workspace controls. No paid plan, purchase flow or credit balance |
| Use your own Billing service | Set `Installation__Profile=SelfHostedWithBilling` on the API. Configure service authentication, catalog, trusted return URLs and event handling. | The server determines plan access. An unavailable Billing service cannot grant paid rights. |
| Build an operator's existing distribution | Use only that publisher's reviewed identity, settings and signing authority. Keep these in a dedicated worktree. | The package retains the operator's identity, callbacks, update path and data location. |

`Managed` is an operator deployment profile with required Billing and provider authentication. Selecting Release in a new clone **does not** turn on a hosted account. Debug, Staging and Release are build configurations. They are separate from the hosting choice.

## Configure an independent installation

Use the [configuration reference](configuration.md) for authentication, attachments, Kora, region checks and database settings. Development reads a local API configuration file, then .NET User Secrets and environment variables. Keep the User Secrets ID from your actual project. User Secrets live outside Git and require a separate backup. Use service credentials only on the server.

Self-hosted servers can use an OIDC provider or explicitly configure supported providers. A single sign-on button is expected for generic OIDC. For Billing-disabled deployments the operator funds any configured AI provider. Network, storage, upload and provider limits can still apply. The [Windows guide](windows.md) covers the differences between a server connection and using SQLite alone.

## Publish a Windows distribution

For an independent release, set your own identity, artwork and protocol. Keep the app's registered schemes consistent with [PackageDefaults](../src/KanbanTasker.Shared/Distribution/PackageDefaults.cs), the WinUI manifest, sign-in redirects and API checkout policy. Never point a fork at another publisher's services or credentials. Review the [artwork terms](../ARTWORK.md).

In Visual Studio select the WinUI project, **Release**, then **Publish → Create App Packages**. Select the intended Store association and architectures. Review the generated package identity, publisher, version, protocol and packaged settings before submission. Preserve the identity for upgrades. Test with an isolated Windows account before installing a build that could replace a working package.

A publisher may opt in once per trusted worktree with the ignored `src/KanbanTasker.Local.props`. Its `KanbanWindowsProfile` folder supplies `Publisher.targets` and `Libraries.targets`, and `KanbanApiProfile` supplies the API's `Publisher.targets`. MSBuild imports these during a normal IDE build. Only use files from a trusted operator. MSBuild imports can execute build logic. Keep a separate checkout for untrusted contributions. Use a clean checkout to return to independent mode.

Only public client configuration belongs in an application package. Never add server credentials, private signing keys or administrator tokens. Keep backups of the operator's nonsecret configuration under private version control and store private keys separately.

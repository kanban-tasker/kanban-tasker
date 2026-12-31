# Verify a fresh installation

Use disposable data. Start with the shipped defaults and a clean browser profile. Keep existing app data and any existing server installation separate. The Windows desktop app is the only client here that can work entirely on its own.

## One Windows PC

1. Follow [Windows setup](windows.md#build-and-launch) in a fresh Windows profile or VM. An unsigned build checks compilation. To check the UI, deploy the independent package in Visual Studio.
2. Choose local storage, or [disable Cloud before launch](windows.md#run-only-on-this-device) to omit the account controls. Leave the API and Docker stopped.
3. Create a board, a task, a step and a small attachment. Quit completely, reopen, edit the title and complete the step. Quit again. Verify the edited task, completed step and attachment in the same board. Confirm that no server login or payment is requested.
4. In local-only mode the Cloud account and plan controls should be absent. Enabling Cloud again does not upload these records. Test import separately using expendable data and an empty target.

## Several clients on one disposable API

Start the [container example](../README.md#container-quick-start) once. It supplies local sign-in and random credentials. No identity-provider registration is needed for this example. For a custom Compose project set `$env:COMPOSE_PROJECT_NAME` in the PowerShell session before starting. Use the same project name and network override for subsequent commands. The Billing connector also invokes Compose and reads the project name from the environment.

| Client | What to configure |
| --- | --- |
| React | Use the included app on `http://127.0.0.1:51472`. A separate Vite server needs its own exact origin and matching browser policy. |
| Windows | Use the independent package, enable Cloud, then follow [Connect to your own server](windows.md#connect-to-your-own-server). The API and the desktop app read different files. |
| Android | Follow the Android README for the independent debug variant. Forward the API and identity ports to the selected emulator with `adb reverse`. Confirm the browser on that emulator can reach both endpoints. |
| iPhone or iPad simulator | Use the independent Debug settings in the Apple README. The simulator needs both API and issuer reachable as configured. If Docker runs on a different computer, forward ports 51470 and 51471 to loopback on the Mac or use a separate HTTPS installation. |
| Admin | Use [the Admin profile](development.md#optional-admin-site) with a separate operator registration, tenant, role and allowed origin. The demo workspace owner is not automatically an operator. |

The API listens at `http://127.0.0.1:51470`. The demo issuer is `http://127.0.0.1:51471/realms/boards`. An emulator or phone has its own loopback address. Changing one URL to an arbitrary LAN address can also invalidate the issuer or redirect. Keep the local identity service private. Use [deployment settings](hosting.md) and registered HTTPS origins outside this demo.

### Verify isolation and persistence

- Sign in as `owner`. A new workspace starts with no boards. Create a board first, then a task due today. Verify the workspace count, board row and Today. Refresh or relaunch, then sign into another client as the same user. Verify the same task appears once. Edit a step and verify the result after a reload.
- In a separate session sign in as `member`. It should have its own workspace. Create a different task and verify neither account can see the other's private data. The `denied` account should receive a refusal at the API callback.
- With `SelfHosted` the Account screen can show identity and preferences. It should offer no subscription, credit balance or payment actions. The API's `/api/v1/billing/overview` can still return operator capabilities and storage usage locally. Expect `billingEnabled: false`, an empty plan list and no credit balance. No Billing process is required.
- To test `SelfHostedWithBilling`, follow the [optional Billing demo](development.md#optional-billing-demo). Reload both sessions and verify the same data, `billingEnabled: true` and the example plan. Keep payment credentials out of this test. An unavailable Billing service must never grant unlimited access. Follow the [acceptance matrix](installation-profiles.md#local-acceptance) for outage and managed-build tests.
- For a round trip on disposable data, create a distinctive task in the connected demo. Stop the combined stack and restart the base stack with the same settings and volumes as described in the demo. Sign in with the original owner, verify that the task is still editable in the same workspace and check that paid controls disappear. The in-memory test catalog is temporary. Use the [recovery guide](recovery.md) for persistent installations.

## Before opening a pull request

Follow [the test guide](development.md#build-and-test). Report OS, commit, build profile, database, sign-in mode, completed checks and skips. Review the staged diff for local paths, generated credentials, private configuration, test accounts and signed artifacts. Keep the settings directory and data volumes paired until the test is complete. Use `docker compose down` with the matching project and files to stop the example while retaining the volumes.

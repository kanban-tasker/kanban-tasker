# Connecting an independent catalog

Use this guide only for installations that run their own Billing service. For an unmetered installation choose `SelfHosted` and disable Billing. Sign-in, workspace membership, attachment configuration and operator limits still apply. For an isolated walkthrough use [the disposable Billing demo](development.md#optional-billing-demo). See [all service options](options.md#billing-and-usage) for timeouts, caches, events and metering. Local Windows data is separate.

## Choose one product per installation

The following examples use a fictional boards service. Give its dedicated service client the minimum scopes it needs. Store the client secret and any event signing secret only on the server. Configure the API as described in [installation profiles](installation-profiles.md#connected-installations), then set the following values in private configuration.

~~~ini
Installation__Profile=SelfHostedWithBilling
Billing__Enabled=true
Billing__ProductCode=example_boards
Billing__BaseUrl=https://billing.example.org
Billing__ReturnEnvironment=Production
Billing__ReturnDestinations__Production__0=https://api.example.org/billing/checkout/return
Billing__ReturnDestinations__Production__1=https://boards.example.org/account
~~~

Match the service authentication settings on both servers. For the default `Billing__AuthProvider=local`, include `local` in the Billing service's `BILLING_AUTH_PROVIDERS`. With `Billing__AuthProvider=entra`, configure the tenant, API scope and application roles, and enable Entra on the Billing service. Verify that all callers have switched before removing `local`. An Entra-only server rejects both new and cached local tokens. Keep `BILLING_USAGE_AUTHORITY=internal` on the Billing service, even if you export usage events.

Supply `Billing__ClientId`, `Billing__ClientSecret` and `Billing__Scope` separately. Use the exact environment name as the destination key. For a local development environment, change both occurrences of `Production` to `Development` and use the local origins. For the Compose demo these are `http://127.0.0.1:51470` and `http://127.0.0.1:51472`. The demo alone has no hosted checkout capability.

The Billing service identity selects the product. The API verifies its plans, status, entitlements and usage summaries against the configured code. A mismatch returns an error. Older independent installations without callbacks can omit the binding, though setting it is recommended. The code must contain 2–120 lowercase ASCII letters, digits or underscores. A product is an identity boundary. Never repoint existing account IDs to another product without a reviewed migration, a backup and a drained event queue.

Keep `free` as the fallback. Give recurring paid plans your own stable codes such as `studio_monthly` or `studio_annual` and user-facing names. Supply explicit entitlements including `workspace_access`, caps, attachment policy, AI and integration availability. A plan name, price or return URL grants no access. Configure provider mappings for the correct environment. For independent Kanban purchases use Stripe as the default provider and an active default USD mapping with a positive price. Deploy Billing with checkoutProvider support before enabling checkout. The API requires an explicit product binding and suppresses offers when it cannot verify the Stripe provider and price. Other providers remain available to other Billing products. The independent Windows offer supports monthly and yearly subscriptions. Credit packs and native store purchases require separate provider integration. The official apps keep their own store and catalog settings.

### Configure paid file storage

For example, a plan allowing 512 MiB per account needs both values in its entitlement map.

```json
{
  "attachments.enabled": true,
  "attachments.storage_bytes": 536870912
}
```

Use an integer count of bytes. An absent, null, zero or invalid allowance cannot authorize new uploads in `SelfHostedWithBilling`. An operator can reduce this allowance with `Limits__StorageQuotaGB` or disable uploads for the entire installation with `Features__AttachmentsEnabled=false`. Keep existing storage connected for downloads. Check the separate [file and shared installation limits](configuration.md) before migrating existing data.

## Receive product events

1. Configure a subscriber in Billing for the same product, targeting `https://api.example.org/internal/billing/events`. Use schema version 1 and positive numeric Kanban profile IDs. Supported events are `plan_access.changed`, `subscription.activated`, `subscription.cancel_scheduled` and `ai_credits.granted`.
2. On the API set `BillingEvents__Enabled=true` and select `BillingEvents__AuthMode=Hmac` with a private `BillingEvents__Hmac__Secret` matching the sender. An Entra deployment can instead use the configured tenant, audiences and required role. Keep credentials separate per environment. With events enabled an independent receiver requires an explicit product code. Managed keeps its fixed product.
3. Verify an unsigned event returns 401, a signed wrong-product event returns 400 and a matching delivery returns 200. Resend the identical event after simulating a lost acknowledgment. The second result should be a duplicate with one inbox row and at most one notification. A retry with changed content must fail. Recovery rechecks the binding. If an old product remains in the inbox, investigate before retrying.

## Enable Windows checkout explicitly

The independent client can sign in and show the server's limits with purchases off. To opt in, merge the following public settings into `KanbanTaskerCommunity/appsettings.Local.json` under the app's local data folder, keeping the existing sign-in settings. Restart the client.

~~~json
{
  "Backend": { "BaseUrl": "https://api.example.org" },
  "ClientEnvironment": { "WebBaseUrl": "https://boards.example.org" },
  "Billing": {
    "ProductCode": "example_boards",
    "CheckoutReturnMode": "DesktopBridge",
    "CheckoutProvider": "stripe"
  }
}
~~~

- **DesktopBridge** returns through `https://api.example.org/billing/checkout/return`. Add that exact base to both services' destination lists for this product and environment. Match the API's `BillingCheckoutReturn__ProtocolScheme` to the protocol registered by the package. The independent package uses `kanban-community` by default. Use stripe for the checkout provider. The web and desktop return paths use Stripe session IDs. The approval list contains the base address only. The client adds the result, target and unique attempt ID.
- **Web** uses `https://boards.example.org/account` by default. Approve that base on both servers and configure the web client for the same API. The browser handles the return. Use Refresh billing in Windows if needed. The explicit overrides are `Billing:FallbackCheckoutSuccessUrl`, `Billing:FallbackCheckoutCancelUrl` and `Billing:FallbackPortalReturnUrl`.
- With no configured product or supported mode, a different account or product, disabled Billing, an unavailable price, or a provider-managed subscription, the independent client must not offer another purchase. Native custom URLs are not a substitute for the approved HTTPS bridge.

## Acceptance before accepting payments

Use disposable accounts and sandbox provider mappings. Verify free limits, a purchase, success and cancellation returns, the portal, access through the paid period, expiry, recovery, duplicate events and refunds. Change accounts while checkout is open and confirm a late return cannot affect the other account. Test an outage and recovery, and check that neither a second workspace nor duplicate credits appear. Keep backups of the Kanban and Billing databases and the blob data as described in [recovery](recovery.md). Never run an example seed over an existing ledger.

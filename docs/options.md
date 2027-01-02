# API options by section

[Setup and direct settings](configuration.md) · [Desktop settings](windows.md) · [Deployment](hosting.md)

Use an entry exactly as shown for an environment variable. For JSON, replace double underscores with nesting and use arrays for numeric indices. Index zero illustrates the first element. Array types describe the entire list. Timespans use `hh:mm:ss`. Defaults are property initializers, before validation, profile overrides and the demo generator. An empty or unset default can still be required. See each linked source for constraints.

Keep keys, credentials, passwords, tokens, account connection strings and private certificate data in server-side secret storage. Never put those values in frontend builds or example files.

[Hosting](#hosting-and-shared-state) · [Identity](#identity-and-sessions) · [Billing](#billing-and-usage) · [Storage](#storage-and-application-policy) · [Delivery](#delivery-and-reminders) · [MCP](#mcp-and-background-projections) · [Diagnostics](#diagnostics) · [Rate limits](#request-limits)

## Hosting and shared state

### Runtime

Choose a single process or explicit roles. Multi requires coordinated migrations and shared state. [Source](../src/KanbanTasker.Api/Hosting/RuntimeProfile.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Runtime__Topology` | `RuntimeTopology` | `Single` |
| `Runtime__Role` | `RuntimeRole` | `Combined` |
| `Runtime__Migrations` | `RuntimeMigrations` | `Auto` |

### SharedState

Select Memory for a single process. Redis and Postgres require their own settings below. [Source](../src/KanbanTasker.Api/Hosting/RuntimeProfile.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `SharedState__Provider` | `SharedStateProvider` | `Memory` |

### Database:Budget

Per-process connection pool and timeout limits. PostgreSQL minimum connections allow 0–1,000. Maximum connections allow 1–1,000. Connection and command timeouts are 1–60 and 1–300 seconds respectively. SQLite accepts only the command timeout. Budget all replicas and workers together. [Source](../src/KanbanTasker.DataAccess/Configuration/DatabaseResourceBudget.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Database__Budget__PostgresMinimumConnections` | `int?` | `unset` |
| `Database__Budget__MaximumConnections` | `int?` | `unset` |
| `Database__Budget__ConnectionTimeoutSeconds` | `int?` | `unset` |
| `Database__Budget__CommandTimeoutSeconds` | `int?` | `unset` |

### DataProtection

Persist encrypted application state across restarts. A directory and stable application name are the simplest option. Azure settings and migration flags are for verified key-store transitions. [Source](../src/KanbanTasker.Api/Hosting/DataProtectionKeyOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `DataProtection__KeyDirectory` | `string?` | `unset` |
| `DataProtection__ApplicationName` | `string?` | `unset` |
| `DataProtection__AzureBlobUri` | `string?` | `unset` |
| `DataProtection__AzureKeyIdentifier` | `string?` | `unset` |
| `DataProtection__ManagedIdentityClientId` | `string?` | `unset` |
| `DataProtection__ExistingKeyMigrationVerified` | `bool` | `false` |
| `DataProtection__UseExistingAppServiceKeyRing` | `bool` | `false` |

### ReverseProxy

Trust only the immediate proxy networks. The App Service normalization switch is deployment-specific. [Source](../src/KanbanTasker.Api/Hosting/ReverseProxyOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `ReverseProxy__Enabled` | `bool` | `false` |
| `ReverseProxy__NormalizeAppServiceMcpForwarding` | `bool` | `false` |
| `ReverseProxy__ForwardLimit` | `int` | `1` |
| `ReverseProxy__KnownNetworks__0` | `string[]` | `[]` |

### SharedState:Postgres

Only for Postgres shared state. Keep deployment names and budgets consistent on participating processes. [Source](../src/KanbanTasker.DataAccess/SharedState/PostgresSharedStateOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `SharedState__Postgres__Deployment` | `string` | `empty` |
| `SharedState__Postgres__RateLimitDeployment` | `string?` | `unset` |
| `SharedState__Postgres__MaximumConnections` | `int` | `4` |
| `SharedState__Postgres__MinimumConnections` | `int` | `0` |
| `SharedState__Postgres__MaximumPendingCommands` | `int` | `128` |
| `SharedState__Postgres__MaximumCallersPerShard` | `int` | `2048` |
| `SharedState__Postgres__MaximumFills` | `int` | `128` |
| `SharedState__Postgres__MaximumReaders` | `int` | `1024` |
| `SharedState__Postgres__MaximumBillingPayloadBytes` | `int` | `262144` |
| `SharedState__Postgres__MaximumIdentityPayloadBytes` | `int` | `1048576` |

### SharedState:RateLimits

Shared Redis rate limits. Use a dedicated store and isolate it from identity and Billing data. [Source](../src/KanbanTasker.Api/RateLimiting/RedisRateLimitOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `SharedState__RateLimits__Host` | `string` | `localhost` |
| `SharedState__RateLimits__Port` | `int` | `6379` |
| `SharedState__RateLimits__Tls` | `bool` | `false` |
| `SharedState__RateLimits__Authentication` | `RedisAuthentication` | `Local` |
| `SharedState__RateLimits__ManagedIdentityClientId` | `string?` | `unset` |
| `SharedState__RateLimits__AllowUnauthenticatedDevelopment` | `bool` | `false` |
| `SharedState__RateLimits__ConnectTimeoutMilliseconds` | `int` | `5000` |
| `SharedState__RateLimits__CommandTimeoutMilliseconds` | `int` | `1000` |
| `SharedState__RateLimits__MaximumPendingCommands` | `int` | `128` |
| `SharedState__RateLimits__Deployment` | `string` | `empty` |
| `SharedState__RateLimits__MaximumCallersPerShard` | `int` | `2048` |

### SharedState:BillingCache

Shared Redis Billing cache. The concurrency limits govern cache fills and readers. [Source](../src/KanbanTasker.Api/Billing/RedisBillingCacheOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `SharedState__BillingCache__Host` | `string` | `localhost` |
| `SharedState__BillingCache__Port` | `int` | `6379` |
| `SharedState__BillingCache__Tls` | `bool` | `false` |
| `SharedState__BillingCache__Authentication` | `RedisAuthentication` | `Local` |
| `SharedState__BillingCache__ManagedIdentityClientId` | `string?` | `unset` |
| `SharedState__BillingCache__AllowUnauthenticatedDevelopment` | `bool` | `false` |
| `SharedState__BillingCache__ConnectTimeoutMilliseconds` | `int` | `5000` |
| `SharedState__BillingCache__CommandTimeoutMilliseconds` | `int` | `1000` |
| `SharedState__BillingCache__MaximumPendingCommands` | `int` | `128` |
| `SharedState__BillingCache__Deployment` | `string` | `empty` |
| `SharedState__BillingCache__MaximumFills` | `int` | `128` |
| `SharedState__BillingCache__MaximumReaders` | `int` | `1024` |
| `SharedState__BillingCache__MaximumPayloadBytes` | `int` | `262144` |

### SharedState:IdentityTokens

Distributed identity token cache. Use a separate backend from the other Redis functions. [Source](../src/KanbanTasker.Api/Identity/IdentityTokenCacheOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `SharedState__IdentityTokens__Host` | `string` | `localhost` |
| `SharedState__IdentityTokens__Port` | `int` | `6379` |
| `SharedState__IdentityTokens__Tls` | `bool` | `false` |
| `SharedState__IdentityTokens__Authentication` | `RedisAuthentication` | `Local` |
| `SharedState__IdentityTokens__ManagedIdentityClientId` | `string?` | `unset` |
| `SharedState__IdentityTokens__AllowUnauthenticatedDevelopment` | `bool` | `false` |
| `SharedState__IdentityTokens__ConnectTimeoutMilliseconds` | `int` | `5000` |
| `SharedState__IdentityTokens__CommandTimeoutMilliseconds` | `int` | `1000` |
| `SharedState__IdentityTokens__MaximumPendingCommands` | `int` | `128` |
| `SharedState__IdentityTokens__Deployment` | `string` | `kanban` |
| `SharedState__IdentityTokens__MaximumPayloadBytes` | `int` | `1048576` |

## Identity and sessions

### Authentication:EnvironmentAccess

Independent servers must select EmailAllowlist and provide each permitted address. [Source](../src/KanbanTasker.Api/Auth/AccessPolicies/EnvironmentAccessPolicy.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__EnvironmentAccess__Mode` | `string` | `Unrestricted` |
| `Authentication__EnvironmentAccess__AllowedEmails__0` | `string[]` | `[]` |

### Authentication:AdminAccess

Operator tenant and immutable Microsoft object IDs. A workspace owner does not receive administrative access. [Source](../src/KanbanTasker.Api/Auth/Administration/AdminAccessAuthorization.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__AdminAccess__TenantId` | `string` | `empty` |
| `Authentication__AdminAccess__OperatorObjectIds__0` | `string[]` | `[]` |

### Authentication:BrowserSessions

Browser cookie lifetime, CSRF protection and trusted origins. Supply a dedicated private signing key. Origins fall back to CORS. [Source](../src/KanbanTasker.Api/Auth/Authentication/KanbanTokenOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__BrowserSessions__ProductionCookieName` | `string` | `__Host-kanban_session` |
| `Authentication__BrowserSessions__DevelopmentCookieName` | `string` | `kanban_session_dev` |
| `Authentication__BrowserSessions__IdleDays` | `int` | `30` |
| `Authentication__BrowserSessions__AbsoluteDays` | `int` | `180` |
| `Authentication__BrowserSessions__ActivityTouchHours` | `int` | `24` |
| `Authentication__BrowserSessions__CsrfHours` | `int` | `12` |
| `Authentication__BrowserSessions__CsrfSigningKey` | `string` | `empty` |
| `Authentication__BrowserSessions__AllowedOrigins__0` | `string[]` | `[]` |

### Authentication:KanbanTokens

API-issued sessions. Use a different private signing key from the browser CSRF key. [Source](../src/KanbanTasker.Api/Auth/Authentication/KanbanTokenOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__KanbanTokens__Issuer` | `string` | `KanbanTasker.Api` |
| `Authentication__KanbanTokens__Audience` | `string` | `KanbanTasker.Clients` |
| `Authentication__KanbanTokens__SigningKey` | `string` | `empty` |
| `Authentication__KanbanTokens__AccessTokenMinutes` | `int` | `15` |
| `Authentication__KanbanTokens__RefreshTokenDays` | `int` | `30` |

### Authentication:Google

Only with direct Google sign-in. Specify the server client and all applicable callback and authorized-party IDs. [Source](../src/KanbanTasker.Api/Auth/Authentication/KanbanTokenOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__Google__Enabled` | `bool` | `false` |
| `Authentication__Google__ServerClientId` | `string` | `empty` |
| `Authentication__Google__ServerClientSecret` | `string` | `empty` |
| `Authentication__Google__CallbackUrl` | `string` | `empty` |
| `Authentication__Google__DefaultReactReturnUrl` | `string` | `http://localhost:5173/auth/callback` |
| `Authentication__Google__WinUiReturnUrl` | `string` | `kanban-community://auth/google` |
| `Authentication__Google__AllowedAuthorizedPartyClientIds__0` | `string[]` | `[]` |
| `Authentication__Google__AllowedReturnUrls__0` | `string[]` | `[]` |

### Authentication:AppleSignIn

Only with direct Apple sign-in. Use the Services ID for web and the app bundle ID for native verification. [Source](../src/KanbanTasker.Api/Auth/Authentication/KanbanTokenOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Authentication__AppleSignIn__Enabled` | `bool` | `false` |
| `Authentication__AppleSignIn__TeamId` | `string` | `empty` |
| `Authentication__AppleSignIn__ClientId` | `string` | `empty` |
| `Authentication__AppleSignIn__BundleId` | `string` | `empty` |
| `Authentication__AppleSignIn__KeyId` | `string` | `empty` |
| `Authentication__AppleSignIn__PrivateKey` | `string` | `empty` |
| `Authentication__AppleSignIn__CallbackUrl` | `string` | `empty` |
| `Authentication__AppleSignIn__DefaultReactReturnUrl` | `string` | `http://localhost:5173/auth/callback` |
| `Authentication__AppleSignIn__WinUiReturnUrl` | `string` | `kanban-community://auth/apple` |
| `Authentication__AppleSignIn__AllowedReturnUrls__0` | `string[]` | `[]` |
| `Authentication__AppleSignIn__AllowedReturnUrlPrefixes__0` | `string[]` | `[]` |

### MicrosoftTodo:OAuth

Separate delegated Microsoft To Do integration. Review the built-in loopback and Windows callback list before enabling. [Source](../src/KanbanTasker.Api/MicrosoftTodo/MicrosoftTodoOAuthOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `MicrosoftTodo__OAuth__Instance` | `string` | `https://login.microsoftonline.com/` |
| `MicrosoftTodo__OAuth__TenantId` | `string` | `common` |
| `MicrosoftTodo__OAuth__ClientId` | `string` | `empty` |
| `MicrosoftTodo__OAuth__ClientSecret` | `string` | `empty` |
| `MicrosoftTodo__OAuth__CallbackUrl` | `string` | `empty` |
| `MicrosoftTodo__OAuth__AllowedReturnUrls__0` | `string[]` | `see source list` |
| `MicrosoftTodo__OAuth__AllowedReturnUrlPrefixes__0` | `string[]` | `[]` |

## Billing and usage

### Billing

Required for connected installations. Disable explicitly for SelfHosted. Do not store service credentials in clients. [Source](../src/KanbanTasker.Api/Billing/BillingOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Billing__Enabled` | `bool` | `false` |
| `Billing__ProductCode` | `string?` | `unset` |
| `Billing__ReturnEnvironment` | `string` | `empty` |
| `Billing__ReturnDestinations__<Environment>__0` | `URL` | `unset` |
| `Billing__BaseUrl` | `string` | `empty` |
| `Billing__AuthProvider` | `string` | `local` |
| `Billing__RefreshServiceTokenAhead` | `bool` | `true` |
| `Billing__TokenUrl` | `string?` | `unset` |
| `Billing__ClientId` | `string` | `empty` |
| `Billing__ClientSecret` | `string` | `empty` |
| `Billing__Scope` | `string` | `billing.plans.read billing.checkout.create billing.portal.create billing.status.read billing.entitlements.read billing.usage.read billing.usage.write` |
| `Billing__EntraTenantId` | `string?` | `unset` |
| `Billing__PlanCacheTtl` | `TimeSpan` | `00:01:00` |
| `Billing__StatusCacheTtl` | `TimeSpan` | `00:01:00` |
| `Billing__EntitlementCacheTtl` | `TimeSpan` | `00:01:00` |
| `Billing__UsageSummaryCacheTtl` | `TimeSpan` | `00:00:30` |
| `Billing__RequestTimeout` | `TimeSpan` | `00:00:12` |
| `Billing__MaximumConcurrentRequests` | `int` | `64` |
| `Billing__MaximumConcurrentDiagnostics` | `int` | `2` |
| `Billing__MaximumResponseBytes` | `int` | `4194304` |
| `Billing__SlowRequestThreshold` | `TimeSpan` | `00:00:02` |

### Billing:Catalog

Managed compatibility policy only. Omit this entire section for independent servers. [Source](../src/KanbanTasker.Api/Billing/BillingOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Billing__Catalog__PaidPlanCode` | `string` | `empty` |
| `Billing__Catalog__MinimumAttachmentBytes` | `long` | `0` |
| `Billing__Catalog__MonthlyCredits` | `int` | `0` |
| `Billing__Catalog__FreeWorkspaces` | `int` | `0` |
| `Billing__Catalog__FreeBoards` | `int` | `0` |
| `Billing__Catalog__FreeTasks` | `int` | `0` |
| `Billing__Catalog__FreeLists` | `int` | `0` |
| `Billing__Catalog__FreeListItems` | `int` | `0` |

### Billing:Usage

Meter mapping, tokenizer and charge calculation. Change only alongside a tested catalog and reservation policy. [Source](../src/KanbanTasker.Application/Billing/BillingUsageOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Billing__Usage__MeterCode` | `string` | `ai_credits` |
| `Billing__Usage__AiChatFeatureKey` | `string` | `ai.chat` |
| `Billing__Usage__TokenizerModel` | `string` | `gpt-4o` |
| `Billing__Usage__TokenizerEncoding` | `string` | `o200k_base` |
| `Billing__Usage__AiChatBaseCredits` | `int` | `1` |
| `Billing__Usage__AiChatInputTokenUnit` | `int` | `2500` |
| `Billing__Usage__AiChatOutputTokenUnit` | `int` | `2500` |
| `Billing__Usage__AiChatCreditsPerInputTokenUnit` | `int` | `1` |
| `Billing__Usage__AiChatCreditsPerOutputTokenUnit` | `int` | `6` |
| `Billing__Usage__AiChatWeightedTokenUnit` | `int` | `2500` |
| `Billing__Usage__AiChatOutputTokenWeight` | `double` | `6` |
| `Billing__Usage__AiChatCachedHistoryWeight` | `double` | `0.10` |
| `Billing__Usage__AiChatEstimatedOutputTokens` | `int` | `2000` |
| `Billing__Usage__AiChatProviderInputOverheadTokens` | `int` | `4000` |
| `Billing__Usage__AiChatPricingPolicyVersion` | `string` | `luna-2026-08-v1` |
| `Billing__Usage__AiChatChargingMode` | `string` | `actual` |
| `Billing__Usage__AiChatMinimumCompletedCredits` | `int` | `3` |
| `Billing__Usage__AiChatFreshInputTokenWeight` | `double` | `1.0` |
| `Billing__Usage__AiChatCachedInputTokenWeight` | `double` | `0.10` |
| `Billing__Usage__AiChatCacheWriteTokenWeight` | `double` | `1.25` |
| `Billing__Usage__AiChatContextUnitCharacters` | `int` | `10000` |
| `Billing__Usage__AiChatCreditsPerContextUnit` | `int` | `1` |
| `Billing__Usage__AiChatEstimatedOutputCredits` | `int` | `0` |

### BillingCheckoutReturn

Set the registered desktop protocol when enabling a browser-to-app checkout bridge. [Source](../src/KanbanTasker.Api/Billing/BillingCheckoutReturnOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `BillingCheckoutReturn__ProtocolScheme` | `string` | `kanban-community` |

### BillingEvents

Optional product events. Select Hmac with a shared private secret or Entra with the expected issuer, audience and role. Requires Billing. [Source](../src/KanbanTasker.Api/BillingEvents/BillingEventsOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `BillingEvents__Enabled` | `bool` | `false` |
| `BillingEvents__AuthMode` | `string` | `Hmac` |
| `BillingEvents__Hmac__Secret` | `string` | `empty` |
| `BillingEvents__Entra__TenantId` | `string` | `empty` |
| `BillingEvents__Entra__ValidAudiences__0` | `string[]` | `[]` |
| `BillingEvents__Entra__Audience` | `string` | `empty` |
| `BillingEvents__Entra__RequiredRole` | `string` | `billing.events.publish` |
| `BillingEvents__TimestampSkewSeconds` | `int` | `300` |

## Storage and application policy

### Attachments transfer

Storage backend and direct Blob transfers. Explicitly choose a provider when independent attachments are enabled. [Source](../src/KanbanTasker.Api/Attachments/AttachmentStorageOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Attachments__Provider` | `string` | `AzureBlob` |
| `Attachments__ConnectionString` | `string` | `empty` |
| `Attachments__AccountUrl` | `string` | `empty` |
| `Attachments__Container` | `string` | `kanban-attachments` |
| `Attachments__UseManagedIdentity` | `bool` | `false` |
| `Attachments__DirectAccessCorsEnabled` | `bool` | `true` |
| `Attachments__ConfigureCorsOnStartup` | `bool` | `false` |
| `Attachments__CorsAllowedOrigins__0` | `string[]` | `[]` |
| `Attachments__CorsMaxAgeSeconds` | `int` | `3600` |

### Attachments limits

File and quota policy. Both self-hosted profiles override MaxFileSizeBytes, AccountQuotaBytes and InstallationQuotaBytes from [Limits](configuration.md). SelfHosted defaults to no operator quotas. The values below are the initial options before profile configuration. [Source](../src/KanbanTasker.Application/Attachments/AttachmentOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Attachments__MaxFileSizeBytes` | `long` | `157286400` |
| `Attachments__SingleUploadThresholdBytes` | `long` | `16777216` |
| `Attachments__BlockUploadBlockSizeBytes` | `int` | `8388608` |
| `Attachments__BlockUploadConcurrency` | `int` | `2` |
| `Attachments__InstallationQuotaBytes` | `long` | `0` |
| `Attachments__AccountQuotaBytes` | `long` | `2147483648` |
| `Attachments__WorkspaceQuotaBytes` | `long` | `0` |
| `Attachments__SasTtlMinutes` | `int` | `15` |
| `Attachments__BlobDeletionCleanup__Enabled` | `bool` | `true` |
| `Attachments__BlobDeletionCleanup__IntervalMinutes` | `int` | `5` |
| `Attachments__BlobDeletionCleanup__BatchSize` | `int` | `25` |
| `Attachments__BlobDeletionCleanup__LockMinutes` | `int` | `2` |
| `Attachments__BlobDeletionCleanup__MaxAttempts` | `int` | `10` |
| `Attachments__BlockedExtensions__0` | `string[]` | `see source list` |

### Feedback

Feedback routing and screenshot limits. Disabling attachments also disables screenshots on independent servers. [Source](../src/KanbanTasker.Application/Feedback/FeedbackOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Feedback__SupportEmail` | `string` | `support@example.invalid` |
| `Feedback__MaxSubmissionsPerHour` | `int` | `10` |
| `Feedback__Screenshots__Enabled` | `bool` | `true` |
| `Feedback__Screenshots__MaxImages` | `int` | `3` |
| `Feedback__Screenshots__MaxImageSizeBytes` | `long` | `5242880` |
| `Feedback__Screenshots__MaxTotalSizeBytes` | `long` | `15728640` |
| `Feedback__Screenshots__UploadSasMinutes` | `int` | `15` |
| `Feedback__Screenshots__EmailSasHours` | `int` | `168` |
| `Feedback__Screenshots__RetentionDays` | `int` | `90` |
| `Feedback__Screenshots__CleanupIntervalMinutes` | `int` | `15` |
| `Feedback__Screenshots__CleanupBatchSize` | `int` | `50` |

### WorkspaceLifecycle

Background export and cleanup intervals, temporary download links and deletion markers. [Source](../src/KanbanTasker.Application/Workspaces/WorkspaceLifecycleOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `WorkspaceLifecycle__TombstoneRetentionDays` | `int` | `365` |
| `WorkspaceLifecycle__ExportRetentionHours` | `int` | `24` |
| `WorkspaceLifecycle__ExportDownloadSasMinutes` | `int` | `15` |
| `WorkspaceLifecycle__ExportBatchSize` | `int` | `5` |
| `WorkspaceLifecycle__ExportLockMinutes` | `int` | `2` |
| `WorkspaceLifecycle__ExportMaxAttempts` | `int` | `3` |
| `WorkspaceLifecycle__CleanupIntervalMinutes` | `int` | `15` |
| `WorkspaceLifecycle__CleanupBatchSize` | `int` | `50` |

### Announcements

Only permit insecure local action URLs for development. [Source](../src/KanbanTasker.Application/Announcements/AppAnnouncementOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Announcements__AllowLocalHttpActionUrls` | `bool` | `false` |

### UserActivity

Minimum write interval for last-seen activity. [Source](../src/KanbanTasker.Application/Identity/UserActivityOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `UserActivity__LastSeenUpdateInterval` | `TimeSpan` | `00:10:00` |

### OpenAI

Server-side model and output budget. Independent AI requires the feature flag and a private provider key. [Source](../src/KanbanTasker.AI.OpenAI/OpenAiOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `OpenAI__ApiKey` | `string` | `empty` |
| `OpenAI__Model` | `string` | `gpt-5.6-luna` |
| `OpenAI__MaxOutputTokens` | `int` | `2000` |

### AiRegion

Geographic availability checks default to `GeoIP`, which is required for `Managed`. With AI enabled, either self-hosted profile can [delegate regional access to the operator](configuration.md#delegate-regional-access-to-the-operator) using `Disabled` without a country code or database. Only `SelfHosted` with AI enabled and Billing disabled can use [SingleCountry](configuration.md#private-installation-in-one-country-without-geoip). Specify a country code only in that mode. [Source](../src/KanbanTasker.Api/Ai/Region/AiRegionRegistration.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `AiRegion__Mode` | `string` | `GeoIP` |
| `AiRegion__CountryCode` | `string` | `empty` |
| `AiRegion__DatabasePath` | `string` | `empty` |
| `AiRegion__StorageBlobUri` | `string` | `empty` |
| `AiRegion__IngressVerified` | `bool` | `false` |
| `AiRegion__MaximumDatabaseAgeDays` | `int` | `7` |

## Delivery and reminders

### Email

Set delivery addresses and HTTPS links before enabling email. Choose the matching SMTP or Postmark settings. Outbox controls retries. [Source](../src/KanbanTasker.Application/Email/EmailOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Email__Enabled` | `bool` | `false` |
| `Email__Provider` | `string` | `Smtp` |
| `Email__FromAddress` | `string` | `notifications@example.invalid` |
| `Email__FromName` | `string` | `Kanban Tasker` |
| `Email__ReplyToAddress` | `string` | `support@example.invalid` |
| `Email__CloudAppUrl` | `string` | `https://cloud.example.invalid` |
| `Email__WindowsAppUrl` | `string` | `https://example.invalid/windows` |
| `Email__PrivacyPolicyUrl` | `string` | `https://example.invalid/privacy` |
| `Email__SupportEmail` | `string` | `support@example.invalid` |
| `Email__Smtp__Host` | `string` | `empty` |
| `Email__Smtp__Port` | `int` | `587` |
| `Email__Smtp__UseStartTls` | `bool` | `true` |
| `Email__Smtp__Username` | `string` | `empty` |
| `Email__Smtp__Password` | `string` | `empty` |
| `Email__Postmark__ServerToken` | `string` | `empty` |
| `Email__Postmark__MessageStream` | `string` | `outbound` |
| `Email__Outbox__BatchSize` | `int` | `20` |
| `Email__Outbox__PollIntervalSeconds` | `int` | `30` |
| `Email__Outbox__MaxAttempts` | `int` | `5` |

### Notifications

Configure each push transport independently. ReminderWorker controls job leasing, freshness and retries. [Source](../src/KanbanTasker.Application/Notifications/NotificationOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Notifications__Push__WebPush__Enabled` | `bool` | `false` |
| `Notifications__Push__WebPush__PublicKey` | `string` | `empty` |
| `Notifications__Push__WebPush__PrivateKey` | `string` | `empty` |
| `Notifications__Push__WebPush__Subject` | `string` | `mailto:support@example.invalid` |
| `Notifications__Push__WebPush__ServiceWorkerPath` | `string` | `/push-sw.js` |
| `Notifications__Push__Apns__Enabled` | `bool` | `false` |
| `Notifications__Push__Apns__TeamId` | `string` | `empty` |
| `Notifications__Push__Apns__KeyId` | `string` | `empty` |
| `Notifications__Push__Apns__BundleId` | `string` | `empty` |
| `Notifications__Push__Apns__PrivateKey` | `string` | `empty` |
| `Notifications__Push__Apns__UseSandbox` | `bool` | `true` |
| `Notifications__Push__Wns__Enabled` | `bool` | `false` |
| `Notifications__Push__Wns__TenantId` | `string` | `empty` |
| `Notifications__Push__Wns__ClientId` | `string` | `empty` |
| `Notifications__Push__Wns__ClientSecret` | `string` | `empty` |
| `Notifications__Push__Fcm__Enabled` | `bool` | `false` |
| `Notifications__Push__Fcm__ValidateAuthorityOnStartup` | `bool` | `false` |
| `Notifications__Push__Fcm__ProjectId` | `string` | `empty` |
| `Notifications__Push__Fcm__Environment` | `string` | `empty` |
| `Notifications__Push__Fcm__PrivateSmokeExpiresAt` | `DateTimeOffset?` | `unset` |
| `Notifications__ReminderWorker__Enabled` | `bool` | `true` |
| `Notifications__ReminderWorker__PollIntervalSeconds` | `int` | `30` |
| `Notifications__ReminderWorker__BatchSize` | `int` | `50` |
| `Notifications__ReminderWorker__LockSeconds` | `int` | `120` |
| `Notifications__ReminderWorker__MaxAttempts` | `int` | `5` |
| `Notifications__ReminderWorker__FreshnessWindowMinutes` | `int` | `120` |

### Notifications:Push:Fcm:Authentication

Choose ApplicationDefault or AzureWorkloadIdentity. Keep workload identity configuration on the server. [Source](../src/KanbanTasker.Api/Notifications/FcmAuthenticationOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Notifications__Push__Fcm__Authentication__Mode` | `string` | `ApplicationDefault` |
| `Notifications__Push__Fcm__Authentication__ExternalAccountConfigJson` | `string` | `empty` |
| `Notifications__Push__Fcm__Authentication__ExpectedAudience` | `string` | `empty` |

## MCP and background projections

### Mcp

Optional Model Context Protocol server. Use dedicated persistent signing and encryption certificates and grant only required scopes. [Source](../src/KanbanTasker.Api/Mcp/McpOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Mcp__Concurrency__Ingress` | `int` | `128` |
| `Mcp__Concurrency__Reads` | `int` | `112` |
| `Mcp__Concurrency__Writes` | `int` | `16` |
| `Mcp__Concurrency__QueueMilliseconds` | `int` | `500` |
| `Mcp__Concurrency__WritesPerUser` | `int` | `2` |
| `Mcp__Concurrency__WriteQueueLimit` | `int` | `96` |
| `Mcp__Concurrency__WriteQueueMilliseconds` | `int` | `1500` |
| `Mcp__Concurrency__IngressQueueMilliseconds` | `int` | `1000` |
| `Mcp__Enabled` | `bool` | `false` |
| `Mcp__OAuthEnabled` | `bool` | `false` |
| `Mcp__EnableInitializeCompatibility` | `bool` | `true` |
| `Mcp__AccessTokenLifetimeSeconds` | `int` | `600` |
| `Mcp__EnabledWriteScopes__0` | `string[]` | `[]` |
| `Mcp__Issuer` | `string` | `empty` |
| `Mcp__Resource` | `string` | `empty` |
| `Mcp__ReactContinuation` | `string` | `empty` |
| `Mcp__RecoveryEpoch` | `Guid` | `Guid.Empty` |
| `Mcp__ApprovedClientIds__0` | `string[]` | `[]` |
| `Mcp__CursorDesktopClientId` | `string?` | `unset` |
| `Mcp__AllowedOrigins__0` | `string[]` | `[]` |
| `Mcp__SigningCertificates__0__Path` | `string?` | `unset` |
| `Mcp__SigningCertificates__0__Password` | `string?` | `unset` |
| `Mcp__SigningCertificates__0__Thumbprint` | `string?` | `unset` |
| `Mcp__EncryptionCertificates__0__Path` | `string?` | `unset` |
| `Mcp__EncryptionCertificates__0__Password` | `string?` | `unset` |
| `Mcp__EncryptionCertificates__0__Thumbprint` | `string?` | `unset` |

### Mcp:BrowserUi

Optional browser integration. Enable only with the expected browser bundle and matching client registration. [Source](../src/KanbanTasker.Api/Mcp/BrowserUi/McpBrowserUiOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Mcp__BrowserUi__Enabled` | `bool` | `false` |
| `Mcp__BrowserUi__ManifestSha256` | `string` | `empty` |
| `Mcp__BrowserUi__ClientId` | `string` | `empty` |
| `Mcp__BrowserUi__TenantId` | `string` | `empty` |
| `Mcp__BrowserUi__ApiScope` | `string` | `empty` |

### Paging:ScheduleProjection

Calendar projection limits and background rebuild budgets. Review retained occurrences and per-account limits together. [Source](../src/KanbanTasker.Application/Agenda/ScheduleProjectionOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Paging__ScheduleProjection__MaximumWindowDays` | `int` | `366` |
| `Paging__ScheduleProjection__MaximumPending` | `int` | `500` |
| `Paging__ScheduleProjection__MaximumAccountProjections` | `int` | `3` |
| `Paging__ScheduleProjection__MaximumRetainedOccurrences` | `long` | `2000000` |
| `Paging__ScheduleProjection__MaximumAccountOccurrences` | `long` | `100000` |
| `Paging__ScheduleProjection__MaximumProjectionOccurrences` | `long` | `100000` |
| `Paging__ScheduleProjection__MaximumRetainedFacets` | `long` | `2000000` |
| `Paging__ScheduleProjection__MaximumAccountFacets` | `long` | `100000` |
| `Paging__ScheduleProjection__MaximumProjectionFacets` | `long` | `100000` |
| `Paging__ScheduleProjection__RetentionMinutes` | `int` | `15` |
| `Paging__ScheduleProjection__MaximumBuildMinutes` | `int` | `15` |
| `Paging__ScheduleProjection__WorkerConcurrency` | `int` | `2` |
| `Paging__ScheduleProjection__SourceBatchSize` | `int` | `100` |
| `Paging__ScheduleProjection__MaximumAttempts` | `int` | `5` |
| `Paging__ScheduleProjection__PollSeconds` | `int` | `2` |

### Paging:ListItemTags

Batch size and retry bounds for list tag projection. [Source](../src/KanbanTasker.Application/Paging/ListItemTagProjectionOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Paging__ListItemTags__PollSeconds` | `int` | `5` |
| `Paging__ListItemTags__ListsPerCycle` | `int` | `4` |
| `Paging__ListItemTags__SourceRowsPerBatch` | `int` | `50` |
| `Paging__ListItemTags__MaximumAttempts` | `int` | `5` |
| `Paging__ListItemTags__MaximumRetryAgeHours` | `int` | `168` |

### Paging:TagCatalog

Background tag catalog throughput. [Source](../src/KanbanTasker.Application/Paging/TagCatalogOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Paging__TagCatalog__PollSeconds` | `int` | `5` |
| `Paging__TagCatalog__WorkspacesPerCycle` | `int` | `4` |
| `Paging__TagCatalog__SourceRowsPerBatch` | `int` | `50` |
| `Paging__TagCatalog__MaximumAttempts` | `int` | `5` |

## Diagnostics

### AbuseLogging

Controls abuse logging and IP hashing. Review retention and access before enabling. [Source](../src/KanbanTasker.Api/Diagnostics/AbuseLoggingOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `AbuseLogging__Enabled` | `bool` | `true` |
| `AbuseLogging__HashRemoteIp` | `bool` | `true` |

### AccountSecurityAudit

Controls security audit records. Keep the hashing key private and stable. [Source](../src/KanbanTasker.Api/Auth/Identity/AccountSecurityAuditOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `AccountSecurityAudit__Enabled` | `bool` | `true` |
| `AccountSecurityAudit__HashKey` | `string` | `empty` |

### OpenTelemetry

Optional tracing and exporter settings. Use a trusted endpoint and an appropriate sampling ratio. [Source](../src/KanbanTasker.Api/Diagnostics/ObservabilityOptions.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `OpenTelemetry__Enabled` | `bool` | `false` |
| `OpenTelemetry__Exporter` | `string` | `None` |
| `OpenTelemetry__ServiceName` | `string` | `KanbanTasker.Api` |
| `OpenTelemetry__OtlpEndpoint` | `string` | `empty` |
| `OpenTelemetry__CaptureRatio` | `double` | `1.0` |

### Diagnostics:ReminderAttempts

Time-limited reminder delivery diagnostics. [Source](../src/KanbanTasker.Api/Diagnostics/ReminderAttemptEvidence.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `Diagnostics__ReminderAttempts__Enabled` | `bool` | `false` |
| `Diagnostics__ReminderAttempts__ExpiresAt` | `DateTimeOffset?` | `unset` |

### CapacityHumanPhase

Optional time-bounded load rehearsal metadata. Leave disabled for ordinary use. [Source](../src/KanbanTasker.Api/Hosting/CapacityHumanPhasePolicy.cs)

| Environment variable | Type | Initial value |
| --- | --- | --- |
| `CapacityHumanPhase__Enabled` | `bool` | `false` |
| `CapacityHumanPhase__CampaignId` | `string` | `empty` |
| `CapacityHumanPhase__CohortId` | `string` | `empty` |
| `CapacityHumanPhase__PhaseId` | `string` | `empty` |
| `CapacityHumanPhase__CampaignCreatedAt` | `string` | `empty` |
| `CapacityHumanPhase__CampaignExpiresAt` | `string` | `empty` |
| `CapacityHumanPhase__NotBefore` | `string` | `empty` |
| `CapacityHumanPhase__ExpiresAt` | `string` | `empty` |

## Request limits

[Rate limit policies](../src/KanbanTasker.Api/RateLimiting/ApiRateLimitOptions.cs) apply per request category. Each row shows the three environment variables and their defaults. Queue capacity zero means the server rejects excess requests immediately. Clients should respect `Retry-After`.

Google Play catalog reads and Apple transaction lookups have separate counters for each account. Each allows 10 requests per minute by default. Both still count toward the global limit. The API selects the counter by route, regardless of which device sent the request.

- `GET /api/v1/billing/google-play/catalog` uses `BillingCatalog`.
- `POST /api/v1/billing/apple/transactions/resolve` uses `BillingAppleResolution`. Each omitted setting inherits its `BillingCatalog` value. For example, set `RateLimits__BillingAppleResolution__PermitLimit=6` to change only the Apple allowance. Purchase verification, subscription recovery and checkout keep their existing limits.

With matching limits, the API stores separate Apple and Google Play counters under the existing catalog rule. This preserves the database's configuration identity and the existing Play counter. Stop the old instances before switching versions so that all requests use the same partitioning.

Use the same effective limits on all API instances. Setting a different Apple limit creates a new rule. Like other changes to the rate limits, this changes the configuration identity stored in the database. For an existing installation, leave the settings unchanged unless you have a tested [configuration transition and recovery plan](recovery.md). Stopping the previous instances alone does not change the stored identity.

| Permit limit | Window in seconds | Waiting requests |
| --- | --- | --- |
| `RateLimits__AiAvailability__PermitLimit` = 60 | `RateLimits__AiAvailability__WindowSeconds` = 60 | `RateLimits__AiAvailability__QueueLimit` = 0 |
| `RateLimits__AuthenticatedGlobal__PermitLimit` = 2400 | `RateLimits__AuthenticatedGlobal__WindowSeconds` = 60 | `RateLimits__AuthenticatedGlobal__QueueLimit` = 0 |
| `RateLimits__CapabilityRead__PermitLimit` = 20 | `RateLimits__CapabilityRead__WindowSeconds` = 60 | `RateLimits__CapabilityRead__QueueLimit` = 0 |
| `RateLimits__WorkspaceDiscovery__PermitLimit` = 20 | `RateLimits__WorkspaceDiscovery__WindowSeconds` = 60 | `RateLimits__WorkspaceDiscovery__QueueLimit` = 0 |
| `RateLimits__CollectionRead__PermitLimit` = 1200 | `RateLimits__CollectionRead__WindowSeconds` = 60 | `RateLimits__CollectionRead__QueueLimit` = 0 |
| `RateLimits__AuthSession__PermitLimit` = 10 | `RateLimits__AuthSession__WindowSeconds` = 60 | `RateLimits__AuthSession__QueueLimit` = 0 |
| `RateLimits__SessionRefresh__PermitLimit` = 30 | `RateLimits__SessionRefresh__WindowSeconds` = 60 | `RateLimits__SessionRefresh__QueueLimit` = 0 |
| `RateLimits__BillingCheckout__PermitLimit` = 5 | `RateLimits__BillingCheckout__WindowSeconds` = 60 | `RateLimits__BillingCheckout__QueueLimit` = 0 |
| `RateLimits__BillingRefresh__PermitLimit` = 30 | `RateLimits__BillingRefresh__WindowSeconds` = 60 | `RateLimits__BillingRefresh__QueueLimit` = 0 |
| `RateLimits__BillingCatalog__PermitLimit` = 10 | `RateLimits__BillingCatalog__WindowSeconds` = 60 | `RateLimits__BillingCatalog__QueueLimit` = 0 |
| `RateLimits__BillingAppleResolution__PermitLimit` = inherited | `RateLimits__BillingAppleResolution__WindowSeconds` = inherited | `RateLimits__BillingAppleResolution__QueueLimit` = inherited |
| `RateLimits__AttachmentUploadStart__PermitLimit` = 20 | `RateLimits__AttachmentUploadStart__WindowSeconds` = 60 | `RateLimits__AttachmentUploadStart__QueueLimit` = 0 |
| `RateLimits__PushRegistration__PermitLimit` = 10 | `RateLimits__PushRegistration__WindowSeconds` = 60 | `RateLimits__PushRegistration__QueueLimit` = 0 |
| `RateLimits__BillingEvents__PermitLimit` = 60 | `RateLimits__BillingEvents__WindowSeconds` = 60 | `RateLimits__BillingEvents__QueueLimit` = 0 |

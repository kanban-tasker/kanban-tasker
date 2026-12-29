# Changes

## Unreleased

Operators of either self-hosted profile can now [manage Kora's geographic access themselves](docs/configuration.md#delegate-regional-access-to-the-operator) without a GeoIP database or country code. Managed installations still require GeoIP.

Independent installations can use OIDC or their own direct provider registrations. A separate optional Billing service controls purchase features. The Windows client can also use local storage.

Windows web checkout returns now follow the configured web origin when no custom destination is set. The optional Compose demo waits for its Billing client to be ready before connecting.

See the [compatibility notes](COMPATIBILITY.md) before changing an existing installation.

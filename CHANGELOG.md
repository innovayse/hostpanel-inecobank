# Changelog

All notable changes to this plugin are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the plugin follows semantic versioning.

## [1.0.4] - 2026-11-12

### Changed

- Built against `Hostpanel.Sdk` 3.7.0.
- Every call to the gateway goes through the SDK's `PluginHttp`: it runs under a 30 second deadline, reads the response bounded to 1 MiB (it was read with no limit), and checks that the answer came from the host the request was sent to. A refused or dropped connection, a timeout, an oversized response and an answer from another host are all reported as a transport failure, mapped in one place. The hand written connection fault wrapping is removed; the failures of the resilience pipeline are still wrapped.

### Tests

- `PluginHttpContract.AssertRedirectIsNotFollowedAsync` runs against the client the host gives a plugin. Tests for an oversized response and for a dropped connection are added.

## [1.0.3] - 2026-11-12

### Fixed

- A deposited order is reported as paid only when the gateway reports a deposited amount above zero (`paymentAmountInfo.depositedAmount`, never the registered order amount) in a currency the plugin offers. Otherwise the payment stays pending and a warning is logged, so the host never settles an invoice on an amount or currency it cannot check.

## [1.0.2] - 2026-11-11

### Added

- Marketplace listing: three screenshots (a branded hero with the official logo, the settings screen and the invoice payment screen) in `screenshots/`, shipped in the package next to the cover. The editable sources are in `design/`. Only generic example data is shown.
- The manifest is complete for the marketplace: `minHostVersion` 0.4.0 (the host range), `permissions` (an empty list: the plugin needs no process, raw socket, reflection emit, native or file system access), `license` (AGPL-3.0), `documentationUrl` and `supportUrl`. `ReleaseMetadataTests` pins these members.
- `CHANGELOG.md` is shipped inside the signed package, so the marketplace reads the release notes of each version from its `## [x.y.z]` section. The release workflow stops when the tagged version has no such section of at least 10 characters, and `ReleaseMetadataTests` checks the same in the tests.

## [1.0.1] - 2026-11-08

### Changed

- The plugin icon is now the official Inecobank mark from inecobank.am instead of a hand drawn placeholder.
- Built against `Hostpanel.Sdk` 3.0.0 (renamed from `Innovayse.SDK`) from nuget.org, pinned to that exact version.
- `nuget.config` keeps nuget.org as the only source and carries a commented local source line for trying an unpublished SDK.
- Refunds go through `RefundAsync(RefundInstruction)`. The bank's `refund.do` has no idempotency key, so the order status is read first and the refund is skipped when the refunded total is at least `AlreadyRefundedMinor + AmountMinor` of the instruction, so a retry is skipped and a later smaller partial refund is sent.

### Added

- The release workflow uploads the signed package to the plugin marketplace after the GitHub release. It needs the `HOSTPANEL_PLUGINS_API_KEY` environment secret and the `HOSTPANEL_PLUGINS_API_URL` variable (organization or repository level, an `innovayse.com` https origin with no path, port or user info) and refuses to run without them. A tag whose GitHub release already exists is not built or signed again; its signed zip is downloaded from the release and uploaded. An already published version counts as success only when the sha256 matches, and a manual run with a tag input retries just the upload.
- Marketplace listing: `tags` in `plugin.json` (payments, cards, armenia, bank) and a cover image. The cover is `screenshots/inecobank-cover.webp`, which the package carries in its `screenshots` folder so the marketplace shows it; its editable source is `design/inecobank-cover.svg`. The package check and the release staging now include it, and `PluginListingTests` pins the tags and the image.
- `IPaymentCancelPlugin`: cancelling an unpaid or authorized order through `reverse.do`.

## [1.0.0]

First release as a separate plugin package. The behaviour is that of the provider that shipped inside Hostpanel, with
the same plugin id (`inecobank`) and the same setting keys.

### Changed

- Built against `Innovayse.SDK` 2.0.0 from nuget.org, pinned to that exact version.
- The manifest is version 2: typed settings (the address is a `url`, the password a `secret`), texts in English,
  Russian and Armenian, and the bank's payment page origin in `externalOrigins`.
- Delivered as a signed package instead of being part of the Hostpanel image.

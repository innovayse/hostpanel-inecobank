# Changelog

All notable changes to this plugin are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the plugin follows semantic versioning.

## [Unreleased]

### Added

- Marketplace listing: three screenshots (a branded hero with the official logo, the settings screen and the invoice payment screen) in `screenshots/`, shipped in the package next to the cover. The editable sources are in `design/`. Only generic example data is shown.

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

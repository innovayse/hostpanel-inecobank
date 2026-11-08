# Changelog

All notable changes to this plugin are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the plugin follows semantic versioning.

## [Unreleased]

### Changed

- Built against `Hostpanel.Sdk` 3.0.0 (renamed from `Innovayse.SDK`) from nuget.org, pinned to that exact version.
- `nuget.config` keeps nuget.org as the only source and carries a commented local source line for trying an unpublished SDK.
- Refunds go through `RefundAsync(RefundInstruction)`. The bank's `refund.do` has no idempotency key, so the order status is read first and the refund is skipped when the refunded total is at least `AlreadyRefundedMinor + AmountMinor` of the instruction, so a retry is skipped and a later smaller partial refund is sent.

### Added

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

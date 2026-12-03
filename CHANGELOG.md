# Changelog

All notable changes to this plugin are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the plugin follows semantic versioning.

## [1.3.0] - 2026-12-03

A minor release; `minHostVersion` is 0.12.0, the first Hostpanel that ships SDK 3.19.0.

### Changed

- The plugin is built on `Hostpanel.Sdk` 3.19.0, and `plugin.json` names it as `sdkPackageVersion`.
- An order whose hold was reversed (`orderStatus` 3) and an order that was refunded (`orderStatus` 4) are reported as declined, as the SDK documents and as the other gateway plugins do, and not as pending. An issuer refusal carries the generic failure reason `Declined`. The SDK state `Reversed` is not used, because this gateway's status does not say a confirmed payment was taken back.
- Every order is registered with a payment page lifetime of 30 minutes (`sessionTimeoutSecs`) and with a fail address equal to the return address (`failUrl`).

### Tests

- New tests for the declined states of orders 3, 4 and 6, the failure reason, the new request fields and the manifest's SDK and host versions.

### Not done

- Saved cards, pre authorization and the payment notification are not built: the bank publishes no document for its own gateway and enables them per merchant, the SDK has no capture contract, and a callback that cannot be authenticated must not be accepted. The reasons are in the README.

## [1.2.3] - 2026-11-26

### Fixed

- `minHostVersion` is now 0.10.0, the Hostpanel the marketplace requires for this plugin SDK. 1.2.2 was refused and never published.

## [1.2.2] - 2026-11-26

### Fixed

- `minHostVersion` is now 0.9.0, the first Hostpanel that ships SDK 3.11.0, which the plugin is built on. The marketplace refused 1.2.1 for asking for less, so 1.2.1 was never published.

## [1.2.1] - 2026-11-26

### Changed

- Signed with the publisher's current key; no functional change.
- The releases 1.1.0 and 1.2.0 were never published, so their changes below are part of this release.

## [1.2.0] - 2026-11-21

A minor release; `minHostVersion` is unchanged and the SDK moves from 3.7.0 to 3.11.0.

### Changed

- The plugin is built on `Hostpanel.Sdk` 3.11.0.
- Nothing else changes. The plugin sends and reads amounts in minor units as the gateway does, so it has no conversion or minor unit table of its own to replace, and `RefundAsync(string, long, CancellationToken)` stays because the plugin really refunds through it.

## [1.1.0] - 2026-11-20

### Changed

- The gateway address is checked as strictly as the ArCa plugin checks it. The merchant password is posted there, so only an https origin with a public DNS name is accepted: an IP address, `localhost`, a single label name, a path, a query, a fragment and credentials are all refused before a request exists, and the message never repeats the address. An address that already carries the REST path still gets the message that names the mistake. This also applies to an address saved by an earlier version: one saved with a path or with an IP address is now refused, so after updating the administrator must save a plain https origin with a DNS name, for example `https://pg.inecoecom.am`.
- The return address of a payment must be an absolute https address without credentials. It is checked before the order is registered, because a registered order cannot be taken back.
- The language setting is a choice of Armenian, Russian and English. The payer's language is used when the page offers it, else the saved language, else Armenian, and the older Armenian code `am` is read as Armenian. The stored values `hy`, `ru` and `en` keep working, so installed settings are kept. The currency options now carry translated labels, and a test pins every text of the manifest in all three languages.
- The gateway's message text is no longer logged. Only the error code is, for a refused status, refund, reversal or any other call.
- A reversal the bank refuses while the order is still open is rethrown with the gateway code, as the other gateway plugins do, instead of answering that the order is not cancellable. A refusal for an order that was settled or reversed in the meantime still answers as before.
- A refund for an order the bank does not know is refused without being sent, with a message of its own.
- Failures carry a kind (gateway, transport, rejected credentials) and the gateway code, in place of a negative code. The exception moved from the Domain to the Infrastructure layer, the error codes 6 and 9500 are one enum, and the field and member names of the gateway are named constants in `Infrastructure/Json`, with the lenient JSON readers moved out of the client.

### Tests

- New tests for the address, return address and language rules, for the manifest texts, for the refused reversal that leaves the order open, for the refund of an unknown order and for log lines that carry no gateway text.

### Not done

- Replacing this plugin with a bank preset of the ArCa plugin, and the features that follow from it (saved cards, pre authorization, the payment notification, an order expiry), is a decision for the owner. The new payment states for reversed and refunded orders need a change in the SDK. The setting key style and the manifest location are kept, because installed settings are keyed by them.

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

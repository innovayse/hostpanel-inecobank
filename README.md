# Hostpanel Inecobank plugin

[Hostpanel](https://github.com/innovayse/hostpanel) |
[Documentation](https://hostpanel.innovayse.com/docs/) |
[Payment gateway guide](https://hostpanel.innovayse.com/docs/payments/gateways) |
[Inecobank on the plugin marketplace](https://plugins-hostpanel.innovayse.com/plugins/inecobank) |
[Discord](https://discord.gg/NfqTkyTgD)

**Where to get it.** This plugin has its own page on the [plugin marketplace](https://plugins-hostpanel.innovayse.com/plugins/inecobank). **Configuration.** The settings are listed below. For how payment gateways are set up and how online payments are confirmed, see the [payment gateway guide](https://hostpanel.innovayse.com/docs/payments/gateways) in the Hostpanel documentation.

Published by Innovayse. Card payments for [Hostpanel](https://github.com/innovayse/hostpanel) through Inecobank's hosted payment page (the Armenian Card gateway). The customer is sent to the bank's page, pays there and returns to the invoice. The plugin registers the order, reads its status, refunds it and cancels an unsettled one; it never sees a card number.

It is a payment plugin built only against the published [`Hostpanel.Sdk`](https://www.nuget.org/packages/Hostpanel.Sdk) package (pinned to 3.19.0; it needs Hostpanel 0.12.0 or newer) and installed into Hostpanel as a signed package.

## Install

1. Download `inecobank-<version>.zip` and its `.sha256` file from the plugin page on the [plugin marketplace](https://plugins-hostpanel.innovayse.com/plugins/inecobank). The signing key id and its public key are published with the download. Check the download first: `sha256sum -c inecobank-<version>.zip.sha256`.
2. Make the server trust that key. Add the public key under `PluginSigning:OperatorKeys`, for example with environment variables, then restart:

   ```text
   PluginSigning__OperatorKeys__0__KeyId=<key id published with the download>
   PluginSigning__OperatorKeys__0__PublicKey=<public key published with the download>
   ```

3. In the admin panel open **Plugins**, upload the zip, then restart the server from the banner. Without the key the package is refused as unsigned or signed with an unknown key.
4. Open **Integrations**, find Inecobank, fill in the settings and enable it.

### Settings

| Key | Required | Meaning |
|---|---|---|
| `gateway_url` | yes | The gateway's base address, for example `https://pg.inecoecom.am`. An absolute `https` origin with a public DNS name (an IP address, `localhost` and a single label name are refused), with no path, query, fragment, user name or password in it; anything else is refused before a request is made, and the message never repeats the address. The payment page address the bank returns must be on the same host. |
| `username` | yes | Merchant API user name. |
| `password` | yes | Merchant API password. |
| `currency` | no | A choice of `051` (AMD), `840` (USD), `978` (EUR) or `643` (RUB). Default `051`. All four have two decimals in ISO 4217, so the amount in minor units goes to the bank as it is; a currency with another exponent is not offered. |
| `language` | no | A choice of `hy` (Armenian), `ru` (Russian) or `en` (English), used when the payer's own language is not one of them. The payer's language from the payment is used when the page offers it, and the older code `am` is read as Armenian. Default `hy`. |

The plugin id (`inecobank`) and these keys are the ones installations already use, so settings, secrets, invoices and ledger rows keep working.

## Status mapping

`orderStatus` 2 (deposited) is paid, but only when the bank reports `paymentAmountInfo.depositedAmount` above zero and a `currency` the plugin offers; otherwise it stays pending with a warning. The registered order `amount` is never used as the paid amount, it is what was asked for and not what the bank took. The currency is read as the three-digit ISO 4217 numeric code exactly as the `currency` setting lists it (`051`, `840`, `978` or `643`); a short or alphabetic form such as `51` or `AMD` is not accepted and the order stays pending. 6 (authorization declined) is declined with the generic failure reason, and so is an order id the bank does not know. 3 (authorization reversed) and 4 (refunded) are declined too, as the SDK documents for a cancelled or refunded payment. The SDK state `Reversed` is not used: it is for a payment the gateway takes back by itself after confirming it, and this gateway's status does not say so. 0, 1 and 5 are pending, which keeps the host waiting and credits nothing.

## Assumptions to verify in the sandbox

1. The `getOrderStatusExtended.do` answer is read for `orderStatus`, `currency`, `authRefNum` and the `paymentAmountInfo` block (`depositedAmount`, `refundedAmount`). The answer is assumed to name no order id the plugin could compare, it is the gateway's reply to the order id the host posted, so the transaction id is the bank reference, else that same order id. Confirm this and the member names against a real answer.
2. The `currency` member of the answer is assumed to be the numeric code. Confirm with a deposited test order.

## Refunds and cancelling

* `refund.do` has no idempotency key, so a repeated call whose answer was lost would refund twice. Before refunding, the plugin reads `getOrderStatusExtended.do` and skips the refund, answering the same reference, when the refunded total the bank reports (`paymentAmountInfo.refundedAmount`, or the whole order amount for an order in status 4) is at least `AlreadyRefundedMinor + AmountMinor` of the instruction, where `AlreadyRefundedMinor` is what the host recorded as refunded before this refund. Otherwise it sends the refund, so a second partial refund smaller than the first is sent and only a retry is skipped. The bank gives no refund reference, so the reference is the gateway order id. If the status cannot be read, or `paymentAmountInfo.refundedAmount` is present but not a whole number, the call throws and nothing is refunded; an absent `refundedAmount` counts as nothing refunded.
* A refund for an order the bank does not know (error code 6 or 9500 on the status read) is refused without being sent, with the gateway code on the exception.
* The bank's own message text is neither logged nor put in an exception: only the error code is, because it is a vendor response body.
* `IPaymentCancelPlugin` is implemented with `reverse.do`. An order that is registered, pre-authorized or in 3-D Secure (0, 1, 5) is reversed and answers `Cancelled`. An order already reversed (3) answers `AlreadyCancelled`. A deposited, refunded or declined order, an order id the bank does not know, and a reverse the bank refuses after the order was settled answer `NotCancellable`. A reverse the bank refuses while the order is still open is rethrown with the gateway code, because its cause is not known. A failure on our side of the call throws, because the outcome is then unknown.

## How it talks to the host

* The plugin asks the host's `IHttpClientFactory` for the client named `inecobank`. The retry, timeout and circuit breaker policy belongs to the host; the plugin only translates the failures that policy raises into its own `InecobankApiException`.
* Only `getOrderStatusExtended.do` is safe to repeat. The host's policy repeats that one call and never `register.do`, `refund.do` or `reverse.do`.
* Settings arrive through `IConfiguration` under `integration:inecobank:*`, exactly as the SDK documents.

## Develop

Needs the .NET 8 SDK and nothing else: no Hostpanel checkout, no running host and no network access to the gateway. The gateway is replaced by a stand-in in the tests.

```bash
dotnet build -c Release
dotnet test -c Release --no-build
```

Layout:

```text
src/Innovayse.Hostpanel.Plugins.Inecobank/        the plugin project: Domain, Application, Infrastructure
tests/Innovayse.Hostpanel.Plugins.Inecobank.Tests/ tests that mirror the layers, plus the architecture test
plugin.json                                 manifest version 2
assets/icon.svg                             the plugin icon named by "icon" in plugin.json (plain SVG, no script or external reference)
screenshots/inecobank-cover.webp               the cover image the marketplace shows (WebP, at most 2 MiB), shipped in the package
design/inecobank-cover.svg                     the editable source of the cover image (not packaged)
scripts/package.sh                          stages the folder that is signed and zipped
rules/                                      the house rules, read them before a change
.github/workflows/                          ci.yml and release.yml
```

Dependencies point inward only: Infrastructure uses Application and Domain, Application uses Domain. See [CONTRIBUTING.md](CONTRIBUTING.md) and [rules/README.md](rules/README.md).

## Signing and release

1. Bump `version` in `plugin.json` and `Version` in `src/Innovayse.Hostpanel.Plugins.Inecobank/Innovayse.Hostpanel.Plugins.Inecobank.csproj` (a test fails when they differ) and add a `CHANGELOG.md` section headed `## [X.Y.Z]` with at least 10 characters of notes: the file ships inside the package, the marketplace shows that section as the release notes, and the release stops without it.
2. Merge, then push a tag `v<version>` that equals the manifest version.
3. `release.yml` builds and tests without any secret, then a second job in the protected `release` environment signs the staged folder (the plugin assembly, `plugin.json`, `assets/icon.svg`, `screenshots/` and `LICENSE` only) and attaches the signed zip and its checksum to a GitHub release.
4. After the GitHub release the `publish` job uploads that signed zip to the plugin marketplace.

The signing tool is checked out from the public Hostpanel repository at the commit held in the repository variable `HOSTPANEL_SIGNER_REF`, so the format a package is signed in is the code the host verifies it with. To move it, change that variable in a reviewed change.

One-time repository setup:

* Create an environment named `release`. Restrict it to the `v*` tags and require a reviewer.
* Add two environment secrets: `PLUGIN_SIGNING_KEY`, the base64 of the 32-byte Ed25519 private key as the signer's `keygen` command writes it, and `PLUGIN_SIGNING_KEY_ID`, the key id operators trust (1 to 64 characters of `a-z`, `0-9`, `.`, `-`, `_`).
* Add the repository variable `HOSTPANEL_SIGNER_REF`, the commit of the Hostpanel repository to sign with.
* Add the environment secret `HOSTPANEL_PLUGINS_API_KEY`, an upload-only organization API key (prefix `hpk_`) of the official publisher, and the variable `HOSTPANEL_PLUGINS_API_URL` (organization or repository level), the https origin of the marketplace API: an `innovayse.com` subdomain (`https://<name>.innovayse.com`) with no path, port or user info. The plugin id `inecobank` must be reserved under the official publisher first; pricing is a marketplace setting the workflow cannot change.
* Generate the key with the signer on a machine outside any git working tree and keep the private key in a password manager. The private key is never committed.

### Marketplace upload

The `sign` job refuses to start when the key or the URL is missing or malformed, before anything is signed or released, so publishing is never skipped silently. The key is read from the environment only and is never printed. The `publish` job downloads the signed zip and its `.sha256` from the GitHub release, checks the checksum and uploads that exact file (`POST /v1/plugins/inecobank/versions`), so a re-run always sends the same bytes.

* `201` passes. A version whose status is `InReview` is reported as a warning and in the job summary: it is stored but not offered until a marketplace administrator publishes it.
* `409 VERSION_ALREADY_PUBLISHED` passes only when the sha256 the marketplace reports for that version equals the release asset's. A different package under the same version fails the job.
* Any other answer fails the job and prints the API's error type and detail inside a stop-commands block, so server text cannot start a workflow command.
* When the GitHub release for the tag already exists, the `plan` job skips building, signing and creating it. A tag with an existing release, such as `v1.0.0`, is therefore never rebuilt or re-signed.
* To retry only the upload for an existing release, run the `Release` workflow by hand (`workflow_dispatch`) from the tag ref itself and enter the same tag as the `tag` input. It runs the `publish` job alone, in the `release` environment.

## Brand assets

The Inecobank mark in `assets/icon.svg` and on the marketplace cover is the official mark published by Inecobank, the site icon at https://www.inecobank.am/static/assets/images/small-logo.svg (from https://www.inecobank.am), with its path data and colour unaltered. The name and logo belong to their owner. They are used here only to identify the integration, and they do not mean the owner endorses this plugin. The plugin's licence does not cover the logo.

## Licence

GNU Affero General Public License v3.0 or later, the same as Hostpanel. See [LICENSE](LICENSE) and [NOTICE](NOTICE).

## Payment page lifetime and the fail address

Every order is registered with `sessionTimeoutSecs` of 1800 (30 minutes; the bank's own default is 20) and with `failUrl` equal to the return address, so a payer whose payment fails or is abandoned lands on the same page and the host reads the verdict from the status.

## Not supported

* Saved cards (`getBindings.do`, `paymentOrderBinding.do`, `unBindCard.do`): the bank enables them per merchant and publishes no document for its own gateway, and charging a stored card without the payer present cannot be checked without a merchant that has them. Not implemented, so no invoice is ever charged on an unverified path.
* Pre authorization (`registerPreAuth.do`, `deposit.do`): the SDK has no capture contract, so the host could not complete a held order. The orders this plugin registers are one-stage.
* The payment notification callback: the format and its signature depend on the bank's merchant settings and are not published, so a callback that could not be authenticated is not accepted. The host reads the status when the payer returns.

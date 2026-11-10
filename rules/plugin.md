# Plugin rules

This repository is one Hostpanel plugin, built as an independent package against the published SDK.

## Contract

- The plugin compiles only against the published `Hostpanel.Sdk` NuGet package, pinned to one exact version in `Directory.Packages.props`. No project reference, no submodule, no private feed. A new SDK version is a deliberate change of that one line.
- `nuget.config` lists nuget.org as the only source.
- `plugin.json` is manifest version 2: `id`, `name`, `version`, `author` (Innovayse), `description`, `type`, `entryPoint`, `sdkVersion`, typed `settings` and `locales` for en, ru and hy. The `entryPoint` is the full name of the class in `Application/` that the host builds.
- A refund goes through `RefundAsync(RefundInstruction)`. When the gateway has no idempotency key the plugin reads the order before it refunds and skips the refund when the refunded total the gateway reports is at least `AlreadyRefundedMinor + AmountMinor`; the limit of that check is documented in the README.
- The host builds the plugin from its configuration through the SDK base class. Settings arrive as `integration:<id>:<key>`. The plugin never reads files, environment variables or another configuration source.
- The plugin never references a host assembly. A package must not carry an assembly the host already provides (the SDK, `System.*`, `Microsoft.*`, or anything named like a host assembly): the host refuses it, and a second copy of the SDK would give the process two different payment contracts.

## Layers

```text
src/Innovayse.Hostpanel.Plugins.<Name>/
  Domain/            pure gateway rules and values: amounts, currencies, statuses, verdicts, exceptions
    Enums/
  Application/       the entry point and the use cases, and the ports
    Interfaces/      I<Name>Api and other ports
  Infrastructure/    the HTTP client implementing the port, JSON reading, configuration keys
    Configuration/
    Json/
```

- Dependencies point inward only: Infrastructure uses Application and Domain, Application uses Domain, Domain uses neither.
- Domain has no HTTP, no JSON and no configuration.
- The entry point is the one Application type that names an Infrastructure type, to compose the adapter. The architecture test pins this.
- Every call to the gateway goes through a port.

## Secrets and errors

- A credential is never logged, never put in an exception message, never returned to the host and never present in a fixture that could work.
- An exception from the gateway carries a status and a machine readable code only, not the gateway's text or the request body.
- Failures on our side of the HTTP call are reported as the plugin's own exception type, so the host only has one thing to catch.

## The package

A package is a folder with exactly these entries: the plugin assembly, `plugin.json`, `CHANGELOG.md` (the marketplace reads the release notes of the version from it), `screenshots/` (the images the marketplace shows), `assets/icon.svg` (the icon `plugin.json` names, a plain SVG with no script, no event handler and no external reference) and `LICENSE`. `scripts/package.sh <folder>` stages it from a Release build. Never copy the whole build output.

## Signing

- An uploaded package carries a detached Ed25519 signature, `plugin.sig` at its root. The host checks it before any assembly of the plugin is loaded. An unsigned package, a malformed signature, an unknown key id and a changed file are each refused with their own error.
- The signature covers a text made of a version header, the key id and one line per file with its SHA-256 and path. It is produced by the signing tool of the Hostpanel repository, so the format is the code the host verifies with.
- Operators trust a key by adding its id and public key under `PluginSigning:OperatorKeys`. Release notes carry the key id and the public key.
- The private key lives only in the protected `release` environment of this repository as the secret `PLUGIN_SIGNING_KEY`, with its id in `PLUGIN_SIGNING_KEY_ID`. It is never committed, never written inside a git working tree, and removed from the runner as soon as the signature exists.
- The signing tool comes from the Hostpanel repository at the commit named by the repository variable `HOSTPANEL_SIGNER_REF`. It is a variable with no default, so a release never signs with a tool nobody pinned. Moving it is a reviewed change of that variable.

## Release

1. Bump `version` in `plugin.json` and `Version` in the project (a test fails when they differ), and add a `CHANGELOG.md` section headed `## [X.Y.Z]` with at least 10 characters of notes: the file ships inside the package, the marketplace shows that section as the release notes, and the release stops without it.
2. Merge, then push the tag `v<version>`.
3. `release.yml` builds, tests, stages the package, signs it in the `release` environment and attaches the signed zip and its checksum to a GitHub release.

## Public repository hygiene

Issues, pull requests, commits and code describe this plugin and its gateway only. Do not name servers, deployments or other products.

# Testing

Tests come with the code, in the same change.

## One test project

`tests/Innovayse.Hostpanel.Plugins.<Name>.Tests` uses xUnit and FluentAssertions. Its folders mirror the source layers:

| Folder | What it covers |
|---|---|
| `Domain/` | amounts, currencies, statuses and signature checks, as pure functions |
| `Application/` | the gateway use cases and the webhook handler, against the real Infrastructure code and a stand-in for the gateway |
| `Infrastructure/` | the HTTP client and the options, against an in-process stand-in server or handler |
| `Architecture/` | the layer rule, below |
| `Fixtures/` | the stand-ins and helpers, documented like any other code |

`PluginManifestTests` stays at the root of the test project.

## No network, no host, no mocks of our own code

- The gateway is replaced by an in-process HTTP handler or a local server. A test never calls a real gateway and never needs real credentials.
- Do not mock our own types. Use the real class with a fake for the outside edge (the HTTP transport, the clock).
- Fixtures contain invented merchant names and keys that cannot work anywhere.

## Tests every change keeps green

- The manifest test: `plugin.json` parses, its version equals the project version, its entry point is a payment plugin in the plugin assembly, its setting keys equal the keys in code.
- The behaviour tests: amounts, status mapping, refunds, failure paths, and that a secret never appears in a log or an exception message.
- The architecture test (`Architecture/LayerDependencyTests`): Domain references neither Application nor Infrastructure; Application references no Infrastructure type except in the entry point, which composes the adapter; every type lives in a layer.

## Running

Needs the .NET 8 SDK only.

```bash
dotnet test
```

CI runs the same command with warnings as errors.

# Contributing

Thank you for helping. Before you change anything, read the [rules](rules/README.md): they are short and they are what review checks.

- Required for every change: XML docs on every member (private members and tests too), braces on every block, and tests in the same change.
- Layers, naming, testing and the signing process are in [rules/plugin.md](rules/plugin.md), [rules/naming.md](rules/naming.md) and [rules/testing.md](rules/testing.md).
- Build and test with the .NET 8 SDK: `dotnet test`. Warnings are errors.
- Keep a change small and focused, with a line in `CHANGELOG.md` when behaviour changes.
- Never put credentials, real merchant data or signing keys in an issue, a pull request or a fixture.

By contributing you agree your work is released under the AGPL-3.0 licence of this repository.

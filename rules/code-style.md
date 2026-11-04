# Code style

## Braces on every block

`if`, `else`, `for`, `foreach`, `while`, `do`, `using`, `lock` and `try/catch/finally` always carry braces, even for one statement. The `.editorconfig` raises this to a build error together with `EnforceCodeStyleInBuild`.

## C#

- File-scoped namespaces. `sealed` on every class not designed for inheritance.
- One type per file, named after the type. The folder is the namespace.
- `sealed record` for values that carry data and have no behaviour of their own.
- Explicit constructors with documented `private readonly` fields for anything with injected dependencies. Primary constructors only for records.
- Async methods end in `Async` and take a `CancellationToken ct` as the last parameter.
- Closed value sets are enums in an `Enums/` folder with explicit values, not strings or integers.
- Member order: constants, fields, constructors, properties, public methods, private methods.
- Nullable reference types are on and warnings are errors. Do not suppress a warning to make a build pass.
- Logging is structured (`logger.LogInformation("Opened {SessionId}", id)`), never string interpolation, and never carries a secret, a token, a request body or a payer detail.
- No static state and no `.Result` or `.Wait()`.

## Money

Amounts are `long` in minor units everywhere inside the plugin. Conversion to and from the gateway's units happens in one place in Domain.

## `.editorconfig`

The `.editorconfig` at the repository root is the shared one. Do not loosen it in this repository. A rule that needs an exception gets a comment saying why, next to the exception.

## File hygiene

UTF-8 without a byte order mark, one blank line at the end of a file, no trailing whitespace.

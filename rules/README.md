# Rules

> ## Required for everything
>
> 1. **Documentation on every member.** XML docs (`/// <summary>`) on every C# type and member: public, internal, protected, **private**, tests included. Inline comments wherever the reason for the code is not visible from the code.
> 2. **Braces on every block.** `if`, `else`, `for`, `foreach`, `while`, `do`, `using`, `lock`, `try/catch/finally`: always `{ }`, never a bare statement. The `.editorconfig` makes this a build error.
> 3. **Tests come with the code.** A behaviour without a test is not finished.
>
> Undocumented, brace-less or untested code is unfinished code and will be sent back.

House rules for anyone changing code in this repository, human or automated. Read them in this order:

| File | What it says |
|---|---|
| [documentation.md](documentation.md) | XML docs on all members, inline comments carry the reason |
| [code-style.md](code-style.md) | braces, records, async, logging, the `.editorconfig` |
| [naming.md](naming.md) | names in C#, in `plugin.json` and on the wire |
| [testing.md](testing.md) | what is tested, with what, and the architecture test |
| [plugin.md](plugin.md) | the plugin contract, the layers, the package and its signing |

The short version:

1. Domain, Application, Infrastructure, with dependencies pointing inward only.
2. One type per file, the file named after the type, the folder equal to the namespace.
3. Every member documented, every block braced, every external call behind a port.
4. The plugin compiles only against the published SDK package and never references the host.
5. Secrets never appear in code, logs, fixtures or error messages.

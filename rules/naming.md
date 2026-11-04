# Naming

- C# is PascalCase for types, members and namespaces; `_camelCase` for private fields; camelCase for parameters and locals.
- The project, namespace and assembly are `Innovayse.Hostpanel.Plugins.<Name>`; the test project is `Innovayse.Hostpanel.Plugins.<Name>.Tests`. Folder equals namespace.
- Layer folders are `Domain`, `Application` and `Infrastructure`. Enums live in an `Enums/` folder of their layer. Ports live in `Application/Interfaces/` and are named `I<Thing>`.
- Types are prefixed with the plugin name (`StripeAmount`, `InecobankApiClient`) so a stack trace says where they come from.
- No `*Request` or `*Response` type names. Name the thing it is: an instruction, an outcome, a status, a session.
- Wire shapes the gateway dictates keep the gateway's field names, written only in Infrastructure.
- `plugin.json`: `id` is lower case and never changes after release; setting keys are `snake_case` because they are stored under that key and installed plugins keep their saved values; locale keys are `setting.<name>` and `setting.<name>.help`.
- The tag of a release is `v<major>.<minor>.<patch>` and equals `version` in `plugin.json` and in the project.
- Tests are named `<Type>Tests`, methods `<Member>_<Condition>_<Result>` or a short sentence that states the behaviour.
- The plugin names no other product, company, server or internal system in code, comments, fixtures or documentation. Gateway names are fine where the plugin is about that gateway.

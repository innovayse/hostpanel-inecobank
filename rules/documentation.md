# Documentation

Documentation is written with the code, never as a follow-up pass.

## XML docs on every member

- `/// <summary>` on every class, record, interface, enum, enum member, field, property, constructor and method. Private members and tests are included.
- Methods also get `<param>` for each parameter and `<returns>` for a return value. A method that throws on purpose documents it with `<exception>`.
- A positional record documents each parameter with `<param>` on the type.
- `<inheritdoc/>` is fine for an override or an interface implementation that adds nothing.
- `GenerateDocumentationFile` is on and CS1591 is an error, so a missing summary on a public member fails the build. Private members and tests are checked in review and by the analyzers the `.editorconfig` enables.
- A `cref` may only point at a type the documenting layer may use. Domain never names Application or Infrastructure types, not even in a comment link.

## Inline comments

- A comment says why, never what. Do not narrate the line below it.
- Say so where a rule comes from the gateway's behaviour: an odd status code, a retry that is unsafe, a field that is sometimes a string and sometimes a number.
- Never put a secret, a real merchant identifier or a real payer detail in a comment or a fixture.

## Editing an existing file

Leave a file better documented than you found it: if you touch a member that has no summary, add one in the same change.

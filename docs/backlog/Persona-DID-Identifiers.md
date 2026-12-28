# Backlog: use a DID as the persona id

Every persona has an `id:` (see `Persona.Id`), currently the same as its nickname. Eventually it should be some form of
Decentralized Identifier (DID).

Open points:
- Which DID method, and who issues the DID (the `create_digital` tool, or a person editing the file).
- `PersonaFile.IsValidName` allows only lower case letters, digits, `-` and `_` (32 characters); a DID needs `:` and more, and can be case sensitive.
- `PersonaIds` recognizes `@{id}` records with the same character set.
- Records, saved handoff stacks, `memory/<id>/MEMORY.md` files and usage counts hold today's ids, so changing an id needs a mapping from the old one.
- The model is given ids in the `handoff`, `call` and `refer` tools; long DIDs may be better hidden behind nicknames there.

Related: [DID-Filenames.md](DID-Filenames.md).

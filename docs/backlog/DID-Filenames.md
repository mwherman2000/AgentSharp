# Backlog: map DIDs to acceptable, unique file names

File names built for a persona use its id: `<id>/memory/MEMORY.md`, save names, transcripts and output folders. A DID contains `:` (not allowed in Windows file names), may be long,
and may differ only in case (the same file name on Windows and macOS).

Needed: a mapping from a DID to a file name that is allowed on every platform, short enough, unique, and stable; and a way back, or an
index, for people reading the folder. Existing files need renaming when ids change.

A superprompt file is still `<nickname>.md`: the file name is what defines the nickname.

Related: [Persona-DID-Identifiers.md](Persona-DID-Identifiers.md).

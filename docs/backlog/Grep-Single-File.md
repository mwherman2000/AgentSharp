# Backlog: let `grep` search a single file

| | |
|---|---|
| Status | **Backlogged.** Not built. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/GrepTool.cs` and its tests |

## The problem

`grep` accepts only a folder as `path`. A model that passed a `.py` file got `Directory not found`, which reads as though the file does not exist.

## The suggestion

When `path` is an existing file, search that file. Say so in the parameter description. Report a missing path as "not found", not "directory not found".

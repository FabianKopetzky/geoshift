# Low Poly Worldbuilder

A Unity 6 (URP) toolset for building and shipping volumetric low poly open worlds: sculpt one seamless world with
caves and overhangs in the editor, bake it, and stream it at runtime through one API.

- Requirements: `Docs/Low Poly Worldbuilder Requirements Specification.md`
- Implementation plan: `Docs/Low Poly Worldbuilder Implementation Tickets.md`
- Progress: `PROGRESS.md` · Decisions: `DECISIONS.md` · Changes: `CHANGELOG.md` · Backlog: `BACKLOG.md`

## Installing into a project

Clone this repository into `Assets/LowPolyWorldbuilder` of a Unity 6000.6+ project using URP. World data you
create is stored in `Assets/_WorldData/`, outside this folder.

## Running the tests

Close the project in the editor, then run `./run_tests.ps1` (Windows, PowerShell 7) or `./run_tests.sh`.
Options: `-Platform EditMode|PlayMode`, `-Filter <regex>`, `-CompileOnly`. Results go to `<project>/Logs/LPW/`.

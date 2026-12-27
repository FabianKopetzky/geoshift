# Geoshift

A Unity 6 (URP) toolset for building and shipping volumetric low poly open worlds: sculpt one seamless world with
caves and overhangs in the editor, bake it, and stream it at runtime through one API.

The manual (installing, updating, first world) is `Documentation/index.md`, `Documentation~/index.md` in the package.

## Developing

The source lives in `Assets/LowPolyWorldbuilder` of a Unity 6000.6+ URP project, as its own Git repository. World data is
stored in `Assets/_WorldData/`, outside this folder. The notes below refer to files that are not part of the package.

- Requirements: `Docs/Low Poly Worldbuilder Requirements Specification.md`
- Implementation plan: `Docs/Low Poly Worldbuilder Implementation Tickets.md`
- Progress: `PROGRESS.md` · Decisions: `DECISIONS.md` · Changes: `CHANGELOG.md` · Backlog: `BACKLOG.md`

## Releasing the package

Commit your work, then double-click `release.cmd` or run `./release.ps1` (PowerShell 7). It builds the package from the
last commit, checks that it does not break projects using the previous release, tests it in a separate project and
publishes it to `geoshift-releases` next to the Unity project. Unity may stay open.

Each release has two forms with the same files: the package (`geoshift.git`, `.tgz`) and the classic asset
(`Geoshift-x.y.z.unitypackage`, installs to `Assets/Geoshift`). For the Asset Store, import the `.unitypackage` into an
empty URP project and upload `Assets/Geoshift` from there.

Development files never ship: `Tests`, `Editor/Benchmarks`, `Runtime/Debugging/*Recorder.cs`, the demo scenes in `Samples/Tickets`
and the notes in this folder. Put new development tools into `Editor/Benchmarks`. The release stops if a development menu,
type or test is left in it.

| Option | Effect |
|---|---|
| `-CheckOnly` | Everything except publishing |
| `-Il2Cpp` | Also builds and runs an IL2CPP player (needs Visual Studio with C++) |
| `-SkipTests`, `-SkipPlayer` | Faster, less certain |
| `-AllowBreaking` | Releases breaking changes as a new minor version (major from 1.0.0 on) |
| `-Version 0.3.0`, `-Bump Minor` | Chooses the version |
| `-FreshProject` | Recreates the check project from nothing |

To keep an update compatible: never delete or recreate a `.meta` file, move files together with theirs, rename serialized
fields with `[FormerlySerializedAs]`, only append enum values, and add a migrator when a file format changes.

## Running the tests

Close the project in the editor, then run `./run_tests.ps1` (Windows, PowerShell 7) or `./run_tests.sh`.
Options: `-Platform EditMode|PlayMode`, `-Filter <regex>`, `-CompileOnly`. Results go to `<project>/Logs/LPW/`.

# T-22 · Player streaming check

Gate (RT-18, BK-06): a Windows player streams the same world identically to Editor Play Mode; the command-line bake runs
headless and produces a valid archive. Method in DECISIONS T22-11.

| Step | Result |
|---|---|
| Check World Scene (1 × 1 km, 64 m chunks, 3 LODs, 4 × 4-chunk far tiles; 220 m view, 64 m collision) | created in 9 s |
| `BakeCommand` (`-lpwWorld … -lpwClean`), headless | exit code 0; 784 chunks in 3.0 s; 27.4 MB archive, every blob validated |
| Windows Mono player build (`BuildPipeline.BuildPlayer`, World Scene without a bootstrap) | succeeded; 127.4 MB; archive in `StreamingAssets/LowPolyWorldbuilder/<guid>.lpwa` |
| Player run, `-batchmode -nographics -lpwTrace` along 7 checkpoints | exit code 0 after 4.4 s; trace 3,135 characters |
| Editor Play Mode run of the same scene (`PlayerParityPlayModeTests`) | trace 3,135 characters, **byte-identical** to the player's |

Each checkpoint lists the active terrain chunks with their LOD (33 to 55), the active collision chunks (7 to 11), the
triangle count (143k to 184k) and the far tiles (16 tiles, 4 groups). Checkpoints 0 and 6 are at the same position. They
differ (52 and 55 chunks), which shows the unload hysteresis, and both runs match there too.

Play Mode bake check (BK-05, gate < 3 s for an unchanged world), LargeWorld (2,152 tiles, 16,448 chunks):

| Case | Time |
|---|---|
| Unchanged, fingerprint stored | 0.08 s |
| Unchanged, world open in the scene, no fingerprint (field already loaded) | 1.7 s |
| Unchanged, world not open, no fingerprint (sources loaded from disk) | 13.3 s (once; afterwards the fingerprint applies) |

Found and fixed on the way: Burst AOT stack overflow on the brick hash job (T22-9) and texture arrays without a graphics
device (T22-10).

Unity 6000.6.6f1, Windows 11, AMD Ryzen 7 7745HX, 2026-12-09.

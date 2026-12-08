# T-08 Benchmark: field raycast

Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.
1,647,639 bricks (455,220 dense), generated in 18.5 s. Each ray is cast through `FieldRaycaster` (a Burst job run on the main thread) and timed on its own; maximum distance 6000 m.

Gate: under 0.2 ms per raycast.

| Rays | Count | Hits | Mean ms | Median ms | p99 ms | Max ms | Mean iterations |
|---|---:|---:|---:|---:|---:|---:|---:|
| Camera view, 5° to 60° down | 5,000 | 4,909 | 0.0130 | 0.0109 | 0.0410 | 0.0999 | 66.2 |
| Near the horizon, 0.5° to 5° down | 2,000 | 1,089 | 0.0355 | 0.0318 | 0.1188 | 0.2081 | 307.6 |
| Sky, 5° to 60° up (misses) | 2,000 | 1 | 0.0048 | 0.0030 | 0.0226 | 0.0460 | 29.8 |
| From inside caves, any direction | 2,000 | 1,610 | 0.0065 | 0.0056 | 0.0203 | 0.0734 | 22.2 |

Unity 6000.6.6f1, AMD Ryzen 7 7745HX with Radeon Graphics, 2026-12-08.

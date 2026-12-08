# T-14 Benchmark: material painting

Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.
1,647,639 bricks (455,220 dense), generated in 18.6 s. Paint goes through `PaintRunner` (surface bricks only, parallel Burst jobs), as the tools use it.

Gates (MP-30): 100 m brush strokes stay smooth; a fill of the whole world finishes asynchronously in under 10 s.

| Measurement | Value |
|---|---:|
| 100 m dab (camera-facing, 40 dabs): median | 13.7 ms |
| 100 m dab: worst | 15.7 ms |
| 100 m dab: bricks written (mean) | 883 |
| Whole-world fill: voxels reached / examined | 48,646,681 / 48,646,681 |
| Whole-world fill: walk (worker thread) | 4.33 s |
| Whole-world fill: paint and write (420,524 bricks) | 1.81 s |
| Whole-world fill: total | **6.14 s** |

Unity 6000.6.6f1, AMD Ryzen 7 7745HX with Radeon Graphics, 2026-12-08.

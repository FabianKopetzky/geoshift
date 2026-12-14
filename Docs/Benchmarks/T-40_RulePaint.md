# T-40 Benchmark: rule-based material painting

Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground.
1,647,639 bricks (455,220 dense), generated in 18.5 s. Rules run as `RulePaintTask` runs them: batches of 8,192 surface bricks in parallel Burst jobs, written and logged for undo on the main thread.

Gate (T-40): applying the rule set to the whole world finishes asynchronously in under 10 s; undo restores the previous materials.

| Rule set | Surface bricks | Voxels changed | Apply | Undo log | Undo | Undo exact |
|---|---:|---:|---:|---:|---:|:---:|
| Grass, rock by slope, snow by height | 438,440 | 15,885,639 | **3.85 s** | 11 MB | 0.99 s | yes |
| Same plus cave interiors by enclosure (16 rays, 40 m) | 438,440 | 16,065,999 | **8.15 s** | 11 MB | 1.00 s | yes |

Enclosure rays are cast only for voxels that every other condition of an enclosure rule already accepts, and once per voxel.

Unity 6000.6.6f1, AMD Ryzen 7 7745HX with Radeon Graphics, 2026-12-14.

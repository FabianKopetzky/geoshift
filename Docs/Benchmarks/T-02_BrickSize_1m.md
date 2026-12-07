# T-02 Benchmark: brick size

Synthetic world: 4 × 4 km, 1 m voxels, flat west half, noise hills up to 150 m in the east half, solid slab down to -64 m, 50 spherical caves (radius 8 to 24 m). Narrow band ±2 voxels, 6-byte voxels.

Machine: AMD Ryzen 7 7745HX with Radeon Graphics , 16 threads, 31 GB RAM. Unity 6000.6.6f1. Generated 2026-12-07 by `FieldBenchmark` (menu *Window > Low Poly Worldbuilder > Development*).

| Brick | Ground | Stored bricks | Dense | Uniform | Distance / palette / raw blocks | Dense data | Total memory | Generation | Random read | Trilinear sample | Content hash |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 8³ | slab | 3,422,553 | 505,522 | 2,917,031 | 488,883 / 482,200 / 0 | 625 MB | **929 MB** | 21.0 s | 198.9 ns | 97.3 ns | 107 ms |
| 8³ | implicit | 1,647,639 | 455,220 | 1,192,419 | 438,440 / 455,220 / 0 | 567 MB | **719 MB** | 18.1 s | 199.2 ns | 87.1 ns | 80 ms |
| 16³ | implicit | 261,278 | 105,175 | 156,103 | 103,216 / 105,175 / 0 | 1,018 MB | **1,037 MB** | 9.2 s | 147.2 ns | 85.0 ns | 111 ms |

- *Random read*: single-threaded Burst job, 2 M point reads at random positions within ±6 m of the surface (hash lookup per read).
- *Trilinear sample*: single-threaded Burst job, 20 k short random rays near the surface, 64 samples each, with the sampler's brick cache.
- *Ground*: `slab` stores the solid down to -64 m as uniform bricks; `implicit` leaves everything below -8 m to the field's implicit solid ground (DECISIONS.md T02-4) and has no walls at the world's sides.
- *Storage*: distances 2 bytes per voxel, materials uniform, 16-entry palette with 4-bit indices, or raw 4 bytes (DECISIONS.md T02-3).
- *Total memory*: data blocks plus brick table capacity. TR-02 budget: under 1 GB (1024 MB).

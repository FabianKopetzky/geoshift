# T-02 Benchmark: brick size

Synthetic world: 4 × 4 km, 2 m voxels, flat west half, noise hills up to 150 m in the east half, solid slab down to -64 m, 50 spherical caves (radius 8 to 24 m). Narrow band ±2 voxels, 6-byte voxels.

Machine: AMD Ryzen 7 7745HX with Radeon Graphics , 16 threads, 31 GB RAM. Unity 6000.6.6f1. Generated 2026-12-07 by `FieldBenchmark` (menu *Window > Low Poly Worldbuilder > Development*).

| Brick | Stored bricks | Dense | Uniform | Dense data | Total memory | Generation | Random read | Trilinear sample | Content hash |
|---|---|---|---|---|---|---|---|---|---|
| 8³ | 459,947 | 122,117 | 337,830 | 358 MB | **388 MB** | 3.1 s | 96.4 ns | 87.2 ns | 14 ms |
| 16³ | 63,549 | 26,831 | 36,718 | 629 MB | **633 MB** | 1.7 s | 97.6 ns | 91.6 ns | 16 ms |
| 32³ | 10,126 | 6,858 | 3,268 | 1,286 MB | **1,290 MB** | 1.9 s | 80.3 ns | 99.2 ns | 29 ms |

- *Random read*: single-threaded Burst job, 2 M point reads at random positions within ±6 m of the surface (hash lookup per read).
- *Trilinear sample*: single-threaded Burst job, 20 k short random rays near the surface, 64 samples each, with the sampler's brick cache.
- *Total memory*: dense blocks plus brick table capacity. TR-02 budget: under 1 GB (1024 MB).

# T-16 Benchmark: terrain bake

Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, 8³ bricks, implicit ground,
extent of 32 × 32 tiles of 128 m. 1,647,639 bricks (455,220 dense), generated in 18.5 s; 1,024 source tile files.
Bakes run through `WorldBaker.RunToCompletion` (Burst jobs on all worker threads, LZ4, per-chunk cache, archive assembly).

Gates: BK-09 full bake of the 4 × 4 km reference world under 10 minutes; incremental bake after a single-chunk
edit under 5 s (the Play Mode part follows with T-17/T-22). T-16: chunk size 64 → 128 → 64 m leaves source files
byte-identical; a single brick rebakes only its chunks; two bakes of the same data are byte-identical.

| Bake | Chunks changed / total | Triangles baked | Time |
|---|---:|---:|---:|
| Full, 64 m chunks | 4,096 / 4,096 | 38,370,380 | 29.51 s |
| Chunk size 128 m | 1,024 / 1,024 | 38,370,380 | 39.74 s |
| Back to 64 m | 4,096 / 4,096 | 38,370,380 | 29.43 s |
| Again, nothing changed | 0 / 4,096 | 0 | 0.47 s |
| One brick edited | 1 / 4,096 | 10,556 | 2.85 s |

| Check | Result |
|---|---|
| Full bake (BK-09, < 600 s) | **29.5 s** (hash 0.2 s, mesh 25.5 s, archive 3.8 s) |
| Incremental bake, one brick (< 5 s) | **2.85 s**, 1 chunk(s) |
| Source files after 64 → 128 → 64 m and the edit | byte-identical |
| Archive after 64 → 128 → 64 m equals the first bake | byte-identical |
| Two consecutive bakes | byte-identical |
| Archive size (64 m) | 352.8 MB for 4,096 blobs (472.0 MB raw mesh data) |

Unity 6000.6.6f1, AMD Ryzen 7 7745HX with Radeon Graphics, 15 worker threads, 2026-12-08.

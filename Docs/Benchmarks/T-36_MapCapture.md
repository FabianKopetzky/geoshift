# T-36 Benchmark: map capture

Synthetic 4 × 4 km world (noise hills up to 150 m, 50 caves), 1 m voxels, captured at 1 pixel per metre in 1024 px tiles (4 × 4 = 16 tiles) with contour lines every 25 m.
Field generated in 18.9 s.

Gate: a 4 × 4 km world captures at 1 pixel per metre in tiles in under 1 minute.

| Measurement | Value |
|---|---:|
| Capture, one style (16 M rays and shading) | **4.62 s** |
| Capture, three styles | 4.81 s |
| Capture, one style, written as PNG assets with import (mips: 11) | 8.2 s |

Unity 6000.6.6f1, AMD Ryzen 7 7745HX with Radeon Graphics, 2026-12-13.

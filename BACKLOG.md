# Backlog

Things noticed outside the current ticket's scope. Each item names where it came from.

- (T-00) Enable XML documentation output for the runtime assembly so missing docs (CS1591) show up as warnings.
  Scheduled as a test in T-44; could move earlier.
- (T-00) CI pipeline definition that calls `run_tests.sh` on a build agent with a Unity license.
- (T-02) Two-level brick layout (32³ bricks made of 8³ tiles) or 8³ bricks if the reference world exceeds the
  memory budget (T-43). See DECISIONS T02-1.
- (T-02) Trilinear sampling costs about 90 ns per sample: the brick cache thrashes when the 8 corners straddle
  bricks. A 2×2×2 brick neighbourhood cache would help the raycaster (T-08) and meshing (T-03).
- (Spec) Could items not ticketed: ST-15 mesh stamps, FO-16 foliage on objects, WI-09 interactive grass, PO-11 data
  instances, DY-10 simulation LOD, MM-08 to MM-10 map extras.

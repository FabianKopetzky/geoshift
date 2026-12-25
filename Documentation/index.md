# Geoshift

Build and ship volumetric low poly open worlds in URP. Requires Unity 6000.6 or newer and
the Linear colour space (the default of Unity's URP templates; Gamma is not tested).

## Install

1. Open **Window > Package Management > Package Manager**, choose **+ > Install package from git URL**.
2. Enter the URL the release script printed, for example `file:///C:/path/to/geoshift-releases/geoshift.git`.

To stay on one version, add it to the URL: `...geoshift.git#v0.1.0`.

## First world

1. **Tools > Geoshift > New World...** creates a world, its data folder and a scene in `Assets/_WorldData`.
2. **Tools > Geoshift > World** holds all tools: sculpt, paint, foliage, objects, zones, map, bake.
3. Press Play. The world is baked and streamed around the main camera. Player builds include it automatically.

Samples are in the Package Manager, on the package's **Samples** tab.

## Update

**Tools > Geoshift > Update Package** installs the newest release. The Package Manager's *Update* button does the same.

- Commit your project first. To go back, restore `Packages/manifest.json` and `Packages/packages-lock.json`.
- Your worlds live in `Assets/_WorldData`. An update never changes them; the first bake afterwards rebuilds the baked
  data once.
- Imported samples are copies and are not updated. Remove the old folder in `Assets/Samples/Geoshift` before you import
  the samples of a newer version.

## What stays compatible

Before each release, the release script compares it with the previous one and stops if one of these is gone:

- assets and scripts your scenes, prefabs and materials refer to,
- the runtime API, serialized fields and enum values, shader names and properties.

It also opens and bakes worlds made with the previous release. Versions below 1.0.0 break compatibility only when the
middle number changes (0.1.x to 0.2.0), later versions only when the first one does; the changelog says what to do.
Public editor classes may change in any release, except interfaces such as `IWorldBakeProcessor`.

## Good to know

- Do not edit files inside the package: Unity discards the changes. Change them in the source project and release.
- A build with a world sets **Project Settings > Graphics > BatchRendererGroup Variants** to **Keep All**. Without it,
  foliage is invisible in builds.

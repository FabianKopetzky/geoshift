# Geoshift

Build and ship volumetric low poly open worlds in URP. Requires Unity 6000.6 or newer and
the Linear colour space (the default of Unity's URP templates; Gamma is not tested).

## Install

**As an asset:** import Geoshift from the Asset Store or from its `.unitypackage`. It goes to `Assets/Geoshift`. The
project needs the Universal Render Pipeline.

**As a package:** in **Window > Package Management > Package Manager**, choose **+ > Install package from git URL** and
enter the URL of the Geoshift repository. To stay on one version, add it to the URL: `...geoshift.git#v0.2.0`.

Use one form at a time. With both, every script exists twice and nothing compiles.

## First world

1. **Tools > Geoshift > New World...** creates a world, its data folder and a scene in `Assets/_WorldData`.
2. **Tools > Geoshift > World** holds all tools: sculpt, paint, foliage, objects, zones, map, bake.
3. Press Play. The world is baked and streamed around the main camera. Player builds include it automatically.

## Update

Commit your project first. Your worlds live in `Assets/_WorldData`. An update never changes them; the first bake
afterwards rebuilds the baked data once.

- **Asset:** close your scenes, delete the folder `Assets/Geoshift` and import the new version. Importing over the old
  folder would keep files that no longer exist.
- **Package:** **Tools > Geoshift > Update Package** installs the newest release. To go back, restore
  `Packages/manifest.json` and `Packages/packages-lock.json`.

To switch between asset and package, close your scenes, remove the one form and install the other in the same or a newer
version. Scenes, prefabs and worlds keep their references. Do not save scenes while Geoshift is missing.

## What stays compatible

Every release keeps what your project refers to:

- assets and scripts used by your scenes, prefabs and materials,
- the runtime API, serialized fields and enum values, shader names and properties.

Versions below 1.0.0 break compatibility only when the
middle number changes (0.1.x to 0.2.0), later versions only when the first one does; the release notes say what to do.
Public editor classes may change in any release, except interfaces such as `IWorldBakeProcessor`.

## Good to know

- Do not edit Geoshift's own files: an update replaces them.
- A build with a world sets **Project Settings > Graphics > BatchRendererGroup Variants** to **Keep All**. Without it,
  foliage is invisible in builds.

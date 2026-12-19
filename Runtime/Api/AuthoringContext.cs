using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Materials;
using LowPolyWorldbuilder.Terrain.Meshing;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Everything an authoring tool works with for one world (T-07): the field, its storage and data store, the tile
    /// extent and the editor mesh view. Created by the editor host; tools never care whether the editor is in Edit Mode
    /// or Play Mode. Undo joins in T-09.
    /// </summary>
    public sealed class AuthoringContext : IDisposable
    {
        private readonly NativeScope _scope;
        private readonly PaletteBinder _palette;
        private readonly Material _material;
        private readonly Dictionary<Type, object> _services = new Dictionary<Type, object>();
        private TileExtent _extent;
        private int _busy;

        /// <summary>Loads a world from its data folder and starts meshing it under <paramref name="parent"/>.</summary>
        /// <param name="asset">World settings and extent.</param>
        /// <param name="dataFolder">Absolute path of the world's data folder.</param>
        /// <param name="parent">Transform the hidden, non-saved section renderers are created under.</param>
        /// <param name="terrainShader">Terrain shader (normally <see cref="WorldResources.TerrainShader"/>).</param>
        public AuthoringContext(WorldAsset asset, string dataFolder, Transform parent, Shader terrainShader)
            : this(asset, dataFolder, parent, terrainShader, false)
        {
        }

        /// <summary>
        /// Opens a world for authoring. With <paramref name="lazy"/> the field is loaded in the background, nearest to the
        /// viewer first (T-43, NF-P06): <see cref="Update"/> continues it, operations load what they read at once, and
        /// <see cref="EnsureFieldLoaded"/> completes it for whole-world work.
        /// </summary>
        public AuthoringContext(WorldAsset asset, string dataFolder, Transform parent, Shader terrainShader, bool lazy)
        {
            Asset = asset ? asset : throw new ArgumentNullException(nameof(asset));
            _scope = new NativeScope("Authoring " + asset.name);
            Storage = new WorldStorage(asset, new WorldDataStore(dataFolder));
            Field = Storage.CreateField(_scope);
            if (lazy)
            {
                Storage.Attach(Field);
                Storage.BeginLazyLoad(Field);
            }
            else
            {
                Storage.LoadAll(Field);
                Storage.Attach(Field);
            }

            Foliage = Storage.CreateFoliage(_scope);
            Storage.LoadFoliage(Foliage);
            Zones = Storage.LoadZones();
            Protection = Storage.LoadProtection();
            Field.Protection = Protection;

            _extent = TileExtent.Create(asset.TileSizeBricks, Allocator.Persistent, math.max(16, asset.Tiles.Count * 2));
            foreach (Vector2Int t in asset.Tiles)
            {
                _extent.Tiles.Add(new int2(t.x, t.y));
            }

            _palette = new PaletteBinder(asset.Palette, asset.MaterialBlendMode);
            _material = new Material(terrainShader) { name = "LPW Terrain (" + asset.name + ")", hideFlags = HideFlags.HideAndDontSave };
            ApplyShading();
            _viewSettings = new FieldMeshViewSettings
            {
                Material = _material,
                Mesh = asset.CreateMeshSettings(),
                MaxSectionsPerFrame = 64,
                HideFlags = HideFlags.HideAndDontSave,
                Extent = _extent,
            };
            MeshView = new FieldMeshView(Field, parent, _viewSettings);
            MeshView.MarkAllDirty();
        }

        /// <summary>World settings.</summary>
        public WorldAsset Asset { get; }

        /// <summary>The authoring field.</summary>
        public TerrainField Field { get; }

        /// <summary>The world's foliage instances (T-23): edited by the foliage tools, saved with <see cref="Save"/>.</summary>
        public FoliageGrid Foliage { get; }

        /// <summary>The world's zones (T-34): edited by the Zone tool, saved with <see cref="Save"/>.</summary>
        public ZoneSet Zones { get; }

        /// <summary>The world's protection volumes (T-39): no op changes terrain inside an enabled one. Saved with <see cref="Save"/>.</summary>
        public ProtectionList Protection { get; }

        /// <summary>Loads and saves the field.</summary>
        public WorldStorage Storage { get; }

        /// <summary>The world's data folder.</summary>
        public WorldDataStore Store => Storage.Store;

        /// <summary>The tile extent (mirrors <see cref="WorldAsset.Tiles"/>).</summary>
        public TileExtent Extent => _extent;

        /// <summary>Editor mesh view of the field.</summary>
        public FieldMeshView MeshView { get; }

        /// <summary>True when field changes have not been saved yet.</summary>
        public bool HasUnsavedChanges
        {
            get
            {
                Storage.CollectChanges();
                return Store.DirtyTiles.Count > 0 || Foliage.DirtyTiles.Count > 0 || Zones.IsDirty || Protection.IsDirty;
            }
        }

        /// <summary>
        /// True while a long-running job reads the field (T-14: an asynchronous fill). Tools must not edit the field
        /// then; <see cref="BeginBusy"/> and <see cref="EndBusy"/> bracket such jobs.
        /// </summary>
        public bool IsBusy => _busy > 0;

        /// <summary>True while field tiles are still being loaded (lazy loading, T-43).</summary>
        public bool IsLoading => !Storage.IsFullyLoaded;

        /// <summary>Field tiles still to load.</summary>
        public int PendingTileCount => Storage.PendingTileCount;

        /// <summary>Main-thread time per <see cref="Update"/> for importing loaded tiles, in milliseconds.</summary>
        public double LoadBudgetMilliseconds { get; set; } = 12.0;

        /// <summary>Loads the rest of the field now (whole-world work: bake, scatter, validation, captures).</summary>
        public void EnsureFieldLoaded() => Storage.EnsureAllLoaded();

        /// <summary>Marks the start of a job that reads the field asynchronously.</summary>
        public void BeginBusy() => _busy++;

        /// <summary>Marks the end of a job started with <see cref="BeginBusy"/>.</summary>
        public void EndBusy() => _busy = Math.Max(0, _busy - 1);

        /// <summary>Binds the world's material palette and blend mode (T-13).</summary>
        public PaletteBinder Palette => _palette;

        /// <summary>The terrain material of the editor view.</summary>
        public Material TerrainMaterial => _material;

        /// <summary>
        /// A material drawn instead of <see cref="TerrainMaterial"/> (T-15 x-ray view), or null for the normal material.
        /// Swaps the material on the section renderers without remeshing.
        /// </summary>
        public Material MaterialOverride
        {
            get => MeshView.Material == _material ? null : MeshView.Material;
            set => MeshView.Material = value != null ? value : _material;
        }

        /// <summary>
        /// Applies changed palette, blend mode and shading settings, then remeshes changed sections nearest to
        /// <paramref name="viewer"/> first. Call once per editor or player frame.
        /// </summary>
        public void Update(float3 viewer)
        {
            Storage.Pump(viewer, LoadBudgetMilliseconds);
            _palette.Sync(Asset.Palette, Asset.MaterialBlendMode);
            ApplyShading();
            ApplyMeshSettings();
            MeshView.Update(viewer);
        }

        /// <summary>Copies shading settings from the asset to the terrain material (no-op when unchanged).</summary>
        public void ApplyShading()
        {
            float style = (float)Asset.ShadingStyle;
            if (_material.GetFloat(ShadingStyleId) != style)
            {
                _material.SetFloat(ShadingStyleId, style);
            }

            if (_material.GetFloat(HybridAngleId) != Asset.HybridAngle)
            {
                _material.SetFloat(HybridAngleId, Asset.HybridAngle);
            }
        }

        /// <summary>
        /// Remeshes everything when the asset's mesher settings changed (jitter, the Rocky style and its rock settings),
        /// so the editor view follows the inspector. No-op when unchanged.
        /// </summary>
        private void ApplyMeshSettings()
        {
            MeshSettings wanted = Asset.CreateMeshSettings();
            MeshSettings current = _viewSettings.Mesh;
            if (wanted.Jitter == current.Jitter && wanted.Seed == current.Seed && wanted.Rock.Equals(current.Rock))
            {
                return;
            }

            _viewSettings.Mesh = wanted;
            MeshView.MarkAllDirty();
        }

        private readonly FieldMeshViewSettings _viewSettings;

        private static readonly int ShadingStyleId = Shader.PropertyToID("_ShadingStyle");
        private static readonly int HybridAngleId = Shader.PropertyToID("_HybridAngle");

        /// <summary>
        /// Adds a tile to the extent: it starts flat at the asset's base height and blends into neighbouring tiles
        /// (DECISIONS.md P-6). The asset is changed too; the caller records undo and marks the asset dirty.
        /// </summary>
        /// <returns>False if the tile already exists.</returns>
        public bool AddTile(int2 tile, float blendMetres = TileOperations.DefaultBlendMetres) => AddTile(tile, blendMetres, null);

        /// <summary>
        /// <see cref="AddTile(int2, float)"/> that reports every brick to <paramref name="recorder"/> before it is written
        /// (the editor's terrain undo).
        /// </summary>
        /// <returns>False if the tile already exists.</returns>
        public bool AddTile(int2 tile, float blendMetres, IFieldEditRecorder recorder)
        {
            if (!TileOperations.AddTile(Field, ref _extent, tile, Asset.BaseHeight, (byte)Asset.BaseMaterial, blendMetres, recorder))
            {
                return false;
            }

            Asset.AddTile(tile);
            return true;
        }

        /// <summary>
        /// Removes a tile from the extent and deletes its terrain bricks (reported to <paramref name="recorder"/> first, may
        /// be null). Foliage, objects and zones on the tile are the caller's business. The asset is changed too; the
        /// caller records undo and marks the asset dirty.
        /// </summary>
        /// <returns>False if the tile is not part of the extent or is the last one.</returns>
        public bool RemoveTile(int2 tile, IFieldEditRecorder recorder = null)
        {
            if (_extent.Tiles.Count() <= 1 || !TileOperations.RemoveTile(Field, ref _extent, tile, recorder))
            {
                return false;
            }

            Asset.RemoveTile(tile);
            return true;
        }

        /// <summary>
        /// Makes the extent match <see cref="WorldAsset.Tiles"/> again, for example after undo or redo restored the asset.
        /// Meshes along every added or removed tile are rebuilt.
        /// </summary>
        /// <returns>True if the extent changed.</returns>
        public bool SyncExtent()
        {
            var wanted = new HashSet<int2>();
            foreach (Vector2Int t in Asset.Tiles)
            {
                wanted.Add(new int2(t.x, t.y));
            }

            var changed = new List<int2>();
            using (NativeArray<int2> current = _extent.Tiles.ToNativeArray(Allocator.Temp))
            {
                foreach (int2 t in current)
                {
                    if (!wanted.Remove(t))
                    {
                        _extent.Tiles.Remove(t);
                        changed.Add(t);
                    }
                }
            }

            foreach (int2 t in wanted)
            {
                _extent.Tiles.Add(t);
                changed.Add(t);
            }

            foreach (int2 t in changed)
            {
                TileOperations.MarkBorderDirty(Field, _extent, t);
            }

            if (changed.Count > 0)
            {
                Field.CommitEdits();
            }

            return changed.Count > 0;
        }

        /// <summary>
        /// Returns the service of type <typeparamref name="T"/> attached to this world, creating it on first use. Editor
        /// code keeps per-world state here (for example the undo stack), so it lives and dies with the loaded world.
        /// Services implementing <see cref="IDisposable"/> are disposed with the context, before the field.
        /// </summary>
        public T GetOrCreateService<T>(Func<AuthoringContext, T> create) where T : class
        {
            if (_services.TryGetValue(typeof(T), out object existing))
            {
                return (T)existing;
            }

            T service = create(this);
            _services[typeof(T)] = service;
            return service;
        }

        /// <summary>The attached service of type <typeparamref name="T"/>, or null.</summary>
        public T GetService<T>() where T : class => _services.TryGetValue(typeof(T), out object s) ? (T)s : null;

        /// <summary>Writes changed terrain and foliage tiles to the data folder.</summary>
        /// <returns>Number of tile files written or deleted.</returns>
        public int Save() => Storage.SaveDirty() + Storage.SaveFoliage(Foliage) + Storage.SaveZones(Zones) + Storage.SaveProtection(Protection) + Storage.SaveMarkers(MapMarker.CollectScene());

        /// <summary>Stops meshing, destroys the renderers and frees native memory. Unsaved changes are lost.</summary>
        public void Dispose()
        {
            foreach (object service in _services.Values)
            {
                (service as IDisposable)?.Dispose();
            }

            _services.Clear();
            MeshView.Dispose();
            Storage.Dispose();
            Foliage.Dispose();
            Field.Dispose();
            _extent.Dispose();
            _palette.Dispose();
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(_material);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(_material);
            }

            _scope.Dispose();
        }
    }
}

using System;
using System.IO;
using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Zones;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Editor.Baking
{
    /// <summary>
    /// The field and extent a bake reads: the open world's authoring field (including unsaved edits, marked busy so
    /// tools wait), or a temporary read-only copy loaded from the data folder when no scene has the world open.
    /// </summary>
    public sealed class BakeSource : IDisposable
    {
        private readonly AuthoringContext _context;
        private readonly NativeScope _scope;
        private readonly WorldStorage _storage;
        private TileExtent _ownedExtent;

        private BakeSource(WorldAsset asset, AuthoringContext context, NativeScope scope, WorldStorage storage, TerrainField field, TileExtent ownedExtent,
            FoliageGrid foliage, ZoneSet zones, MapMarkerSet markers)
        {
            Foliage = foliage;
            Zones = zones;
            Markers = markers;
            Asset = asset;
            _context = context;
            _scope = scope;
            _storage = storage;
            Field = field;
            _ownedExtent = ownedExtent;
            Extent = context != null ? context.Extent : ownedExtent;
        }

        /// <summary>The world.</summary>
        public WorldAsset Asset { get; }

        /// <summary>The field to bake.</summary>
        public TerrainField Field { get; }

        /// <summary>The tile extent.</summary>
        public TileExtent Extent { get; }

        /// <summary>The foliage to bake.</summary>
        public FoliageGrid Foliage { get; }

        /// <summary>The zones to bake (T-34), schema snapshot included.</summary>
        public ZoneSet Zones { get; }

        /// <summary>The markers authored in the World Scene (T-37).</summary>
        public MapMarkerSet Markers { get; }

        /// <summary>True if the bake reads the open world's authoring field.</summary>
        public bool UsesOpenWorld => _context != null;

        /// <summary>Opens the source for a world. Never writes the data folder.</summary>
        public static BakeSource Open(WorldAsset asset)
        {
            if (asset == null)
            {
                throw new ArgumentNullException(nameof(asset));
            }

            foreach (WorldAuthoring world in UnityEngine.Object.FindObjectsByType<WorldAuthoring>(FindObjectsInactive.Exclude))
            {
                if (world.Asset == asset && world.Context != null)
                {
                    world.Context.Field.CommitEdits();
                    world.Context.BeginBusy();
                    return new BakeSource(asset, world.Context, null, null, world.Context.Field, default, world.Context.Foliage, world.Context.Zones, MapMarker.CollectScene());
                }
            }

            string folder = asset.GetDataFolderPath();
            if (folder == null)
            {
                throw new InvalidOperationException("Save the world asset before baking.");
            }

            var scope = new NativeScope("Bake " + asset.name);
            var storage = new WorldStorage(asset, new WorldDataStore(folder));
            TerrainField field = storage.CreateField(scope);
            storage.LoadAll(field);
            FoliageGrid foliage = storage.CreateFoliage(scope);
            storage.LoadFoliage(foliage);
            TileExtent extent = TileExtent.Create(asset.TileSizeBricks, Allocator.Persistent, math.max(16, asset.Tiles.Count * 2));
            foreach (Vector2Int t in asset.Tiles)
            {
                extent.Tiles.Add(new int2(t.x, t.y));
            }

            return new BakeSource(asset, null, scope, storage, field, extent, foliage, storage.LoadZones(), storage.LoadMarkers());
        }

        /// <summary>The bake inputs for this source.</summary>
        public BakeContext CreateContext()
        {
            return new BakeContext
            {
                Name = Asset.name,
                Field = Field,
                Extent = Extent,
                Grid = Asset.CreateChunkGrid(),
                Jitter = Asset.Jitter,
                Seed = Asset.MeshSeed,
                LodLevels = Asset.LodLevels,
                FarTileChunks = Asset.FarTileChunks,
                Foliage = Foliage,
                Zones = Zones,
                Markers = Markers,
                FoliageTypes = Asset.FoliageTypes,
                Objects = ObjectRegistryStore.Update(Asset),
            };
        }

        /// <summary>Releases the busy mark or the temporary field.</summary>
        public void Dispose()
        {
            if (_context != null)
            {
                _context.EndBusy();
                return;
            }

            _storage?.Dispose();
            Foliage?.Dispose();
            Field?.Dispose();
            if (_ownedExtent.IsCreated)
            {
                _ownedExtent.Dispose();
            }

            _scope?.Dispose();
        }
    }

    /// <summary>
    /// Runs bakes in the background (BK-02): one at a time, advanced every editor update with a progress bar and a
    /// cancel button, cancelled before a domain reload. Survives closing the Bake window.
    /// </summary>
    public sealed class BakeService : ScriptableSingleton<BakeService>
    {
        [NonSerialized] private WorldBaker _baker;
        [NonSerialized] private BakeSource _source;
        [NonSerialized] private int _progressId;

        /// <summary>The world being baked, or null.</summary>
        public WorldAsset Current => _source?.Asset;

        /// <summary>True while a bake runs.</summary>
        public bool IsRunning => _baker != null;

        /// <summary>Progress of the running bake (0 to 1).</summary>
        public float Progress => _baker?.Progress ?? 0f;

        /// <summary>Phase of the running bake.</summary>
        public string Phase => _baker?.Phase ?? "";

        /// <summary>Statistics of the last finished bake in this editor session.</summary>
        [NonSerialized] public BakeStatistics LastStatistics;

        /// <summary>Raised when a bake finishes or is cancelled.</summary>
        public event Action<BakeStatistics> Finished;

        /// <summary>Starts baking a world in the background. Returns false if a bake is already running.</summary>
        public bool StartBake(WorldAsset asset)
        {
            if (IsRunning)
            {
                return false;
            }

            _source = BakeSource.Open(asset);
            try
            {
                _baker = new WorldBaker(_source.CreateContext(), ArchivePaths.EditorCacheFolder(asset.Guid));
                _baker.Begin();
            }
            catch
            {
                Cleanup();
                throw;
            }

            _progressId = UnityEditor.Progress.Start("Bake " + asset.name, "Baking chunks");
            UnityEditor.Progress.RegisterCancelCallback(_progressId, () =>
            {
                Cancel();
                return true;
            });
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            EditorApplication.quitting += Cancel;
            return true;
        }

        /// <summary>Cancels the running bake (what was baked stays in the cache; the archive is unchanged).</summary>
        public void Cancel()
        {
            if (_baker == null)
            {
                return;
            }

            _baker.Cancel();
            End();
        }

        /// <summary>Bakes a world on the calling thread and returns the statistics (batch mode, tests, benchmarks).</summary>
        public static BakeStatistics BakeNow(WorldAsset asset, string cacheFolder = null) => BakeNow(asset, cacheFolder, null);

        /// <summary>
        /// Bakes a world on the calling thread (Play Mode, builds, command line). <paramref name="progress"/> gets the
        /// progress and phase about every 100 ms and cancels the bake by returning true.
        /// </summary>
        public static BakeStatistics BakeNow(WorldAsset asset, string cacheFolder, Func<float, string, bool> progress)
        {
            using (BakeSource source = BakeSource.Open(asset))
            using (var baker = new WorldBaker(source.CreateContext(), cacheFolder ?? ArchivePaths.EditorCacheFolder(asset.Guid)))
            {
                BakeStatistics stats = baker.RunToCompletion(progress);
                WorldLog.Info("Bake", stats.ToString(), asset);
                return stats;
            }
        }

        /// <summary>Deletes a world's bake cache and archive.</summary>
        public static void Clean(WorldAsset asset)
        {
            WorldBaker.Clean(ArchivePaths.EditorCacheFolder(asset.Guid));
        }

        /// <summary>The last bake report of a world (from its cache folder), or null.</summary>
        public static string ReadLastReport(WorldAsset asset)
        {
            string path = WorldBaker.ReportPath(ArchivePaths.EditorCacheFolder(asset.Guid));
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }

        private void Tick()
        {
            if (_baker == null)
            {
                return;
            }

            try
            {
                bool running = _baker.Step(8.0);
                UnityEditor.Progress.Report(_progressId, _baker.Progress, _baker.Phase);
                if (!running)
                {
                    End();
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                _baker.Cancel();
                End();
            }
        }

        private void End()
        {
            BakeStatistics stats = _baker.Statistics;
            WorldLog.Info("Bake", stats.ToString(), _source?.Asset);
            if (UnityEditor.Progress.Exists(_progressId))
            {
                UnityEditor.Progress.Finish(_progressId, stats.Cancelled ? UnityEditor.Progress.Status.Canceled : UnityEditor.Progress.Status.Succeeded);
            }

            Cleanup();
            LastStatistics = stats;
            Finished?.Invoke(stats);
        }

        private void Cleanup()
        {
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= Cancel;
            EditorApplication.quitting -= Cancel;
            _baker?.Dispose();
            _baker = null;
            _source?.Dispose();
            _source = null;
        }
    }
}

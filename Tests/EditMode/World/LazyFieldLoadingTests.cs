using System.Collections.Generic;
using System.IO;
using System.Threading;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 (NF-P06): the editor opens a world before its field is loaded. Tiles arrive in the background, nearest to
    /// the viewer first; reads, raycasts and edits load what they touch at once, and nothing loaded counts as a change.
    /// </summary>
    public class LazyFieldLoadingTests
    {
        private const int Tiles = 4;
        private WorldAsset _asset;
        private string _folder;
        private GameObject _parent;
        private NativeScope _scope;
        private FieldOpRunner _runner;
        private readonly List<AuthoringContext> _contexts = new List<AuthoringContext>();

        [SetUp]
        public void SetUp()
        {
            _asset = ScriptableObject.CreateInstance<WorldAsset>();
            _asset.name = "LazyLoadTest";
            _asset.TileSize = 64;
            _asset.GroundBrickY = -1;
            _asset.SetTileRect(new int2(0, 0), new int2(Tiles - 1, Tiles - 1));
            _folder = Path.Combine(Application.temporaryCachePath, "LPW_LazyLoadTest", _asset.DataFolderName);
            if (Directory.Exists(_folder))
            {
                Directory.Delete(_folder, true);
            }

            _scope = new NativeScope("LazyFieldLoadingTests");
            _runner = new FieldOpRunner(_scope);
            using (var scope = new NativeScope("LazySetup"))
            using (var storage = new WorldStorage(_asset, new WorldDataStore(_folder)))
            {
                TerrainField field = storage.CreateField(scope);
                for (int z = 0; z < Tiles; z++)
                {
                    for (int x = 0; x < Tiles; x++)
                    {
                        TileOperations.FillFlat(field, new int2(x, z), _asset.TileSizeBricks, 3.5f + x * 2f + z * 5f, (byte)(1 + (x + z) % 3));
                    }
                }

                // A hill across four tiles, so tiles have dense bricks and shared borders.
                _runner.Apply(field, StampOp.Create(StampShape.Sphere, StampMode.SmoothUnion, new float3(128f, 20f, 128f), quaternion.identity, new float3(30f), 4f, 2f),
                    default, FieldOpSettings.Default);
                storage.SaveAll(field);
                field.Dispose();
            }

            _parent = new GameObject("LazyLoadTestRoot");
        }

        [TearDown]
        public void TearDown()
        {
            foreach (AuthoringContext c in _contexts)
            {
                c.Dispose();
            }

            _contexts.Clear();
            _runner.Dispose();
            Object.DestroyImmediate(_parent);
            Object.DestroyImmediate(_asset);
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private AuthoringContext Open(bool lazy)
        {
            var c = new AuthoringContext(_asset, _folder, _parent.transform, WorldResources.Load().TerrainShader, lazy);
            _contexts.Add(c);
            return c;
        }

        private static float3 TileCenter(int x, int z) => new float3(x * 64f + 32f, 30f, z * 64f + 32f);

        private HashSet<int2> LoadedTiles(AuthoringContext c)
        {
            var tiles = new HashSet<int2>();
            using (var bricks = new NativeList<int3>(Allocator.Temp))
            {
                c.Field.GetLoadedBrickCoords(bricks);
                foreach (int3 b in bricks)
                {
                    tiles.Add(FieldTileSerializer.BrickToTile(b, _asset.TileSizeBricks));
                }
            }

            return tiles;
        }

        [Test]
        public void OpeningReadsNothingAndTilesArriveNearestFirst()
        {
            AuthoringContext eager = Open(false);
            AuthoringContext lazy = Open(true);
            Assert.That(lazy.IsLoading, Is.True);
            Assert.That(lazy.PendingTileCount, Is.EqualTo(Tiles * Tiles));
            Assert.That(lazy.Field.BrickCount, Is.Zero, "nothing is read while the world opens");

            lazy.Storage.MaxParallelReads = 1;
            var order = new List<int2>();
            int guard = 0;
            while (lazy.IsLoading && ++guard < 100000)
            {
                HashSet<int2> before = LoadedTiles(lazy);
                if (lazy.Storage.Pump(TileCenter(3, 3), 1000.0) == 0)
                {
                    Thread.Sleep(1);
                    continue;
                }

                foreach (int2 t in LoadedTiles(lazy))
                {
                    if (!before.Contains(t))
                    {
                        order.Add(t);
                    }
                }
            }

            Assert.That(lazy.IsLoading, Is.False);
            Assert.That(order[0], Is.EqualTo(new int2(3, 3)), "the viewer's tile first");
            Assert.That(order[order.Count - 1], Is.EqualTo(new int2(0, 0)), "the farthest tile last");
            Assert.That(lazy.Field.ComputeContentHash(), Is.EqualTo(eager.Field.ComputeContentHash()));
            Assert.That(lazy.HasUnsavedChanges, Is.False, "loaded tiles are not changes");
        }

        [Test]
        public void ReadsRaycastsAndEditsLoadWhatTheyTouch()
        {
            AuthoringContext eager = Open(false);
            AuthoringContext lazy = Open(true);

            // A point read in a tile nobody loaded yet.
            var voxel = new int3(150, 18, 140);
            Assert.That(lazy.Field.GetVoxel(voxel).Distance, Is.EqualTo(eager.Field.GetVoxel(voxel).Distance));

            // A raycast that crosses unloaded tiles.
            using var raycaster = new FieldRaycaster(_scope);
            Assert.That(raycaster.Raycast(eager.Field, new float3(10f, 40f, 230f), new float3(1f, -0.12f, 0f), 400f, out FieldHit expected), Is.True);
            Assert.That(raycaster.Raycast(lazy.Field, new float3(10f, 40f, 230f), new float3(1f, -0.12f, 0f), 400f, out FieldHit hit), Is.True);
            Assert.That(math.distance(hit.Position, expected.Position), Is.LessThan(1e-3f));

            // The surface height search used by the tools.
            Assert.That(TileOperations.TrySurfaceHeight(lazy.Field, new int2(20, 200), 60f, 100, out float h), Is.True);
            Assert.That(TileOperations.TrySurfaceHeight(eager.Field, new int2(20, 200), 60f, 100, out float he), Is.True);
            Assert.That(h, Is.EqualTo(he).Within(1e-4f));

            // An edit in a tile that is not loaded: the same result as on the loaded field, and only its tiles are dirty.
            StampOp op = StampOp.Create(StampShape.Sphere, StampMode.Subtract, new float3(200f, 10f, 40f), quaternion.identity, new float3(8f), 1f, 1f);
            _runner.Apply(eager.Field, op, eager.Extent, FieldOpSettings.Default);
            _runner.Apply(lazy.Field, op, lazy.Extent, FieldOpSettings.Default);
            Assert.That(lazy.IsLoading, Is.True, "an edit loads only the tiles it touches");
            lazy.Storage.CollectChanges();
            Assert.That(lazy.Store.DirtyTiles, Is.EquivalentTo(new[] { new int2(3, 0) }));

            lazy.EnsureFieldLoaded();
            Assert.That(lazy.IsLoading, Is.False);
            Assert.That(lazy.Field.ComputeContentHash(), Is.EqualTo(eager.Field.ComputeContentHash()));
            lazy.Storage.CollectChanges();
            Assert.That(lazy.Store.DirtyTiles, Is.EquivalentTo(new[] { new int2(3, 0) }), "loading the rest marks nothing dirty");
        }

        [Test]
        public void SavingWhileLoadingKeepsTheTilesNotLoadedYet()
        {
            AuthoringContext eager = Open(false);
            StampOp op = StampOp.Create(StampShape.Sphere, StampMode.Add, new float3(40f, 12f, 40f), quaternion.identity, new float3(6f), 1f, 2f);
            _runner.Apply(eager.Field, op, eager.Extent, FieldOpSettings.Default);
            ulong expected = eager.Field.ComputeContentHash();

            AuthoringContext lazy = Open(true);
            _runner.Apply(lazy.Field, op, lazy.Extent, FieldOpSettings.Default);
            Assert.That(lazy.IsLoading, Is.True);
            lazy.Storage.SaveDirty();
            lazy.Dispose();
            _contexts.Remove(lazy);

            AuthoringContext reopened = Open(false);
            Assert.That(reopened.Field.ComputeContentHash(), Is.EqualTo(expected));
        }
    }
}

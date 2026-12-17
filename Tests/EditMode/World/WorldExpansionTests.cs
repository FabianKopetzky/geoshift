using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Editor.Objects;
using LowPolyWorldbuilder.Editor.Painting;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>X-1: adding and removing world tiles from the editor (undo, contents, files) and the foliage and object view layers.</summary>
    public class WorldExpansionTests
    {
        private const string Folder = "Assets/LPWTestTempX1";
        private const string GrassPath = "Assets/PolyG/Low Poly Nature Pack - Lite/Prefabs/Vegetation/Grass_01.prefab";
        private readonly List<Object> _cleanup = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
        }

        [TearDown]
        public void TearDown()
        {
            EditorLayerRegistry.instance.SetVisible(FoliageLayerToggle.LayerId, true);
            EditorLayerRegistry.instance.SetVisible(ObjectLayerToggle.LayerId, true);
            EditorWorldHost.ReleaseAll();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (Object o in _cleanup)
            {
                if (o != null)
                {
                    Object.DestroyImmediate(o);
                }
            }

            _cleanup.Clear();
            AssetDatabase.DeleteAsset(Folder);
            string full = Path.GetFullPath(Folder);
            if (Directory.Exists(full))
            {
                Directory.Delete(full, true);
            }
        }

        [Test]
        public void GhostTilesSurroundTheExtent()
        {
            AuthoringContext context = Load();
            List<int2> ghosts = WorldExpansion.Candidates(context.Asset);
            Assert.That(ghosts.Count, Is.EqualTo(12), "a 2 × 2 world has 12 free tiles around it (sides and corners)");
            Assert.That(ghosts, Has.Member(new int2(1, 0)));
            Assert.That(ghosts, Has.Member(new int2(-2, -2)));
            Assert.That(ghosts, Has.No.Member(new int2(0, 0)));
        }

        [Test]
        public void AddingATileIsOneUndoStep()
        {
            AuthoringContext context = Load();
            var tile = new int2(1, 0);
            Undo.IncrementCurrentGroup();
            Assert.That(WorldExpansion.Add(context, tile), Is.True);
            Assert.That(context.Asset.ContainsTile(tile) && context.Extent.Tiles.Contains(tile), Is.True);
            Assert.That(TileOperations.TrySurfaceHeight(context.Field, new int2(100, 32), 50f, 100, out float h), Is.True);
            Assert.That(h, Is.EqualTo(5f).Within(0.05f), "the new tile starts at the base height");
            Assert.That(WorldExpansion.Candidates(context.Asset), Has.No.Member(tile));

            Undo.PerformUndo();
            Assert.That(context.Asset.ContainsTile(tile), Is.False, "asset");
            Assert.That(context.Extent.Tiles.Contains(tile), Is.False, "extent follows the asset");
            Assert.That(TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, tile).Count, Is.Zero, "terrain undone");

            Undo.PerformRedo();
            Assert.That(context.Asset.ContainsTile(tile) && context.Extent.Tiles.Contains(tile), Is.True, "redo");
            Assert.That(TileOperations.TrySurfaceHeight(context.Field, new int2(100, 32), 50f, 100, out h), Is.True);
            Assert.That(h, Is.EqualTo(5f).Within(0.05f));
        }

        [Test]
        public void RemovingATileDeletesItsContentsAndUndoBringsThemBack()
        {
            AuthoringContext context = Load();
            var tile = new int2(0, 0);
            var neighbour = new int2(-1, 0);
            var grass = ScriptableObject.CreateInstance<FoliageType>();
            _cleanup.Add(grass);
            grass.AddVariant(AssetDatabase.LoadAssetAtPath<GameObject>(GrassPath));
            int typeId = context.Foliage.Types.GetOrAdd(grass);
            for (int i = 0; i < 20; i++)
            {
                context.Foliage.Add(new float3(10f + i, 5f, 20f), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)i);
                context.Foliage.Add(new float3(-10f - i, 5f, 20f), typeId, 0, quaternion.identity, new float3(1f), new float3(0f, 1f, 0f), (uint)(100 + i));
            }

            var rock = new GameObject("Rock");
            rock.transform.position = new Vector3(30f, 5f, 30f);
            rock.AddComponent<WorldObject>().EnsureGuid();
            var other = new GameObject("Other Rock");
            other.transform.position = new Vector3(-30f, 5f, 30f);
            other.AddComponent<WorldObject>().EnsureGuid();
            context.Save();

            int bricks = TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, tile).Count;
            int neighbourBricks = TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, neighbour).Count;
            Assert.That(bricks, Is.GreaterThan(0));
            TileContents contents = WorldExpansion.Inspect(context, tile);
            Assert.That(contents.Foliage, Is.EqualTo(20));
            Assert.That(contents.Objects.Count, Is.EqualTo(1));

            Undo.IncrementCurrentGroup();
            Assert.That(WorldExpansion.Remove(context, tile), Is.True);
            Assert.That(context.Asset.ContainsTile(tile) || context.Extent.Tiles.Contains(tile), Is.False);
            Assert.That(TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, tile).Count, Is.Zero, "terrain deleted");
            Assert.That(TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, neighbour).Count, Is.EqualTo(neighbourBricks), "neighbour untouched");
            Assert.That(context.Foliage.GetTile(tile) == null || context.Foliage.GetTile(tile).Count == 0, Is.True, "foliage deleted");
            Assert.That(context.Foliage.GetTile(neighbour).Count, Is.EqualTo(20), "neighbour foliage stays");
            Assert.That(rock == null, Is.True, "object on the tile deleted");
            Assert.That(other != null, Is.True, "object on the neighbour stays");

            // Saving deletes the tile's data files.
            context.Save();
            Assert.That(context.Store.HasTile(tile), Is.False, "terrain file deleted");
            Assert.That(File.Exists(context.Store.FoliageTilePath(tile)), Is.False, "foliage file deleted");

            Undo.PerformUndo();
            Assert.That(context.Asset.ContainsTile(tile) && context.Extent.Tiles.Contains(tile), Is.True, "tile back");
            Assert.That(TileOperations.BricksInTile(context.Field, context.Extent.TileBricks, tile).Count, Is.EqualTo(bricks), "terrain back");
            Assert.That(context.Foliage.GetTile(tile).Count, Is.EqualTo(20), "foliage back");
            Assert.That(WorldExpansion.Inspect(context, tile).Objects.Count, Is.EqualTo(1), "object back");
            Assert.That(context.HasUnsavedChanges, Is.True, "the restored tile is saved again");
        }

        [Test]
        public void TheLastTileStays()
        {
            AuthoringContext context = Load();
            Assert.That(WorldExpansion.Remove(context, new int2(-1, -1)), Is.True);
            Assert.That(WorldExpansion.Remove(context, new int2(0, -1)), Is.True);
            Assert.That(WorldExpansion.Remove(context, new int2(-1, 0)), Is.True);
            Assert.That(WorldExpansion.Remove(context, new int2(0, 0)), Is.False);
            Assert.That(context.Asset.Tiles.Count, Is.EqualTo(1));
            Assert.That(WorldExpansion.Remove(context, new int2(5, 5)), Is.False, "not part of the world");
        }

        [Test]
        public void FoliageAndObjectLayersHideOnlyInTheEditorView()
        {
            AuthoringContext context = Load();
            var rock = new GameObject("Rock");
            rock.transform.position = new Vector3(30f, 5f, 30f);
            rock.AddComponent<WorldObject>().EnsureGuid();
            EditorFoliageView foliage = EditorWorldHost.FoliageViewOf(context);

            EditorLayerRegistry.instance.SetVisible(FoliageLayerToggle.LayerId, false);
            EditorLayerRegistry.instance.SetVisible(ObjectLayerToggle.LayerId, false);
            EditorWorldHost.Refresh(Object.FindAnyObjectByType<WorldAuthoring>());
            Assert.That(foliage.Visible, Is.False, "foliage hidden");
            Assert.That(SceneVisibilityManager.instance.IsHidden(rock), Is.True, "object hidden in the Scene view");
            Assert.That(rock.activeSelf, Is.True, "the object itself is untouched");

            EditorLayerRegistry.instance.SetVisible(FoliageLayerToggle.LayerId, true);
            EditorLayerRegistry.instance.SetVisible(ObjectLayerToggle.LayerId, true);
            EditorWorldHost.Refresh(Object.FindAnyObjectByType<WorldAuthoring>());
            Assert.That(foliage.Visible, Is.True, "foliage shown again");
            Assert.That(SceneVisibilityManager.instance.IsHidden(rock), Is.False, "object shown again");
        }

        private static AuthoringContext Load()
        {
            WorldCreator.Create(new WorldCreationSettings
            {
                Name = "ExpandWorld",
                Folder = Folder,
                TileSize = 64,
                TileCount = new int2(2, 2),
                StartState = WorldStartState.Flat,
                BaseHeight = 5f,
            });
            WorldAuthoring world = Object.FindAnyObjectByType<WorldAuthoring>();
            Assert.That(world, Is.Not.Null);
            AuthoringContext context = EditorWorldHost.Refresh(world);
            Assert.That(context, Is.Not.Null);
            return context;
        }
    }
}

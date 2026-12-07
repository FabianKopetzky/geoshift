using System;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LowPolyWorldbuilder.Editor.Core
{
    /// <summary>Starting state of a new world (WA-04).</summary>
    public enum WorldStartState
    {
        /// <summary>No terrain; the extent is defined, sculpting adds terrain later.</summary>
        Empty,

        /// <summary>Flat ground at the base height over the whole extent.</summary>
        Flat,
    }

    /// <summary>A resolution preset (DECISIONS.md P-7).</summary>
    public readonly struct ResolutionPreset
    {
        /// <summary>Display name.</summary>
        public readonly string Name;

        /// <summary>Voxel size in metres.</summary>
        public readonly float VoxelSize;

        /// <summary>Creates a preset.</summary>
        public ResolutionPreset(string name, float voxelSize)
        {
            Name = name;
            VoxelSize = voxelSize;
        }

        /// <summary>The presets: Coarse 2 m, Standard 1 m (default), Fine 0.75 m, Very fine 0.5 m.</summary>
        public static ResolutionPreset[] All() => new[]
        {
            new ResolutionPreset("Coarse (2 m)", 2f),
            new ResolutionPreset("Standard (1 m)", 1f),
            new ResolutionPreset("Fine (0.75 m)", 0.75f),
            new ResolutionPreset("Very fine (0.5 m)", 0.5f),
        };

        /// <summary>Index of the default preset in <see cref="All"/>.</summary>
        public const int DefaultIndex = 1;
    }

    /// <summary>Settings for <see cref="WorldCreator.Create"/>.</summary>
    public sealed class WorldCreationSettings
    {
        /// <summary>World name: asset, data folder and scene are named after it.</summary>
        public string Name = "NewWorld";

        /// <summary>Project folder for the asset, data folder and scene (for example <c>Assets/_WorldData</c>).</summary>
        public string Folder = "Assets/_WorldData";

        /// <summary>Voxel size in metres.</summary>
        public float VoxelSize = 1f;

        /// <summary>Runtime chunk size in metres.</summary>
        public int ChunkSize = 64;

        /// <summary>Tile size in metres (64, 128 or 256).</summary>
        public int TileSize = 128;

        /// <summary>Number of tiles on X and Z at the start, centred on the origin.</summary>
        public int2 TileCount = new int2(4, 4);

        /// <summary>Starting state.</summary>
        public WorldStartState StartState = WorldStartState.Flat;

        /// <summary>Height of the flat ground (and of tiles added later) in metres.</summary>
        public float BaseHeight;

        /// <summary>Create and open a world scene.</summary>
        public bool CreateScene = true;
    }

    /// <summary>Creates a world: asset, data folder with the starting terrain, and a scene with the <c>World</c> root (T-07).</summary>
    public static class WorldCreator
    {
        /// <summary>Name of the scene root.</summary>
        public const string RootName = "World";

        /// <summary>Creates the world. Throws if an asset with the name already exists.</summary>
        /// <returns>The new asset.</returns>
        public static WorldAsset Create(WorldCreationSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.Name) || settings.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Invalid world name.");
            }

            string folder = settings.Folder.TrimEnd('/');
            EnsureFolder(folder);
            string assetPath = folder + "/" + settings.Name + ".asset";
            if (AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath) != null)
            {
                throw new InvalidOperationException("A world named " + settings.Name + " already exists in " + folder + ".");
            }

            var asset = ScriptableObject.CreateInstance<WorldAsset>();
            asset.VoxelSize = settings.VoxelSize;
            asset.ChunkSize = settings.ChunkSize;
            asset.TileSize = settings.TileSize;
            asset.BaseHeight = settings.BaseHeight;
            int2 min = -(settings.TileCount / 2);
            asset.SetTileRect(min, min + settings.TileCount - 1);
            if (settings.StartState == WorldStartState.Flat)
            {
                // Below the flat surface (minus the distance band) the field is implicit solid ground.
                float band = (FieldConstants.MaxDistance + 1f) * settings.VoxelSize;
                asset.GroundBrickY = (int)math.floor((settings.BaseHeight - band) / asset.BrickWorldSize);
            }

            AssetDatabase.CreateAsset(asset, assetPath);
            string dataFolder = asset.GetDataFolderPath(); // pins the data folder name
            AssetDatabase.SaveAssets();
            using (var scope = new NativeScope("WorldCreator"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            {
                storage.Store.EnsureCreated();
                if (settings.StartState == WorldStartState.Flat)
                {
                    TerrainField field = storage.CreateField(scope);
                    foreach (Vector2Int t in asset.Tiles)
                    {
                        TileOperations.FillFlat(field, new int2(t.x, t.y), asset.TileSizeBricks, settings.BaseHeight, SyntheticTerrainSource.GrassMaterial);
                    }

                    storage.SaveAll(field);
                    field.Dispose();
                }
            }

            // Writing the data folder makes the asset database re-import the folder; continue with the persistent instance.
            AssetDatabase.Refresh();
            asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);

            if (settings.CreateScene)
            {
                CreateScene(asset, folder + "/" + settings.Name + ".unity");
            }

            // A new scene unloads assets only referenced from managed code; return the live instance.
            return AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
        }

        /// <summary>Creates and saves a scene with a light, a camera and the <c>World</c> root; leaves it open.</summary>
        public static Scene CreateScene(WorldAsset asset, string scenePath)
        {
            string assetPath = AssetDatabase.GetAssetPath(asset);
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            // NewScene may unload the asset instance; reload it by path.
            asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            var root = new GameObject(RootName);
            root.AddComponent<WorldAuthoring>().Asset = asset;

            float extent = asset.TileWorldSize * 2f;
            Camera camera = Camera.main;
            if (camera != null)
            {
                camera.transform.SetPositionAndRotation(new Vector3(0f, asset.BaseHeight + extent * 0.35f, -extent * 0.6f), Quaternion.Euler(30f, 0f, 0f));
                camera.farClipPlane = Mathf.Max(1000f, extent * 4f);
            }

            EditorSceneManager.SaveScene(scene, scenePath);
            return scene;
        }

        private static void EnsureFolder(string folder)
        {
            if (AssetDatabase.IsValidFolder(folder))
            {
                return;
            }

            string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(parent))
            {
                throw new ArgumentException("The folder must be inside Assets.");
            }

            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}

using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// Builds the T-10 cliff-wall test world: 2 × 2 tiles of 64 m, flat ground at 2 m and a 30 m rock cliff whose face
    /// looks south (-z), to try Flatten, Level, Extrude and Undercut on. Rebuilding resets any sculpting saved into it.
    /// </summary>
    public static class T10CliffWallBuilder
    {
        /// <summary>Creates or rebuilds the world asset and its data.</summary>
        public static WorldAsset Build(string folder)
        {
            string assetPath = folder + "/T-10_CliffWorld.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<WorldAsset>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }

            asset.VoxelSize = 1f;
            asset.TileSize = 64;
            asset.GroundBrickY = -1;
            asset.BaseHeight = T10TerraformDemo.GroundHeight;
            asset.Jitter = 0.4f;
            asset.SetTileRect(new int2(-1, -1), new int2(0, 0));
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            string dataFolder = asset.GetDataFolderPath();
            if (Directory.Exists(dataFolder))
            {
                Directory.Delete(dataFolder, true);
            }

            using (var scope = new NativeScope("T10CliffWall"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            using (var runner = new FieldOpRunner(scope))
            {
                TerrainField field = storage.CreateField(scope);
                foreach (Vector2Int t in asset.Tiles)
                {
                    TileOperations.FillFlat(field, new int2(t.x, t.y), asset.TileSizeBricks, asset.BaseHeight, SyntheticTerrainSource.GrassMaterial);
                }

                T10TerraformDemo.BuildCliff(runner, field, default);
                storage.SaveAll(field);
                field.Dispose();
            }

            AssetDatabase.Refresh();
            return asset;
        }
    }
}

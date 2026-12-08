using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LowPolyWorldbuilder.Samples.Tickets
{
    /// <summary>
    /// Builds the T-12 cliff test world: 4 × 4 tiles of 64 m (256 m square) of gentle rolling terrain (about 3°), to try the Cliff tool
    /// on. Rebuilding resets any sculpting saved into it.
    /// </summary>
    public static class T12GentleHillsBuilder
    {
        /// <summary>Creates or rebuilds the world asset and its data.</summary>
        public static WorldAsset Build(string folder)
        {
            string assetPath = folder + "/T-12_CliffWorld.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<WorldAsset>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }

            asset.VoxelSize = 1f;
            asset.TileSize = 64;
            asset.GroundBrickY = -1;
            asset.BaseHeight = 6f;
            asset.Jitter = 0.4f;
            asset.SetTileRect(new int2(-2, -2), new int2(1, 1));
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            string dataFolder = asset.GetDataFolderPath();
            if (Directory.Exists(dataFolder))
            {
                Directory.Delete(dataFolder, true);
            }

            using (var scope = new NativeScope("T12GentleHills"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            {
                TerrainField field = storage.CreateField(scope);
                T12CliffDemo.BuildTerrain(field, 128);
                storage.SaveAll(field);
                field.Dispose();
            }

            AssetDatabase.Refresh();
            return asset;
        }
    }
}

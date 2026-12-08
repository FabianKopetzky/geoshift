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
    /// Builds the T-11 cave test world: 2 × 2 tiles of 64 m holding the 34 m test mountain, to try the Cave tool on.
    /// Rebuilding resets any sculpting saved into it.
    /// </summary>
    public static class T11CaveMountainBuilder
    {
        /// <summary>Creates or rebuilds the world asset and its data.</summary>
        public static WorldAsset Build(string folder)
        {
            string assetPath = folder + "/T-11_CaveWorld.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<WorldAsset>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }

            asset.VoxelSize = 1f;
            asset.TileSize = 64;
            asset.GroundBrickY = -1;
            asset.BaseHeight = T11CaveDemo.GroundHeight;
            asset.Jitter = 0.4f;
            asset.SetTileRect(new int2(-1, -1), new int2(0, 0));
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            string dataFolder = asset.GetDataFolderPath();
            if (Directory.Exists(dataFolder))
            {
                Directory.Delete(dataFolder, true);
            }

            using (var scope = new NativeScope("T11CaveMountain"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            {
                TerrainField field = storage.CreateField(scope);
                T11CaveDemo.BuildMountain(field);
                storage.SaveAll(field);
                field.Dispose();
            }

            AssetDatabase.Refresh();
            return asset;
        }
    }
}

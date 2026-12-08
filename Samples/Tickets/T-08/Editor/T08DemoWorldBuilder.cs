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
    /// Builds the T-08 picking test world: 2 × 2 tiles of 64 m with rolling ground, a rock mesa with a tunnel cave
    /// through it and a shelf that overhangs the ground by 14 m. The asset and its data folder sit next to the demo scene.
    /// </summary>
    public static class T08DemoWorldBuilder
    {
        /// <summary>Tunnel axis start and end and radius (metres).</summary>
        public static readonly float3 TunnelStart = new float3(-6f, 6f, 0f);

        /// <summary>Tunnel axis end.</summary>
        public static readonly float3 TunnelEnd = new float3(46f, 6f, 0f);

        /// <summary>Tunnel radius.</summary>
        public const float TunnelRadius = 4.5f;

        /// <summary>Creates or rebuilds the world asset and its terrain data.</summary>
        /// <returns>The world asset.</returns>
        public static WorldAsset Build(string folder)
        {
            string assetPath = folder + "/T-08_PickingWorld.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<WorldAsset>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }

            asset.VoxelSize = 1f;
            asset.TileSize = 64;
            asset.GroundBrickY = -2;
            asset.BaseHeight = 0f;
            asset.Jitter = 0.4f;
            asset.SetTileRect(new int2(-1, -1), new int2(0, 0));
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            string dataFolder = asset.GetDataFolderPath();
            if (Directory.Exists(dataFolder))
            {
                Directory.Delete(dataFolder, true);
            }

            using (var scope = new NativeScope("T08DemoWorld"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            {
                TerrainField field = storage.CreateField(scope);
                Fill(field);
                storage.SaveAll(field);
                field.Dispose();
            }

            AssetDatabase.Refresh();
            return asset;
        }

        /// <summary>Signed distance in metres of the demo terrain (negative is solid) and its material.</summary>
        public static float Sdf(float3 p, out byte material)
        {
            float ground = p.y - 1.5f * math.sin(p.x * 0.07f) * math.cos(p.z * 0.05f);
            float mesa = RoundBox(p - new float3(20f, 6f, 0f), new float3(18f, 14f, 22f), 3f);
            float shelf = RoundBox(p - new float3(20f, 17f, -30f), new float3(14f, 3f, 10f), 1f);
            float rock = math.min(mesa, shelf);
            float tunnel = Capsule(p, TunnelStart, TunnelEnd, TunnelRadius);
            float solid = math.max(math.min(ground, rock), -tunnel);
            material = rock < ground + 0.5f || tunnel < 1.5f ? SyntheticTerrainSource.RockMaterial : SyntheticTerrainSource.GrassMaterial;
            return solid;
        }

        private static void Fill(TerrainField field)
        {
            int groundY = field.GroundBrickY * field.BrickSize;
            for (int z = -64; z < 64; z++)
            {
                for (int y = groundY; y < 40; y++)
                {
                    for (int x = -64; x < 64; x++)
                    {
                        var v = new int3(x, y, z);
                        float d = Sdf(v, out byte material);
                        Voxel value = Voxel.FromDistance(d, material);
                        if (!value.Equals(field.DefaultValue(v >> field.BrickShift)))
                        {
                            field.SetVoxel(v, value);
                        }
                    }
                }
            }

            field.CommitEdits();
        }

        private static float RoundBox(float3 p, float3 half, float radius)
        {
            float3 q = math.abs(p) - (half - radius);
            return math.length(math.max(q, 0f)) + math.min(math.cmax(q), 0f) - radius;
        }

        private static float Capsule(float3 p, float3 a, float3 b, float r)
        {
            float3 pa = p - a;
            float3 ba = b - a;
            float h = math.saturate(math.dot(pa, ba) / math.dot(ba, ba));
            return math.length(pa - ba * h) - r;
        }
    }
}

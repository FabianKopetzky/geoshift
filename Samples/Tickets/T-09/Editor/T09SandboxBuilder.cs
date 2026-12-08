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
    /// Builds the T-09 sculpt sandbox world: 2 × 2 tiles of 64 m, flat ground with two mounds and a steep plateau to
    /// try Raise / Lower (also on walls), Smooth and undo on. Rebuilding resets any sculpting saved into it.
    /// </summary>
    public static class T09SandboxBuilder
    {
        /// <summary>Creates or rebuilds the sandbox world asset and its data.</summary>
        public static WorldAsset Build(string folder)
        {
            string assetPath = folder + "/T-09_SculptWorld.asset";
            var asset = AssetDatabase.LoadAssetAtPath<WorldAsset>(assetPath);
            if (asset == null)
            {
                asset = ScriptableObject.CreateInstance<WorldAsset>();
                AssetDatabase.CreateAsset(asset, assetPath);
            }

            asset.VoxelSize = 1f;
            asset.TileSize = 64;
            asset.GroundBrickY = -1;
            asset.BaseHeight = 2f;
            asset.Jitter = 0.4f;
            asset.SetTileRect(new int2(-1, -1), new int2(0, 0));
            EditorUtility.SetDirty(asset);
            AssetDatabase.SaveAssets();

            string dataFolder = asset.GetDataFolderPath();
            if (Directory.Exists(dataFolder))
            {
                Directory.Delete(dataFolder, true);
            }

            using (var scope = new NativeScope("T09Sandbox"))
            using (var storage = new WorldStorage(asset, new WorldDataStore(dataFolder)))
            using (var runner = new FieldOpRunner(scope))
            {
                TerrainField field = storage.CreateField(scope);
                foreach (Vector2Int t in asset.Tiles)
                {
                    TileOperations.FillFlat(field, new int2(t.x, t.y), asset.TileSizeBricks, asset.BaseHeight, SyntheticTerrainSource.GrassMaterial);
                }

                var soft = new float[BrushShape.FalloffResolution];
                var hard = new float[BrushShape.FalloffResolution];
                for (int i = 0; i < soft.Length; i++)
                {
                    float t = i / (float)(soft.Length - 1);
                    soft[i] = 1f - math.smoothstep(0f, 1f, t);
                    hard[i] = 1f - math.smoothstep(0.85f, 1f, t);
                }

                Raise(runner, field, new float3(-30f, 2f, -20f), new float3(10f), BrushShapeKind.Sphere, soft, 12, PushDirection.AveragedNormal);
                Raise(runner, field, new float3(-10f, 2f, 30f), new float3(14f, 10f, 8f), BrushShapeKind.Sphere, soft, 10, PushDirection.AveragedNormal);
                Raise(runner, field, new float3(28f, 2f, -10f), new float3(12f, 20f, 12f), BrushShapeKind.Box, hard, 14, PushDirection.WorldUp);
                storage.SaveAll(field);
                field.Dispose();
            }

            AssetDatabase.Refresh();
            return asset;
        }

        private static void Raise(FieldOpRunner runner, TerrainField field, float3 centre, float3 extents, BrushShapeKind kind, float[] falloff,
            int dabs, PushDirection direction)
        {
            var shape = new BrushShape { Kind = kind, Center = centre, Rotation = quaternion.identity, Extents = extents };
            shape.SetFalloff(falloff);
            for (int i = 0; i < dabs; i++)
            {
                runner.Apply(field, BrushOp.Create(shape, BrushOpMode.Raise, 1f, field.VoxelSize, 0.5f, direction));
            }
        }
    }
}

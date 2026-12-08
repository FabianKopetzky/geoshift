using LowPolyWorldbuilder.Baking;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Data;
using LowPolyWorldbuilder.Terrain.Fields;
using NUnit.Framework;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// Review finding after T-20: flat ground on a voxel plane sat at a different height per LOD (up to 12.5 cm at
    /// LOD3), so the LOD rings showed as squares with dotted lines along their borders. Every level must agree.
    /// </summary>
    public class LodFlatGroundTests
    {
        [TestCase(0f)]
        [TestCase(3.5f)]
        [TestCase(7.3f)]
        public unsafe void FlatGroundHasTheSameHeightAtEveryLod(float height)
        {
            using (var scope = new NativeScope("LodFlat"))
            {
                var field = new TerrainField(scope, 1f, FieldConstants.BrickShift, 1 << 12, -2, 1);
                TileExtent extent = TileExtent.Create(16, Allocator.Persistent);
                try
                {
                    for (int z = -1; z <= 1; z++)
                    {
                        for (int x = -1; x <= 1; x++)
                        {
                            TileOperations.FillFlat(field, new int2(x, z), 16, height, 1);
                            extent.Tiles.Add(new int2(x, z));
                        }
                    }

                    field.CommitEdits();
                    var grid = new ChunkGrid(1f, FieldConstants.BrickShift, 64f);
                    float lod0 = float.NaN;
                    var report = new System.Text.StringBuilder($"Flat ground at {height} m:");
                    for (int lod = 0; lod <= 3; lod++)
                    {
                        using (var baker = new TerrainChunkBaker(TerrainBakeSettings.Create(grid, 0.5f, 5u, lod), 1))
                        using (NativeParallelHashMap<int2, ChunkSummary> summaries = TerrainChunkBaker.SummarizeChunks(field, grid, Allocator.TempJob,
                                   TerrainBakeSettings.PadBricksFor(lod, grid.BrickSize)))
                        {
                            baker.Schedule(0, field.Snapshot, extent, int2.zero, summaries[int2.zero]);
                            NativeArray<byte> packed = baker.Complete(0, out ChunkBakeStats stats);
                            var raw = new NativeArray<byte>(stats.RawBytes + 8, Allocator.Temp);
                            TerrainChunkMesh mesh = TerrainChunkMesh.Create(Allocator.Temp);
                            try
                            {
                                int n = Lz4.Decompress((byte*)packed.GetUnsafeReadOnlyPtr(), packed.Length, (byte*)raw.GetUnsafePtr(), raw.Length);
                                Assert.That(TerrainBlob.Decode((byte*)raw.GetUnsafePtr(), n, ref mesh), Is.True);
                                float min = float.MaxValue, max = float.MinValue;
                                for (int s = 0; s < mesh.Sections.Length; s++)
                                {
                                    TerrainSectionInfo info = mesh.Sections[s];
                                    float oy = grid.SectionOrigin(new ChunkCoord(0, 0), info.SectionY).y;
                                    for (int i = 0; i < info.IndexCount; i++)
                                    {
                                        int v = info.Wide ? (int)mesh.Indices32[info.IndexStart + i] : mesh.Indices16[info.IndexStart + i];
                                        float y = oy + mesh.Vertices[info.VertexStart + v].Position.y;
                                        min = math.min(min, y);
                                        max = math.max(max, y);
                                    }
                                }

                                report.Append($" LOD{lod} {min:0.0000}..{max:0.0000};");
                                Assert.That(max - min, Is.LessThan(0.005f), $"LOD{lod} is flat");
                                if (lod == 0)
                                {
                                    lod0 = min;
                                }

                                Assert.That(math.abs(min - lod0), Is.LessThan(0.005f), $"LOD{lod} at the height of LOD0");
                            }
                            finally
                            {
                                raw.Dispose();
                                mesh.Dispose();
                            }
                        }
                    }

                    Debug.Log(report.ToString());
                }
                finally
                {
                    extent.Dispose();
                    field.Dispose();
                }
            }
        }
    }
}

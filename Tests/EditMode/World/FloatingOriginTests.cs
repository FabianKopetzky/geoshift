using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Maps;
using LowPolyWorldbuilder.Streaming.Instancing;
using LowPolyWorldbuilder.Zones;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>
    /// T-43 floating origin (WA-09), the pieces without a loaded world: the origin frame, origin-relative instanced data
    /// on the GPU, and Unity-space zone and map queries. The loaded world is tested in <c>FloatingOriginPlayModeTests</c>.
    /// </summary>
    public class FloatingOriginTests
    {
        [Test]
        public void TheFrameKeepsWholeMetresAndConvertsBothWays()
        {
            var frame = new OriginFrame();
            Assert.That(frame.IsIdentity);
            float3 applied = frame.Move(new float3(20480.4f, 0.2f, -3.6f));
            Assert.That(applied, Is.EqualTo(new float3(20480f, 0f, -4f)), "rounded to whole metres");
            Assert.That(frame.Offset, Is.EqualTo(new double3(20480, 0, -4)));
            Assert.That(frame.IsIdentity, Is.False);
            Assert.That(frame.ToUnity(new float3(20485.25f, 7f, 0f)), Is.EqualTo(new float3(5.25f, 7f, 4f)));
            Assert.That(frame.ToWorld(new float3(5.25f, 7f, 4f)), Is.EqualTo(new float3(20485.25f, 7f, 0f)));
            Assert.That(frame.Move(new float3(0.3f, 0f, 0f)), Is.EqualTo(float3.zero), "below half a metre: no shift");
            frame.Move(-applied);
            Assert.That(frame.IsIdentity, "back at the start");
        }

        [Test]
        public void InstancedMatricesAreUploadedRelativeToTheOrigin()
        {
            var frame = new OriginFrame();
            using (var renderer = new InstanceBatchRenderer(1024) { Origin = frame })
            {
                if (!renderer.Supported)
                {
                    Assert.Ignore("No graphics device.");
                }

                int first = Write(renderer, new float3(20480f, 10f, 0f), 10);
                Assert.That(renderer.ReadGpuMatrix(first, 3, out PackedMatrix gpu));
                Assert.That(gpu.C3, Is.EqualTo(new float3(20483f, 10f, 0f)), "no origin yet: world coordinates");

                frame.Move(new float3(20480f, 0f, 0f));
                renderer.Rebase();
                Assert.That(renderer.ReadGpuMatrix(first, 3, out gpu));
                Assert.That(gpu.C3, Is.EqualTo(new float3(3f, 10f, 0f)), "re-based: relative to the origin");
                Assert.That(gpu.C0, Is.EqualTo(new float3(1f, 0f, 0f)), "rotation untouched");
                Assert.That(renderer.TryGetInstance(first, 3, out _, out PackedMatrix cpu));
                Assert.That(cpu.C3, Is.EqualTo(new float3(20483f, 10f, 0f)), "the CPU copy and culling stay in world coordinates");

                int second = Write(renderer, new float3(20600f, 0f, 50f), 600);
                Assert.That(renderer.ReadGpuMatrix(second, 599, out gpu));
                Assert.That(gpu.C3, Is.EqualTo(new float3(120f + 599f, 0f, 50f)), "written after the shift: relative at once");
            }
        }

        private static int Write(InstanceBatchRenderer renderer, float3 start, int count)
        {
            int allocation = renderer.Allocate(count);
            var cull = new NativeArray<InstanceCullData>(count, Allocator.TempJob);
            var matrices = new NativeArray<PackedMatrix>(count, Allocator.TempJob);
            var tints = new NativeArray<float4>(count, Allocator.TempJob);
            for (int i = 0; i < count; i++)
            {
                float3 p = start + new float3(i, 0f, 0f);
                cull[i] = new InstanceCullData { Center = p, Radius = 1f, Scale = 1f, Group = 0, Id = i };
                matrices[i] = PackedMatrix.TRS(p, quaternion.identity, new float3(1f));
                tints[i] = new float4(1f);
            }

            renderer.Write(allocation, cull, matrices, tints);
            cull.Dispose();
            matrices.Dispose();
            tints.Dispose();
            return allocation;
        }

        [Test]
        public void ZoneAndMapQueriesTakeUnitySpacePositions()
        {
            var set = new ZoneSet();
            ZoneSchema schema = ZoneSchema.CreateStarter();
            set.SyncSchema(schema);
            Object.DestroyImmediate(schema);
            var zone = new ZoneDefinition { Name = "Far Valley", Priority = 0, Feather = 0f };
            zone.Shapes.Add(ZoneShape.CreatePolygon(new[] { new float2(20400f, -50f), new float2(20600f, -50f), new float2(20600f, 50f), new float2(20400f, 50f) }, -10f, 300f));
            set.Add(zone);

            var frame = new OriginFrame();
            var index = new ZoneIndex(set) { Origin = frame };
            Assert.That(index.GetZoneAt(new float3(20500f, 5f, 0f)).Name, Is.EqualTo("Far Valley"));
            frame.Move(new float3(20480f, 0f, 0f));
            Assert.That(index.GetZoneAt(new float3(20f, 5f, 0f)).Name, Is.EqualTo("Far Valley"), "Unity space after the shift");
            Assert.That(index.GetZoneAt(new float3(20500f, 5f, 0f)), Is.Null);
            Assert.That(index.SignedDistance(index.GetZoneByName("Far Valley"), new float3(20f, 150f, 0f)), Is.EqualTo(-50f).Within(1e-3f));

            var map = new WorldMap(null, index) { Origin = frame };
            MapMarkerType type = ScriptableObject.CreateInstance<MapMarkerType>();
            try
            {
                MarkerHandle h = map.AddMarker(type, new float3(5f, 0f, 2f));
                Assert.That(map.GetRecord(h.Slot).Position, Is.EqualTo(new float3(20485f, 0f, 2f)), "records keep world coordinates");
                Assert.That(map.TryGetPosition(h, out float3 back) && back.Equals(new float3(5f, 0f, 2f)), "and the API answers in Unity space");
                var found = new List<MarkerHandle>();
                Assert.That(map.GetMarkersInRect(new Rect(0f, 0f, 10f, 10f), found), Is.EqualTo(1), "Unity-space rectangle");
            }
            finally
            {
                Object.DestroyImmediate(type);
            }
        }
    }
}

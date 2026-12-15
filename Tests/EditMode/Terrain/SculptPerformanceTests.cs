using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    /// <summary>T-09 gate: a dab with a brush up to 16 voxels is visible within 50 ms; nothing blocks for more than 100 ms.</summary>
    public class SculptPerformanceTests
    {
        private NativeScope _scope;
        private TerrainField _field;
        private SyntheticTerrainSource _source;
        private GameObject _root;
        private FieldMeshView _view;
        private FieldOpRunner _runner;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("SculptPerformanceTests");
            _source = SyntheticTerrainSource.Create(20261207u, 256f, 4, Allocator.Persistent);
            _source.SolidGround = true;
            _source.GroundY = -8f;
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1 << 14, _source.GroundBrickY(1f, FieldConstants.BrickSize), SyntheticTerrainSource.RockMaterial);
            FieldGenerator.Generate(_field, _source, _source.BrickBounds(1f, _field.BrickSize));
            _root = new GameObject("SculptPerformanceTests");
            _view = new FieldMeshView(_field, _root.transform, new FieldMeshViewSettings { MaxSectionsPerFrame = 64, HideFlags = HideFlags.HideAndDontSave });
            _view.MarkAllDirty();
            while (_view.PendingCount > 0)
            {
                _view.Update(float3.zero);
            }

            _runner = new FieldOpRunner(_scope);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _view.Dispose();
            Object.DestroyImmediate(_root);
            _field.Dispose();
            _source.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        /// <summary>Applies one dab and meshes until done. Returns total and worst single-call time in ms.</summary>
        private (double total, double worstCall) DabUntilVisible(float3 centre, float radius, BrushOpMode mode)
        {
            var op = BrushOp.Create(TestFields.Brush(centre, radius), mode, 1f, 1f);
            var total = Stopwatch.StartNew();
            var call = Stopwatch.StartNew();
            FieldOpResult r = _runner.Apply(_field, op);
            double worst = call.Elapsed.TotalMilliseconds;
            Assert.That(r.BricksWritten, Is.GreaterThan(0));
            int updates = 0;
            do
            {
                call.Restart();
                _view.Update(centre);
                worst = math.max(worst, call.Elapsed.TotalMilliseconds);
                updates++;
            }
            while (_view.PendingCount > 0 && updates < 100);

            return (total.Elapsed.TotalMilliseconds, worst);
        }

        private float3 Surface(float x, float z) => new float3(x, _source.Height(new float2(x, z)), z);

        [Test]
        public void SixteenVoxelDabIsVisibleWithin50Milliseconds()
        {
            DabUntilVisible(Surface(-40f, 10f), 16f, BrushOpMode.Raise); // compile and warm up
            double worstTotal = 0.0;
            double worstCall = 0.0;
            for (int i = 0; i < 6; i++)
            {
                (double total, double call) = DabUntilVisible(Surface(-120f + i * 40f, -60f + i * 25f), 16f, (BrushOpMode)(i % 3));
                worstTotal = math.max(worstTotal, total);
                worstCall = math.max(worstCall, call);
            }

            UnityEngine.Debug.Log($"[Geoshift] 16-voxel dab visible after at most {worstTotal:F1} ms (worst single call {worstCall:F1} ms)");
            Assert.That(worstTotal, Is.LessThan(50.0), "ST-19: visible within 50 ms");
        }

        [Test]
        public void LargeBrushesNeverBlockFor100Milliseconds()
        {
            DabUntilVisible(Surface(-40f, 10f), 16f, BrushOpMode.Raise); // warm up
            (double total, double call) = DabUntilVisible(Surface(60f, 40f), 48f, BrushOpMode.Raise);
            UnityEngine.Debug.Log($"[Geoshift] 48-voxel dab visible after {total:F1} ms, worst single call {call:F1} ms");
            Assert.That(call, Is.LessThan(100.0), "ST-19: no call blocks for more than 100 ms");
        }
    }
}

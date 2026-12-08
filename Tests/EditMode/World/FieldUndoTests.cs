using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;

namespace LowPolyWorldbuilder.Tests
{
    public class FieldUndoTests
    {
        private NativeScope _scope;
        private FieldOpRunner _runner;
        private TerrainField _field;
        private FieldUndoStack _stack;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("FieldUndoTests");
            _runner = new FieldOpRunner(_scope);
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1024, -1, 1);
            TileOperations.FillFlat(_field, new int2(0, 0), 6, 6.4f, 1);
            _stack = new FieldUndoStack(_field);
        }

        [TearDown]
        public void TearDown()
        {
            _stack.Dispose();
            _runner.Dispose();
            _field.Dispose();
            Assert.That(_scope.LiveAllocationCount, Is.Zero, "Native leak");
            _scope.Dispose();
        }

        private void Stroke(ref Rng rng)
        {
            _stack.BeginRecording();
            int dabs = rng.NextInt(1, 4);
            for (int d = 0; d < dabs; d++)
            {
                float3 centre = new float3(rng.NextFloat(4f, 44f), 6.4f, rng.NextFloat(4f, 44f));
                BrushShape shape = TestFields.Brush(centre, rng.NextFloat(2f, 7f));
                var mode = (BrushOpMode)rng.NextInt(0, 3);
                _runner.Apply(_field, BrushOp.Create(shape, mode, rng.NextFloat(0.3f, 1f), 1f), default, FieldOpSettings.Default, _stack);
            }

            Assert.That(_stack.EndRecording("Test Stroke"), Is.True);
        }

        [Test]
        public void TwoHundredStrokesUndoAndRedoBitExactly()
        {
            var rng = new Rng(77u, 7);
            var hashes = new List<ulong> { _field.ComputeContentHash() };
            for (int i = 0; i < 200; i++)
            {
                Stroke(ref rng);
                hashes.Add(_field.ComputeContentHash());
            }

            Assert.That(hashes[200], Is.Not.EqualTo(hashes[0]));
            Assert.That(_stack.Count, Is.EqualTo(100), "Default depth is 100 strokes");
            _stack.MaxSteps = 1000;

            // The default depth keeps 100 strokes; rebuild with a deeper stack for the 200-step check.
            _stack.Dispose();
            _field.Dispose();
            _field = new TerrainField(_scope, 1f, FieldConstants.BrickShift, 1024, -1, 1);
            TileOperations.FillFlat(_field, new int2(0, 0), 6, 6.4f, 1);
            _stack = new FieldUndoStack(_field) { MaxSteps = 1000 };
            rng = new Rng(77u, 7);
            for (int i = 0; i < 200; i++)
            {
                Stroke(ref rng);
                Assert.That(_field.ComputeContentHash(), Is.EqualTo(hashes[i + 1]), "Deterministic strokes");
            }

            for (int i = 200; i > 0; i--)
            {
                Undo.PerformUndo();
                _stack.Synchronize();
                Assert.That(_field.ComputeContentHash(), Is.EqualTo(hashes[i - 1]), $"After undoing stroke {i}");
            }

            Assert.That(_stack.AppliedRevision, Is.EqualTo(0));
            for (int i = 1; i <= 200; i++)
            {
                Undo.PerformRedo();
                _stack.Synchronize();
                Assert.That(_field.ComputeContentHash(), Is.EqualTo(hashes[i]), $"After redoing stroke {i}");
            }
        }

        [Test]
        public void NewStrokeAfterUndoDropsTheRedoBranch()
        {
            var rng = new Rng(5u, 5);
            Stroke(ref rng);
            Stroke(ref rng);
            ulong afterOne = 0;
            Undo.PerformUndo();
            _stack.Synchronize();
            afterOne = _field.ComputeContentHash();
            Stroke(ref rng);
            Assert.That(_stack.Count, Is.EqualTo(2));
            Undo.PerformUndo();
            _stack.Synchronize();
            Assert.That(_field.ComputeContentHash(), Is.EqualTo(afterOne));
        }

        [Test]
        public void HistoryIsBoundedByStepsAndMemory()
        {
            var rng = new Rng(9u, 9);
            _stack.MaxSteps = 5;
            for (int i = 0; i < 8; i++)
            {
                Stroke(ref rng);
            }

            Assert.That(_stack.Count, Is.EqualTo(5));
            Assert.That(_stack.Bytes, Is.GreaterThan(0));

            _stack.MaxSteps = 100;
            _stack.MaxBytes = 1;
            Stroke(ref rng);
            Assert.That(_stack.Count, Is.EqualTo(1), "Memory bound keeps only the newest stroke");
        }

        [Test]
        public void StrokesThatChangeNothingAreNotRecorded()
        {
            _stack.BeginRecording();
            BrushShape far = TestFields.Brush(new float3(20f, 40f, 20f), 3f);
            _runner.Apply(_field, BrushOp.Create(far, BrushOpMode.Raise, 1f, 1f), default, FieldOpSettings.Default, _stack);
            Assert.That(_stack.EndRecording("Nothing"), Is.False);
            Assert.That(_stack.Count, Is.Zero);
        }
    }
}

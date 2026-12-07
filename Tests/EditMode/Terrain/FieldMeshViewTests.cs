using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Meshing;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Tests
{
    public class FieldMeshViewTests
    {
        private NativeScope _scope;
        private TerrainField _field;
        private GameObject _root;
        private FieldMeshView _view;

        [SetUp]
        public void SetUp()
        {
            _scope = new NativeScope("FieldMeshViewTests");
            _field = new TerrainField(_scope, 1f);
            _root = new GameObject("FieldMeshViewTests");
        }

        [TearDown]
        public void TearDown()
        {
            _view?.Dispose();
            _view = null;
            Object.DestroyImmediate(_root);
            _field.Dispose();
            _scope.AssertNoLeaks();
            _scope.Dispose();
        }

        private FieldMeshView CreateView(int sectionBricks, int maxPerFrame = 64, HideFlags flags = HideFlags.None)
        {
            _view = new FieldMeshView(_field, _root.transform, new FieldMeshViewSettings
            {
                SectionBricks = sectionBricks,
                MaxSectionsPerFrame = maxPerFrame,
                UploadBudgetMilliseconds = 1000.0,
                HideFlags = flags,
            });
            return _view;
        }

        private void Sphere(float3 center, float radius, byte material = 2)
        {
            var sphere = new SphereFieldSource { Center = center, Radius = radius, Material = material };
            FieldGenerator.Generate(_field, sphere, sphere.BrickBounds(_field.VoxelSize, _field.BrickSize));
        }

        /// <summary>Subtracts a sphere from the field (union with air), like a carve brush.</summary>
        private void Carve(float3 center, float radius)
        {
            int3 min = (int3)math.floor(center - radius - 3f);
            int3 max = (int3)math.ceil(center + radius + 3f);
            for (int z = min.z; z <= max.z; z++)
            {
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        var p = new int3(x, y, z);
                        Voxel old = _field.GetVoxel(p);
                        float carved = radius - math.distance((float3)p, center);
                        if (carved > old.DistanceVoxels)
                        {
                            _field.SetVoxel(p, Voxel.FromDistance(carved, old.MatA));
                        }
                    }
                }
            }

            _field.CommitEdits();
        }

        private void UpdateUntilIdle(float3 viewer)
        {
            for (int i = 0; i < 1000 && (i == 0 || _view.PendingCount > 0); i++)
            {
                _view.Update(viewer);
            }

            Assert.That(_view.PendingCount, Is.EqualTo(0));
        }

        /// <summary>All section meshes together form closed surfaces (vertices matched by their voxel cell).</summary>
        private void AssertCombinedWatertight()
        {
            var directed = new HashSet<(int3, int3)>();
            int triangles = 0;
            foreach (TerrainSectionRenderer renderer in _view.Renderers)
            {
                Vector3 origin = renderer.GameObject.transform.localPosition;
                Vector3[] vertices = renderer.Mesh.vertices;
                int[] indices = renderer.Mesh.triangles;
                var cells = new int3[vertices.Length];
                for (int i = 0; i < vertices.Length; i++)
                {
                    cells[i] = (int3)math.floor((float3)(vertices[i] + origin));
                }

                for (int t = 0; t < indices.Length; t += 3)
                {
                    triangles++;
                    for (int e = 0; e < 3; e++)
                    {
                        var edge = (cells[indices[t + e]], cells[indices[t + (e + 1) % 3]]);
                        Assert.That(directed.Add(edge), Is.True, "Directed edge used twice: " + edge);
                    }
                }
            }

            Assert.That(triangles, Is.GreaterThan(0));
            foreach ((int3 a, int3 b) in directed)
            {
                Assert.That(directed.Contains((b, a)), Is.True, "Crack: open edge between cells " + a + " and " + b);
            }
        }

        [Test]
        public void InitialBuildIsWatertightAcrossSections()
        {
            Sphere(new float3(0.3f, 0.2f, -0.1f), 13f);
            CreateView(1);
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            Assert.That(_view.ActiveSectionCount, Is.GreaterThan(8), "The sphere spans many 8 m sections.");
            Assert.That(_view.TriangleCount, Is.GreaterThan(0));
            AssertCombinedWatertight();
        }

        [Test]
        public void CarvingAcrossSectionBordersRemeshesOnlyAffectedSectionsWithoutCracks()
        {
            Sphere(new float3(0.5f, 0.5f, 0.5f), 24f);
            CreateView(2); // 16 m sections
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            int active = _view.ActiveSectionCount;
            DirtyChannel probe = _field.Dirty.CreateChannel("TestProbe");
            var dirty = new Unity.Collections.NativeList<int3>(Unity.Collections.Allocator.Temp);
            var expected = new HashSet<int3>();
            try
            {
                // A small sphere moves across the border at x = 16 on the big sphere's surface.
                for (float x = 8f; x <= 24f; x += 1.5f)
                {
                    var center = new float3(x, 22f, 3f);
                    Carve(center, 3.5f);
                    dirty.Clear();
                    probe.Drain(dirty);
                    expected.Clear();
                    foreach (int3 brick in dirty)
                    {
                        _view.GetAffectedSections(brick, out int3 min, out int3 max);
                        for (int sz = min.z; sz <= max.z; sz++)
                        for (int sy = min.y; sy <= max.y; sy++)
                        for (int sx = min.x; sx <= max.x; sx++)
                        {
                            expected.Add(new int3(sx, sy, sz));
                        }
                    }

                    _view.Update(float3.zero);
                    Assert.That(_view.SectionsMeshedLastUpdate, Is.EqualTo(expected.Count), "Exactly the sections reading changed bricks remesh.");
                    Assert.That(expected.Count, Is.LessThan(active), "Far fewer than all sections.");
                    Assert.That(_view.PendingCount, Is.EqualTo(0));
                    AssertCombinedWatertight();
                }
            }
            finally
            {
                dirty.Dispose();
                probe.Dispose();
            }
        }

        [Test]
        public void ChangeInsideASectionRemeshesOnlyThatSection()
        {
            Sphere(new float3(16f, 16f, 16f), 14f);
            CreateView(4); // 32 m sections, section (0,0,0) spans bricks 0..3
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            long before = _view.TotalSectionsMeshed;

            // Brick 1 or 2 inside the section: only this section reads it.
            _field.SetVoxel(new int3(12, 20, 12), Voxel.FromDistance(-0.5f, 2));
            _field.CommitEdits();
            _view.Update(float3.zero);
            Assert.That(_view.TotalSectionsMeshed - before, Is.EqualTo(1));

            // A brick on the section's upper border is also read by the next section up.
            _field.SetVoxel(new int3(12, 30, 12), Voxel.FromDistance(-0.5f, 2));
            _field.SetVoxel(new int3(12, 20, 30), Voxel.FromDistance(0.5f, 2));
            _field.CommitEdits();
            _view.Update(float3.zero);
            Assert.That(_view.SectionsMeshedLastUpdate, Is.EqualTo(3), "Own section plus the neighbours above and in +z.");
        }

        [Test]
        public void NearestSectionsAreMeshedFirst()
        {
            Sphere(new float3(-200f, 0f, 0f), 3f);
            Sphere(new float3(200f, 0f, 0f), 3f);
            CreateView(1, maxPerFrame: 1);
            _view.MarkAllDirty();
            _view.Update(new float3(190f, 0f, 0f));
            Assert.That(_view.SectionsMeshedLastUpdate, Is.EqualTo(1));
            foreach (TerrainSectionRenderer r in _view.Renderers)
            {
                Assert.That(r.GameObject.transform.localPosition.x, Is.GreaterThan(0f), "The section near the viewer comes first.");
            }

            UpdateUntilIdle(new float3(190f, 0f, 0f));
            Assert.That(_view.ActiveSectionCount, Is.GreaterThanOrEqualTo(2));
        }

        [Test]
        public void SectionsWithoutSurfaceReturnToThePool()
        {
            Sphere(new float3(4f, 4f, 4f), 3f);
            CreateView(1);
            int removed = 0;
            _view.SectionRemoved += _ => removed++;
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            int active = _view.ActiveSectionCount;
            Assert.That(active, Is.GreaterThan(0));

            Carve(new float3(4f, 4f, 4f), 8f);
            UpdateUntilIdle(float3.zero);
            Assert.That(_view.ActiveSectionCount, Is.EqualTo(0));
            Assert.That(removed, Is.EqualTo(active));
            Assert.That(_view.RendererObjectCount, Is.EqualTo(active), "Renderers are pooled, not destroyed.");
        }

        [Test]
        public void HostHideFlagsAreApplied()
        {
            Sphere(float3.zero, 5f);
            CreateView(1, flags: HideFlags.HideAndDontSave);
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            foreach (TerrainSectionRenderer r in _view.Renderers)
            {
                Assert.That(r.GameObject.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
                Assert.That(r.Mesh.hideFlags, Is.EqualTo(HideFlags.HideAndDontSave));
            }
        }

        [Test]
        public void DisposeDestroysAllObjects()
        {
            Sphere(float3.zero, 10f);
            CreateView(1);
            _view.MarkAllDirty();
            UpdateUntilIdle(float3.zero);
            Carve(new float3(0f, 10f, 0f), 4f);
            _view.Update(float3.zero);
            Assert.That(_root.transform.childCount, Is.GreaterThan(0));
            _view.Dispose();
            _view = null;
            Assert.That(_root.transform.childCount, Is.EqualTo(0));
        }
    }
}

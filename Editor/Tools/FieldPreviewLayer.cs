using System;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Preview of an op before it is committed (T-11): copies only the bricks the op touches into a temporary field, runs
    /// the op there, meshes the copy with the standard mesher and draws the mesh as an overlay in the scene view (visible
    /// parts solid, parts behind terrain faint). The real field is never changed. Cave previews run their op in
    /// <see cref="CaveOpMode.Intersect"/>, so the overlay shows exactly the rock the commit will remove (DECISIONS T11-2).
    /// </summary>
    public sealed class FieldPreviewLayer : IDisposable
    {
        private readonly NativeScope _scope = new NativeScope("FieldPreviewLayer");
        private readonly FieldOpRunner _runner;
        private readonly MeshUploader _uploader = new MeshUploader();
        private Mesh _mesh;
        private Material _material;
        private float3 _origin;
        private bool _disposed;

        /// <summary>Creates an empty preview.</summary>
        public FieldPreviewLayer()
        {
            _runner = new FieldOpRunner(_scope);
        }

        /// <summary>True when a preview mesh is ready to draw.</summary>
        public bool HasPreview { get; private set; }

        /// <summary>Triangles of the current preview.</summary>
        public int TriangleCount { get; private set; }

        /// <summary>Bricks copied for the last update.</summary>
        public int BricksCopied { get; private set; }

        /// <summary>Wall time of the last <see cref="Update{TOp}"/> in milliseconds (copy, op, mesh, upload).</summary>
        public double LastUpdateMs { get; private set; }

        /// <summary>World-space bounds of the preview mesh.</summary>
        public Bounds Bounds => _mesh != null ? new Bounds(_mesh.bounds.center + (Vector3)_origin, _mesh.bounds.size) : default;

        /// <summary>
        /// Rebuilds the preview: copies the bricks under <paramref name="op"/>'s bounds from <paramref name="source"/>, applies
        /// the op to the copy and meshes it. Throws if the op touches more than <see cref="FieldOpRunner.MaxBricks"/> bricks.
        /// </summary>
        public void Update<TOp>(TerrainField source, TOp op) where TOp : unmanaged, IFieldOp
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FieldPreviewLayer));
            }

            var sw = Stopwatch.StartNew();
            Aabb bounds = op.Bounds;
            int shift = source.BrickShift;
            int3 brickMin = (int3)math.floor(bounds.Min / source.VoxelSize) >> shift;
            int3 brickMax = (int3)math.ceil(bounds.Max / source.VoxelSize) >> shift;
            int3 count = brickMax - brickMin + 1;
            int bricks = count.x * count.y * count.z;
            if (bricks > FieldOpRunner.MaxBricks)
            {
                throw new ArgumentException($"Preview touches {bricks} bricks, more than {FieldOpRunner.MaxBricks}.", nameof(op));
            }

            // Space outside the copy is air, so the mesh shows only what lies inside the copied bricks.
            using (var copy = new TerrainField(_scope, source.VoxelSize, shift, bricks + 16))
            {
                NativeArray<Voxel> buffer = _scope.AllocateArray<Voxel>(source.BrickVolume, Allocator.Temp, "Preview.Brick");
                try
                {
                    for (int z = brickMin.z; z <= brickMax.z; z++)
                    {
                        for (int y = brickMin.y; y <= brickMax.y; y++)
                        {
                            for (int x = brickMin.x; x <= brickMax.x; x++)
                            {
                                var brick = new int3(x, y, z);
                                source.ReadBrick(brick, buffer);
                                copy.WriteBrick(brick, buffer);
                            }
                        }
                    }
                }
                finally
                {
                    _scope.Free(ref buffer);
                }

                copy.CommitEdits();
                _runner.Apply(copy, op);
                MeshBuildResult mesh = SurfaceNetsMesher.Build(copy.Snapshot, brickMin, brickMax, MeshSettings.Default, Allocator.TempJob);
                try
                {
                    if (_mesh == null)
                    {
                        _mesh = new Mesh { name = "LPW Preview", hideFlags = HideFlags.HideAndDontSave };
                        _mesh.MarkDynamic();
                    }

                    _uploader.Upload(mesh, _mesh);
                    _mesh.RecalculateBounds();
                    _origin = mesh.Origin;
                    TriangleCount = mesh.TriangleCount;
                    HasPreview = TriangleCount > 0;
                }
                finally
                {
                    mesh.Dispose();
                }
            }

            BricksCopied = bricks;
            LastUpdateMs = sw.Elapsed.TotalMilliseconds;
        }

        /// <summary>Removes the preview.</summary>
        public void Clear()
        {
            HasPreview = false;
            TriangleCount = 0;
        }

        /// <summary>Draws the preview in the current scene view (call during Repaint).</summary>
        public void Draw(Color color)
        {
            if (!HasPreview || _mesh == null)
            {
                return;
            }

            if (_material == null)
            {
                Shader shader = Shader.Find("Hidden/LowPolyWorldbuilder/PreviewOverlay");
                if (shader == null)
                {
                    return;
                }

                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }

            Matrix4x4 matrix = Matrix4x4.Translate(_origin);
            DrawPass(new Color(color.r, color.g, color.b, color.a * 0.35f), CompareFunction.Greater, matrix);
            DrawPass(color, CompareFunction.LessEqual, matrix);
        }

        private void DrawPass(Color color, CompareFunction zTest, Matrix4x4 matrix)
        {
            _material.SetColor("_Color", color);
            _material.SetFloat("_ZTest", (float)zTest);
            _material.SetPass(0);
            Graphics.DrawMeshNow(_mesh, matrix);
        }

        /// <summary>Frees the mesh, material and native memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _runner.Dispose();
            _scope.Dispose();
            if (_mesh != null)
            {
                UnityEngine.Object.DestroyImmediate(_mesh);
            }

            if (_material != null)
            {
                UnityEngine.Object.DestroyImmediate(_material);
            }
        }
    }
}

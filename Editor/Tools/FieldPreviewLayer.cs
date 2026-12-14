using System;
using System.Collections.Generic;
using System.Diagnostics;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using LowPolyWorldbuilder.Terrain.Meshing;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>
    /// Preview of an op before it is committed (T-11): copies only the bricks the op touches into a temporary field, runs
    /// the op there, meshes the copy with the standard mesher (in parallel chunks of brick columns, T-12) and draws the mesh as an overlay in the scene view (visible
    /// parts solid, parts behind terrain faint). The real field is never changed. Cave previews run their op in
    /// <see cref="CaveOpMode.Intersect"/>, so the overlay shows exactly the rock the commit will remove (DECISIONS T11-2).
    /// </summary>
    public sealed class FieldPreviewLayer : IDisposable
    {
        private readonly NativeScope _scope = new NativeScope("FieldPreviewLayer");
        private readonly FieldOpRunner _runner;
        private readonly MeshUploader _uploader = new MeshUploader();
        private readonly List<Mesh> _meshes = new List<Mesh>();
        private readonly List<float3> _origins = new List<float3>();
        private Material _material;
        private int _meshCount;
        private Bounds _bounds;
        private bool _disposed;

        /// <summary>Bricks per side of a meshing chunk in x and z; chunks are meshed in parallel.</summary>
        public const int ChunkBricks = 4;

        private readonly Vector4[] _paletteColors = new Vector4[32];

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

        /// <summary>Part of <see cref="LastUpdateMs"/> spent copying bricks.</summary>
        public double LastCopyMs { get; private set; }

        /// <summary>Part of <see cref="LastUpdateMs"/> spent running the op.</summary>
        public double LastOpMs { get; private set; }

        /// <summary>Part of <see cref="LastUpdateMs"/> spent meshing and uploading.</summary>
        public double LastMeshMs { get; private set; }

        /// <summary>World-space bounds of the preview mesh.</summary>
        public Bounds Bounds => _bounds;

        /// <summary>
        /// Rebuilds the preview: copies the bricks under <paramref name="op"/>'s bounds from <paramref name="source"/>, applies
        /// the op to the copy and meshes it. Throws if the op touches more than <see cref="FieldOpRunner.MaxBricks"/> bricks.
        /// </summary>
        public void Update<TOp>(TerrainField source, TOp op) where TOp : unmanaged, IFieldOp => Update(source, op, FieldOpSettings.Default);

        /// <summary>
        /// Like <see cref="Update{TOp}(TerrainField, TOp)"/> with op settings; previews of large ops pass
        /// <see cref="FieldOpSettings.SkipRenormalize"/> (it moves vertices by a fraction of a voxel at most).
        /// </summary>
        public void Update<TOp>(TerrainField source, TOp op, FieldOpSettings settings) where TOp : unmanaged, IFieldOp
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FieldPreviewLayer));
            }

            CopyApplyMesh(source, op.Bounds, copy => _runner.Apply(copy, op, default, settings));
        }

        /// <summary>
        /// Rebuilds the preview from the bricks inside <paramref name="bounds"/>: copies them, lets <paramref name="apply"/>
        /// change the copy (T-40: material rules) and meshes it. Draw it with <see cref="DrawMaterials"/> to see materials.
        /// </summary>
        public void UpdateRegion(TerrainField source, Aabb bounds, Action<TerrainField> apply)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(FieldPreviewLayer));
            }

            CopyApplyMesh(source, bounds, apply);
        }

        private void CopyApplyMesh(TerrainField source, Aabb bounds, Action<TerrainField> apply)
        {
            var sw = Stopwatch.StartNew();
            int shift = source.BrickShift;
            int3 brickMin = (int3)math.floor(bounds.Min / source.VoxelSize) >> shift;
            int3 brickMax = (int3)math.ceil(bounds.Max / source.VoxelSize) >> shift;
            int3 count = brickMax - brickMin + 1;
            int bricks = count.x * count.y * count.z;
            if (bricks > FieldOpRunner.MaxBricks)
            {
                throw new ArgumentException($"Preview touches {bricks} bricks, more than {FieldOpRunner.MaxBricks}.", nameof(bounds));
            }

            // Space outside the copy is air, so the mesh shows only what lies inside the copied bricks.
            using (var copy = new TerrainField(_scope, source.VoxelSize, shift, bricks + 16))
            {
                copy.Protection = source.Protection; // the preview shows what the commit will do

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
                                if (source.GetBrickState(brick) == BrickState.Absent && copy.DefaultValue(brick).Equals(source.DefaultValue(brick)))
                                {
                                    continue;
                                }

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
                LastCopyMs = sw.Elapsed.TotalMilliseconds;
                apply(copy);
                LastOpMs = sw.Elapsed.TotalMilliseconds - LastCopyMs;
                BuildMeshes(copy, brickMin, brickMax);
            }

            BricksCopied = bricks;
            LastUpdateMs = sw.Elapsed.TotalMilliseconds;
            LastMeshMs = LastUpdateMs - LastCopyMs - LastOpMs;
        }

        private void BuildMeshes(TerrainField copy, int3 brickMin, int3 brickMax)
        {
            // Columns of ChunkBricks × ChunkBricks bricks, meshed in parallel jobs; Surface Nets chunks join seamlessly.
            int3 count = brickMax - brickMin + 1;
            int2 chunks = (count.xz + ChunkBricks - 1) / ChunkBricks;
            int total = chunks.x * chunks.y;
            var results = new MeshBuildResult[total];
            var handles = _scope.AllocateArray<JobHandle>(total, Allocator.Temp, "Preview.Handles");
            try
            {
                for (int i = 0; i < total; i++)
                {
                    var c = new int2(i % chunks.x, i / chunks.x);
                    int3 min = brickMin + new int3(c.x * ChunkBricks, 0, c.y * ChunkBricks);
                    int3 max = math.min(min + new int3(ChunkBricks - 1, count.y - 1, ChunkBricks - 1), brickMax);
                    results[i] = MeshBuildResult.Create(Allocator.TempJob);
                    handles[i] = SurfaceNetsMesher.Schedule(copy.Snapshot, min, max, MeshSettings.Default, ref results[i]);
                }

                JobHandle.CompleteAll(handles);
                _meshCount = 0;
                TriangleCount = 0;
                var bounds = new Bounds();
                bool any = false;
                for (int i = 0; i < total; i++)
                {
                    if (results[i].TriangleCount == 0)
                    {
                        continue;
                    }

                    if (_meshCount == _meshes.Count)
                    {
                        var created = new Mesh { name = "LPW Preview", hideFlags = HideFlags.HideAndDontSave };
                        created.MarkDynamic();
                        _meshes.Add(created);
                        _origins.Add(float3.zero);
                    }

                    Mesh mesh = _meshes[_meshCount];
                    _uploader.Upload(results[i], mesh);
                    mesh.RecalculateBounds();
                    _origins[_meshCount] = results[i].Origin;
                    var world = new Bounds(mesh.bounds.center + (Vector3)results[i].Origin, mesh.bounds.size);
                    if (any)
                    {
                        bounds.Encapsulate(world);
                    }
                    else
                    {
                        bounds = world;
                        any = true;
                    }

                    TriangleCount += results[i].TriangleCount;
                    _meshCount++;
                }

                _bounds = bounds;
                HasPreview = TriangleCount > 0;
            }
            finally
            {
                for (int i = 0; i < total; i++)
                {
                    if (results[i].IsCreated)
                    {
                        results[i].Dispose();
                    }
                }

                _scope.Free(ref handles);
            }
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
            if (!HasPreview || _meshCount == 0)
            {
                return;
            }

            if (!EnsureMaterial())
            {
                return;
            }

            DrawPass(new Color(color.r, color.g, color.b, color.a * 0.35f), CompareFunction.Greater);
            DrawPass(color, CompareFunction.LessEqual);
        }

        /// <summary>
        /// Draws the preview coloured by its voxel materials (T-40): <paramref name="paletteColors"/> holds one colour per
        /// palette index (up to 32); blends between two materials show as mixed colours.
        /// </summary>
        public void DrawMaterials(Color[] paletteColors, float alpha)
        {
            if (!HasPreview || _meshCount == 0 || !EnsureMaterial())
            {
                return;
            }

            for (int i = 0; i < _paletteColors.Length; i++)
            {
                _paletteColors[i] = paletteColors != null && i < paletteColors.Length ? (Vector4)paletteColors[i] : new Vector4(1f, 0f, 1f, 1f);
            }

            _material.SetVectorArray("_Palette", _paletteColors);
            _material.SetFloat("_UsePalette", 1f);
            DrawPass(new Color(1f, 1f, 1f, alpha * 0.3f), CompareFunction.Greater);
            DrawPass(new Color(1f, 1f, 1f, alpha), CompareFunction.LessEqual);
            _material.SetFloat("_UsePalette", 0f);
        }

        private bool EnsureMaterial()
        {
            if (_material == null)
            {
                Shader shader = Shader.Find("Hidden/LowPolyWorldbuilder/PreviewOverlay");
                if (shader == null)
                {
                    return false;
                }

                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }

            return true;
        }

        private void DrawPass(Color color, CompareFunction zTest)
        {
            _material.SetColor("_Color", color);
            _material.SetFloat("_ZTest", (float)zTest);
            _material.SetPass(0);
            for (int i = 0; i < _meshCount; i++)
            {
                Graphics.DrawMeshNow(_meshes[i], Matrix4x4.Translate(_origins[i]));
            }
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
            foreach (Mesh mesh in _meshes)
            {
                if (mesh != null)
                {
                    UnityEngine.Object.DestroyImmediate(mesh);
                }
            }

            _meshes.Clear();

            if (_material != null)
            {
                UnityEngine.Object.DestroyImmediate(_material);
            }
        }
    }
}

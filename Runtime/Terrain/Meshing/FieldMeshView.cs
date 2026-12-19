using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;
using ShadowCastingMode = UnityEngine.Rendering.ShadowCastingMode;

namespace LowPolyWorldbuilder.Terrain.Meshing
{
    /// <summary>Configuration of a <see cref="FieldMeshView"/>.</summary>
    public sealed class FieldMeshViewSettings
    {
        /// <summary>Section edge length in bricks (default 4: 32 m at 1 m voxels and 8³ bricks; DECISIONS.md T04-1).</summary>
        public int SectionBricks = 4;

        /// <summary>Mesher settings.</summary>
        public MeshSettings Mesh = MeshSettings.Default;

        /// <summary>Most sections meshed per frame (in parallel jobs).</summary>
        public int MaxSectionsPerFrame = 32;

        /// <summary>Time budget for mesh uploads per frame in milliseconds; at least one upload happens every frame.</summary>
        public double UploadBudgetMilliseconds = 2.0;

        /// <summary>Material of the section renderers.</summary>
        public Material Material;

        /// <summary>Hide flags of the created objects (the editor host hides them and keeps them out of the scene file).</summary>
        public HideFlags HideFlags = HideFlags.None;

        /// <summary>Layer of the section objects.</summary>
        public int Layer;

        /// <summary>Shadow casting of the section renderers.</summary>
        public ShadowCastingMode Shadows = ShadowCastingMode.On;

        /// <summary>
        /// Tile extent to clip the surface to (DECISIONS.md P-6); default means no clipping. The view does not own it:
        /// the owner keeps it alive and changes it only between <see cref="FieldMeshView.Update"/> calls.
        /// </summary>
        public TileExtent Extent;
    }

    /// <summary>
    /// Renders a <see cref="TerrainField"/> in any scene (editor or play mode, ST-20): pooled
    /// <see cref="TerrainSectionRenderer"/>s, one per non-empty section, kept up to date by an incremental remesh
    /// scheduler. Call <see cref="Update"/> once per frame after the frame's field edits were committed.
    /// </summary>
    /// <remarks>
    /// <para>The view drains its own <see cref="DirtyChannel"/>. A changed brick marks every section whose meshing reads
    /// it (its own and, at section borders, the neighbours), so borders never crack. Dirty sections are meshed nearest
    /// to the viewer first, up to <see cref="FieldMeshViewSettings.MaxSectionsPerFrame"/> per frame, as parallel Burst
    /// jobs that complete within <see cref="Update"/> (so the field may be edited again afterwards). Uploads are limited by
    /// a <see cref="FrameBudget"/>; meshed sections that miss the budget are uploaded in the next frames.</para>
    /// <para>Sections are groups of bricks; the view knows nothing about chunks (T-16).</para>
    /// </remarks>
    public sealed class FieldMeshView : IDisposable
    {
        private readonly TerrainField _field;
        private readonly FieldMeshViewSettings _settings;
        private readonly Transform _parent;
        private readonly DirtyChannel _channel;
        private readonly MeshUploader _uploader = new MeshUploader();
        private readonly FrameBudget _uploadBudget;
        private readonly ObjectPool<TerrainSectionRenderer> _pool;
        private readonly Dictionary<int3, TerrainSectionRenderer> _active = new Dictionary<int3, TerrainSectionRenderer>();
        private readonly HashSet<int3> _pending = new HashSet<int3>();
        private readonly MinHeap<int3> _queue = new MinHeap<int3>(256);
        private readonly Slot[] _slots;
        private NativeList<int3> _drained;
        private NativeArray<JobHandle> _handles;
        private bool _disposed;
        private bool _visible = true;

        private struct Slot
        {
            public MeshBuildResult Result;
            public int3 Section;
            public bool Ready;
        }

        /// <summary>Creates a view. Sections are created on demand under <paramref name="parent"/>.</summary>
        /// <param name="field">The field to render; it must outlive the view.</param>
        /// <param name="parent">Parent of the section objects (its transform places the terrain).</param>
        /// <param name="settings">Configuration; read once.</param>
        public FieldMeshView(TerrainField field, Transform parent, FieldMeshViewSettings settings)
        {
            _field = field ?? throw new ArgumentNullException(nameof(field));
            _parent = parent;
            _settings = settings ?? new FieldMeshViewSettings();
            if (_settings.SectionBricks < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(settings), "SectionBricks must be at least 1.");
            }

            _channel = field.Dirty.CreateChannel("FieldMeshView");
            _uploadBudget = new FrameBudget(_settings.UploadBudgetMilliseconds);
            int slots = math.max(1, _settings.MaxSectionsPerFrame);
            _slots = new Slot[slots];
            for (int i = 0; i < slots; i++)
            {
                _slots[i].Result = MeshBuildResult.Create(Allocator.Persistent, 2048);
            }

            _handles = new NativeArray<JobHandle>(slots, Allocator.Persistent);
            _drained = new NativeList<int3>(256, Allocator.Persistent);
            _pool = new ObjectPool<TerrainSectionRenderer>(
                () => new TerrainSectionRenderer(_parent, _settings.Material, _settings.HideFlags, _settings.Layer, _settings.Shadows),
                onRelease: r => r.Hide(),
                onDestroy: r => r.Destroy());
        }

        /// <summary>Raised after a section's mesh was uploaded (collision and picking layers subscribe, T-08, T-18).
        /// The mesh is empty-free; sections that became empty raise <see cref="SectionRemoved"/> instead.</summary>
        public event Action<int3, Mesh> OnSectionMeshed;

        /// <summary>Raised when a section no longer has a surface and its renderer was returned to the pool.</summary>
        public event Action<int3> SectionRemoved;

        /// <summary>Section edge length in bricks.</summary>
        public int SectionBricks => _settings.SectionBricks;

        /// <summary>Number of sections with a visible mesh.</summary>
        public int ActiveSectionCount => _active.Count;

        /// <summary>Sections waiting to be meshed (including meshed ones waiting for upload).</summary>
        public int PendingCount => _pending.Count + ReadySlotCount;

        /// <summary>Sections meshed during the last <see cref="Update"/>.</summary>
        public int SectionsMeshedLastUpdate { get; private set; }

        /// <summary>Sections uploaded during the last <see cref="Update"/>.</summary>
        public int SectionsUploadedLastUpdate { get; private set; }

        /// <summary>Sections meshed since the view was created.</summary>
        public long TotalSectionsMeshed { get; private set; }

        /// <summary>Material of the section renderers. Setting it swaps the material on every renderer without remeshing.</summary>
        public Material Material
        {
            get => _settings.Material;
            set
            {
                if (_settings.Material == value)
                {
                    return;
                }

                _settings.Material = value;
                foreach (TerrainSectionRenderer r in _active.Values)
                {
                    r.Renderer.sharedMaterial = value;
                }
            }
        }

        /// <summary>False hides every section renderer (editor isolation toggles, T-15); meshes are kept.</summary>
        public bool Visible
        {
            get => _visible;
            set
            {
                if (_visible == value)
                {
                    return;
                }

                _visible = value;
                foreach (TerrainSectionRenderer r in _active.Values)
                {
                    r.Renderer.forceRenderingOff = !value;
                }
            }
        }

        /// <summary>Triangles of all visible sections.</summary>
        public long TriangleCount { get; private set; }

        /// <summary>Renderer objects created by the pool (active and pooled).</summary>
        public int RendererObjectCount => _pool.CountAll;

        /// <summary>Sections a brick's change affects: those whose meshing reads it (one brick of padding).</summary>
        public void GetAffectedSections(int3 brick, out int3 min, out int3 max)
        {
            int s = _settings.SectionBricks;
            min = CoordMath.FloorDiv(brick - 1, s);
            max = CoordMath.FloorDiv(brick + 1, s);
        }

        /// <summary>Section containing a brick.</summary>
        public int3 BrickToSection(int3 brick) => CoordMath.FloorDiv(brick, _settings.SectionBricks);

        /// <summary>The renderer of a section, or null if the section is not visible.</summary>
        public TerrainSectionRenderer GetRenderer(int3 section) => _active.TryGetValue(section, out TerrainSectionRenderer r) ? r : null;

        /// <summary>Iterates the visible sections (no allocation with <c>foreach</c>).</summary>
        public Dictionary<int3, TerrainSectionRenderer>.ValueCollection Renderers => _active.Values;

        /// <summary>Marks every section around every stored brick for meshing (initial build or after a reload).</summary>
        public void MarkAllDirty()
        {
            var bricks = new NativeList<int3>(math.max(16, _field.BrickCount), Allocator.Temp);
            _field.GetLoadedBrickCoords(bricks); // a lazily loaded field marks the rest as its tiles arrive (T-43)
            foreach (int3 brick in bricks)
            {
                MarkBrick(brick);
            }

            bricks.Dispose();
        }

        /// <summary>
        /// Processes changes: collects dirty sections, meshes the nearest ones in parallel jobs and uploads within the
        /// frame budget. Call once per frame on the main thread, after field edits were committed.
        /// </summary>
        /// <param name="viewerPosition">World position used to prioritise sections (usually the camera).</param>
        public void Update(float3 viewerPosition)
        {
            if (_disposed)
            {
                return;
            }

            _uploadBudget.BudgetMilliseconds = _settings.UploadBudgetMilliseconds;
            _uploadBudget.BeginFrame();
            SectionsMeshedLastUpdate = 0;
            SectionsUploadedLastUpdate = 0;

            _drained.Clear();
            _channel.Drain(_drained);
            for (int i = 0; i < _drained.Length; i++)
            {
                MarkBrick(_drained[i]);
            }

            UploadReady();
            ScheduleNearest(viewerPosition);
            UploadReady();
        }

        private int ReadySlotCount
        {
            get
            {
                int n = 0;
                for (int i = 0; i < _slots.Length; i++)
                {
                    n += _slots[i].Ready ? 1 : 0;
                }

                return n;
            }
        }

        private void MarkBrick(int3 brick)
        {
            GetAffectedSections(brick, out int3 min, out int3 max);
            for (int z = min.z; z <= max.z; z++)
            {
                for (int y = min.y; y <= max.y; y++)
                {
                    for (int x = min.x; x <= max.x; x++)
                    {
                        _pending.Add(new int3(x, y, z));
                    }
                }
            }
        }

        private void ScheduleNearest(float3 viewer)
        {
            if (_pending.Count == 0)
            {
                return;
            }

            // Viewer in the parent's space, in section units.
            float3 local = _parent != null ? (float3)_parent.InverseTransformPoint(viewer) : viewer;
            float sectionWorld = _settings.SectionBricks * _field.BrickSize * _field.VoxelSize;
            _queue.Clear();
            foreach (int3 section in _pending)
            {
                float3 center = ((float3)section + 0.5f) * sectionWorld;
                _queue.Push(section, math.distancesq(center, local));
            }

            FieldSnapshot snapshot = _field.Snapshot;
            int scheduled = 0;
            int s = _settings.SectionBricks;
            for (int i = 0; i < _slots.Length && _queue.Count > 0; i++)
            {
                if (_slots[i].Ready)
                {
                    continue; // still waiting for upload
                }

                int3 section = _queue.Pop();
                _pending.Remove(section);
                _slots[i].Section = section;
                _slots[i].Ready = true;
                int3 brickMin = section * s;
                _handles[scheduled++] = SurfaceNetsMesher.Schedule(snapshot, brickMin, brickMin + (s - 1), _settings.Mesh, ref _slots[i].Result, default, _settings.Extent);
            }

            if (scheduled == 0)
            {
                return;
            }

            JobHandle.CompleteAll(_handles.GetSubArray(0, scheduled));
            SectionsMeshedLastUpdate = scheduled;
            TotalSectionsMeshed += scheduled;
        }

        private void UploadReady()
        {
            for (int i = 0; i < _slots.Length; i++)
            {
                if (!_slots[i].Ready)
                {
                    continue;
                }

                if (SectionsUploadedLastUpdate > 0 && _uploadBudget.IsExhausted)
                {
                    return;
                }

                _slots[i].Ready = false;
                Apply(_slots[i].Section, _slots[i].Result);
                SectionsUploadedLastUpdate++;
            }
        }

        private void Apply(int3 section, in MeshBuildResult result)
        {
            _active.TryGetValue(section, out TerrainSectionRenderer renderer);
            if (renderer != null)
            {
                TriangleCount -= renderer.Mesh.GetIndexCount(0) / 3;
            }

            if (result.IsEmpty)
            {
                if (renderer != null)
                {
                    _active.Remove(section);
                    _pool.Release(renderer);
                    SectionRemoved?.Invoke(section);
                }

                return;
            }

            if (renderer == null)
            {
                renderer = _pool.Get();
                if (renderer.Renderer.sharedMaterial != _settings.Material)
                {
                    renderer.Renderer.sharedMaterial = _settings.Material;
                }

                renderer.Renderer.forceRenderingOff = !_visible;
                _active.Add(section, renderer);
            }

            _uploader.Upload(result, renderer.Mesh);
            renderer.Show(section, result.Origin);
            TriangleCount += result.TriangleCount;
            OnSectionMeshed?.Invoke(section, renderer.Mesh);
        }

        /// <summary>Destroys all section objects and meshes and frees native memory.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (TerrainSectionRenderer renderer in _active.Values)
            {
                renderer.Destroy();
            }

            _active.Clear();
            _pool.Dispose();
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Result.Dispose();
            }

            _handles.Dispose();
            _drained.Dispose();
            _channel.Dispose();
            _pending.Clear();
            _queue.Clear();
        }
    }
}

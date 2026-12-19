using System;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder
{
    /// <summary>
    /// Floating origin of a loaded world (T-43, WA-09): <c>world.Origin.Shift(delta)</c> moves Unity's origin by
    /// <c>delta</c> metres through the world, so content near a far-travelled player sits near Unity's origin again and
    /// keeps full single-precision accuracy (no vertex jitter, stable physics).
    /// </summary>
    /// <remarks>
    /// <para>After a shift by <c>d</c>, everything of the world appears <c>d</c> closer to Unity's origin: the runtime
    /// root (terrain, collision, distant terrain, merged objects, collider proxies, pooled GameObjects) is translated,
    /// instanced foliage and objects are re-uploaded relative to the origin, registered dynamic objects outside the root
    /// are moved with their rigidbodies, point interest sources and area watches move, and <see cref="Physics.SyncTransforms"/>
    /// runs. Texturing, gust noise and the distant terrain mask stay fixed to the world.</para>
    /// <para>Everything else in the game scene is never touched (RT-04): move your own player, camera rig and effects in
    /// <see cref="OnShifted"/>, or register the player as a dynamic object. <see cref="AutoShiftDistance"/> shifts by
    /// itself and also moves the root of the transform it re-centres on.</para>
    /// <para>All runtime API positions (queries, zones, map, readiness, dynamics) are Unity space, so code that uses
    /// <c>transform.position</c> keeps working; <see cref="ToWorld(Vector3)"/> gives absolute world coordinates for saving.
    /// The offset is kept in whole metres, so the delta is rounded.</para>
    /// </remarks>
    public sealed class WorldOrigin
    {
        private static readonly int OriginId = Shader.PropertyToID("_LPW_Origin");

        private readonly WorldInstance _world;

        internal WorldOrigin(WorldInstance world)
        {
            _world = world;
            Frame = new OriginFrame();
        }

        /// <summary>The origin frame the world's systems share (offset and conversions).</summary>
        public OriginFrame Frame { get; }

        /// <summary>Absolute world position of Unity's origin (whole metres). Zero until the first shift.</summary>
        public Vector3 Offset => Frame.OffsetF;

        /// <summary><see cref="Offset"/> in double precision.</summary>
        public double3 PreciseOffset => Frame.Offset;

        /// <summary>
        /// Shift by itself when the first transform interest source (usually the player or camera) is farther than this
        /// from Unity's origin in X or Z (0 = off, the default). The shift re-centres on it and moves that transform's root
        /// with the world, unless it is a registered dynamic object (moved anyway).
        /// </summary>
        public float AutoShiftDistance { get; set; }

        /// <summary>Number of shifts so far.</summary>
        public int ShiftCount { get; private set; }

        /// <summary>
        /// Raised after every shift with the applied delta (Unity-space content moved by <c>-delta</c>). Move what the
        /// world does not own here (player, camera rig, particles, your own caches of positions).
        /// </summary>
        public event Action<Vector3> OnShifted;

        /// <summary>Converts a Unity-space position to absolute world coordinates.</summary>
        public Vector3 ToWorld(Vector3 unity) => Frame.ToWorld(unity);

        /// <summary>Converts absolute world coordinates to a Unity-space position.</summary>
        public Vector3 ToUnity(Vector3 world) => Frame.ToUnity(world);

        /// <summary>
        /// Moves Unity's origin by <paramref name="delta"/> (rounded to whole metres) and re-bases every layer of the
        /// world. Returns the applied delta (zero if it rounded to nothing). Costs one frame of re-upload work for the
        /// instanced content (about 48 bytes per resident instance); nothing per frame afterwards.
        /// </summary>
        /// <example><c>world.Origin.Shift(player.position)</c> puts the player at Unity's origin, if the player is a
        /// registered dynamic object or is moved in <see cref="OnShifted"/>.</example>
        public Vector3 Shift(Vector3 delta)
        {
            if (_world.IsDisposed)
            {
                return Vector3.zero;
            }

            float3 applied = Frame.Move(delta);
            if (math.all(applied == 0f))
            {
                return Vector3.zero;
            }

            ShiftCount++;
            _world.ApplyOriginShift(applied);
            OnShifted?.Invoke(applied);
            return applied;
        }

        /// <summary>Pushes the current offset to the world's materials and wind (also used at load).</summary>
        internal void ApplyToMaterials(Material terrain, Material far)
        {
            float3 o = Frame.OffsetF;
            var v = new Vector4(o.x, o.y, o.z, 0f);
            if (terrain != null)
            {
                terrain.SetVector(OriginId, v);
            }

            if (far != null)
            {
                far.SetVector(OriginId, v);
            }
        }

        /// <summary>Auto shift (<see cref="AutoShiftDistance"/>), checked once a frame before streaming. Allocation-free.</summary>
        internal void Tick(InterestSet interests)
        {
            if (AutoShiftDistance <= 0f)
            {
                return;
            }

            Transform anchor = null;
            for (int i = 0; i < interests.Count && anchor == null; i++)
            {
                IInterestSource s = interests[i];
                if (s.IsActive && s is TransformInterestSource t && t.Transform != null)
                {
                    anchor = t.Transform;
                }
                else if (s.IsActive && s is Component c && c != null)
                {
                    anchor = c.transform;
                }
            }

            if (anchor == null)
            {
                return;
            }

            Vector3 p = anchor.position;
            if (Mathf.Abs(p.x) <= AutoShiftDistance && Mathf.Abs(p.z) <= AutoShiftDistance)
            {
                return;
            }

            Vector3 applied = Shift(new Vector3(p.x, 0f, p.z));
            // The anchor moves with the world unless the shift moved it already (a registered dynamic object or a child
            // of the runtime root).
            Vector3 after = anchor.position;
            Transform root = anchor.root;
            if ((after - p).sqrMagnitude < 0.25f && (_world.Root == null || root != _world.Root.transform))
            {
                root.position -= applied;
                if (root.TryGetComponent(out Rigidbody body))
                {
                    body.position = root.position;
                }

                Physics.SyncTransforms();
            }
        }
    }
}

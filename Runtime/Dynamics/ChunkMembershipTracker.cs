using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Streaming;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>
    /// Keeps the chunk each tracked transform stands in (T-32, DY-04): budgeted updates (each object every
    /// <c>interval</c> seconds, or sooner after moving <c>minMove</c> metres, at most <c>maxPerFrame</c> per call), with
    /// hysteresis at chunk borders (an object changes chunk only once it is <c>hysteresis</c> metres inside the new one),
    /// and teleport detection. Raises <see cref="EnterChunk"/> and <see cref="LeaveChunk"/>. Allocation free after warm-up.
    /// </summary>
    public sealed class ChunkMembershipTracker
    {
        private readonly ChunkGrid _grid;
        private readonly List<Entry> _entries = new List<Entry>(64);
        private readonly Stack<int> _free = new Stack<int>(16);
        private int _cursor;

        private struct Entry
        {
            public Transform Transform;
            public ChunkCoord Chunk;
            public float3 LastPosition;
            public float NextTime;
            public bool InUse;
            public bool Teleported;
        }

        /// <summary>Creates a tracker for a grid.</summary>
        public ChunkMembershipTracker(ChunkGrid grid)
        {
            _grid = grid;
        }

        /// <summary>
        /// The world's floating origin (T-43), or null. Tracking runs in world coordinates, so an origin shift that
        /// moves every tracked object raises no chunk change and no teleport.
        /// </summary>
        public OriginFrame Origin { get; set; }

        private float3 WorldOf(Transform t) => Origin != null ? Origin.ToWorld(t.position) : (float3)t.position;

        /// <summary>Raised when a tracked object enters a chunk (slot, chunk).</summary>
        public event Action<int, ChunkCoord> EnterChunk;

        /// <summary>Raised when a tracked object leaves a chunk (slot, chunk).</summary>
        public event Action<int, ChunkCoord> LeaveChunk;

        /// <summary>Tracked objects.</summary>
        public int Count { get; private set; }

        /// <summary>Updates done by the last <see cref="Update"/>.</summary>
        public int LastUpdateCount { get; private set; }

        /// <summary>Starts tracking a transform; returns its slot.</summary>
        public int Add(Transform transform, float time)
        {
            int slot = _free.Count > 0 ? _free.Pop() : _entries.Count;
            float3 p = WorldOf(transform);
            var e = new Entry { Transform = transform, Chunk = _grid.WorldToChunk(p), LastPosition = p, NextTime = time, InUse = true };
            if (slot == _entries.Count)
            {
                _entries.Add(e);
            }
            else
            {
                _entries[slot] = e;
            }

            Count++;
            EnterChunk?.Invoke(slot, e.Chunk);
            return slot;
        }

        /// <summary>Stops tracking a slot.</summary>
        public void Remove(int slot)
        {
            if ((uint)slot >= (uint)_entries.Count || !_entries[slot].InUse)
            {
                return;
            }

            ChunkCoord chunk = _entries[slot].Chunk;
            _entries[slot] = default;
            _free.Push(slot);
            Count--;
            LeaveChunk?.Invoke(slot, chunk);
        }

        /// <summary>The chunk a slot belongs to (with hysteresis).</summary>
        public ChunkCoord ChunkOf(int slot) => _entries[slot].Chunk;

        /// <summary>The chunk under a slot's current position (no hysteresis).</summary>
        public ChunkCoord RawChunkOf(int slot) => _entries[slot].Transform != null ? _grid.WorldToChunk(WorldOf(_entries[slot].Transform)) : _entries[slot].Chunk;

        /// <summary>True once if the slot moved farther than the teleport distance between two updates.</summary>
        public bool TakeTeleported(int slot)
        {
            Entry e = _entries[slot];
            if (!e.Teleported)
            {
                return false;
            }

            e.Teleported = false;
            _entries[slot] = e;
            return true;
        }

        /// <summary>Re-reads a slot's position now (after a respawn or an explicit teleport), without hysteresis.</summary>
        public void Reset(int slot, float time)
        {
            Entry e = _entries[slot];
            if (!e.InUse || e.Transform == null)
            {
                return;
            }

            float3 p = WorldOf(e.Transform);
            ChunkCoord chunk = _grid.WorldToChunk(p);
            e.LastPosition = p;
            e.NextTime = time;
            ChunkCoord old = e.Chunk;
            e.Chunk = chunk;
            _entries[slot] = e;
            if (!old.Equals(chunk))
            {
                LeaveChunk?.Invoke(slot, old);
                EnterChunk?.Invoke(slot, chunk);
            }
        }

        /// <summary>Updates due slots, round robin, at most <paramref name="maxPerFrame"/>.</summary>
        public void Update(float time, float interval, float minMove, int maxPerFrame, float hysteresis, float teleportDistance)
        {
            int n = _entries.Count;
            int done = 0;
            float minMove2 = minMove * minMove;
            float teleport2 = teleportDistance * teleportDistance;
            for (int visited = 0; visited < n && done < maxPerFrame; visited++)
            {
                _cursor = _cursor >= n - 1 ? 0 : _cursor + 1;
                Entry e = _entries[_cursor];
                if (!e.InUse || e.Transform == null)
                {
                    continue;
                }

                float3 p = WorldOf(e.Transform);
                float moved2 = math.distancesq(p, e.LastPosition);
                if (time < e.NextTime && moved2 < minMove2)
                {
                    continue;
                }

                done++;
                e.Teleported |= teleportDistance > 0f && moved2 > teleport2;
                e.LastPosition = p;
                e.NextTime = time + interval;
                ChunkCoord raw = _grid.WorldToChunk(p);
                ChunkCoord old = e.Chunk;
                bool change = !raw.Equals(old) && (e.Teleported || _grid.DistanceToChunk(p.xz, old) > hysteresis);
                if (change)
                {
                    e.Chunk = raw;
                }

                _entries[_cursor] = e;
                if (change)
                {
                    LeaveChunk?.Invoke(_cursor, old);
                    EnterChunk?.Invoke(_cursor, raw);
                }
            }

            LastUpdateCount = done;
        }
    }

    /// <summary>
    /// The generic freeze of a dynamic object (DY-03, product owner T32-0): rigidbodies become kinematic with their velocities
    /// saved; renderers, colliders and behaviours (animators and the object's scripts, not Geoshift components)
    /// are disabled. <see cref="IWorldFreezable"/> components get callbacks and may replace the generic part.
    /// <see cref="Resume"/> restores exactly what was changed.
    /// </summary>
    public sealed class FreezeState
    {
        private readonly List<(Behaviour behaviour, bool enabled)> _behaviours = new List<(Behaviour, bool)>(8);
        private readonly List<(Renderer renderer, bool enabled)> _renderers = new List<(Renderer, bool)>(4);
        private readonly List<(Collider collider, bool enabled)> _colliders = new List<(Collider, bool)>(4);
        private readonly List<(Rigidbody body, bool kinematic, Vector3 velocity, Vector3 angular)> _bodies = new List<(Rigidbody, bool, Vector3, Vector3)>(2);
        private readonly List<Component> _scratch = new List<Component>(16);
        private readonly List<Rigidbody> _bodyScratch = new List<Rigidbody>(2);
        private readonly List<IWorldFreezable> _callbacks = new List<IWorldFreezable>(2);

        /// <summary>True while frozen.</summary>
        public bool IsFrozen { get; private set; }

        /// <summary>Freezes an object.</summary>
        public void Freeze(GameObject go)
        {
            if (IsFrozen || go == null)
            {
                return;
            }

            IsFrozen = true;
            _callbacks.Clear();
            go.GetComponentsInChildren(true, _callbacks);
            bool generic = true;
            foreach (IWorldFreezable f in _callbacks)
            {
                generic &= !f.ReplacesGenericFreeze;
            }

            if (generic)
            {
                _bodyScratch.Clear();
                go.GetComponentsInChildren(true, _bodyScratch); // no array per freeze (T-43)
                foreach (Rigidbody b in _bodyScratch)
                {
                    _bodies.Add((b, b.isKinematic, b.isKinematic ? Vector3.zero : b.linearVelocity, b.isKinematic ? Vector3.zero : b.angularVelocity));
                    b.isKinematic = true;
                }

                _scratch.Clear();
                go.GetComponentsInChildren(true, _scratch);
                foreach (Component c in _scratch)
                {
                    switch (c)
                    {
                        case Renderer r:
                            _renderers.Add((r, r.enabled));
                            r.enabled = false;
                            break;
                        case Collider col:
                            _colliders.Add((col, col.enabled));
                            col.enabled = false;
                            break;
                        case Behaviour b when !IsWorldComponent(b) && !(b is IWorldFreezable):
                            _behaviours.Add((b, b.enabled));
                            b.enabled = false;
                            break;
                    }
                }
            }

            foreach (IWorldFreezable f in _callbacks)
            {
                f.OnWorldFreeze();
            }
        }

        /// <summary>Restores the object as it was before <see cref="Freeze"/>.</summary>
        public void Resume()
        {
            if (!IsFrozen)
            {
                return;
            }

            IsFrozen = false;
            foreach ((Renderer r, bool enabled) in _renderers)
            {
                if (r != null)
                {
                    r.enabled = enabled;
                }
            }

            foreach ((Collider c, bool enabled) in _colliders)
            {
                if (c != null)
                {
                    c.enabled = enabled;
                }
            }

            foreach ((Behaviour b, bool enabled) in _behaviours)
            {
                if (b != null)
                {
                    b.enabled = enabled;
                }
            }

            foreach ((Rigidbody body, bool kinematic, Vector3 velocity, Vector3 angular) in _bodies)
            {
                if (body == null)
                {
                    continue;
                }

                body.isKinematic = kinematic;
                if (!kinematic)
                {
                    body.linearVelocity = velocity;
                    body.angularVelocity = angular;
                }
            }

            _renderers.Clear();
            _colliders.Clear();
            _behaviours.Clear();
            _bodies.Clear();
            foreach (IWorldFreezable f in _callbacks)
            {
                if (f as UnityEngine.Object != null)
                {
                    f.OnWorldResume();
                }
            }

            _callbacks.Clear();
        }

        /// <summary>A component of this tool (they stay enabled). The assembly test allocates nothing, unlike <c>Type.Namespace</c> (T-43).</summary>
        private static bool IsWorldComponent(Behaviour b) => b.GetType().Assembly == typeof(FreezeState).Assembly;
    }

    /// <summary>
    /// Holds objects still until the terrain collision under them is loaded (T-32, DY-05): rigidbodies become kinematic
    /// (velocities kept), other objects get <see cref="ICollisionGuardTarget"/> callbacks. <see cref="Tick"/> releases each
    /// object once its readiness check passes. Also used for the player through the world API.
    /// </summary>
    public sealed class CollisionGuard
    {
        private readonly Func<float3, bool> _isReady;
        private readonly List<Held> _held = new List<Held>(16);
        private readonly List<ICollisionGuardTarget> _targets = new List<ICollisionGuardTarget>(2);

        private struct Held
        {
            public GameObject Object;
            public Rigidbody Body;
            public bool WasKinematic;
            public Vector3 Velocity;
            public Vector3 Angular;
        }

        /// <summary>Creates a guard with a readiness check (true when collision is loaded at a position).</summary>
        public CollisionGuard(Func<float3, bool> isReady)
        {
            _isReady = isReady ?? throw new ArgumentNullException(nameof(isReady));
        }

        /// <summary>Objects held now.</summary>
        public int HeldCount => _held.Count;

        /// <summary>Objects released so far.</summary>
        public int ReleasedCount { get; private set; }

        /// <summary>True if an object is held.</summary>
        public bool IsHeld(GameObject go) => IndexOf(go) >= 0;

        /// <summary>True if collision is loaded at a position (the check the guard uses).</summary>
        public bool IsReady(float3 position) => _isReady(position);

        /// <summary>
        /// Holds an object until the collision under it is ready. Returns false (and holds nothing) if it already is ready or
        /// already held.
        /// </summary>
        public bool Hold(GameObject go)
        {
            if (go == null || IndexOf(go) >= 0 || _isReady(go.transform.position))
            {
                return false;
            }

            var held = new Held { Object = go, Body = go.GetComponent<Rigidbody>() };
            if (held.Body != null)
            {
                held.WasKinematic = held.Body.isKinematic;
                if (!held.WasKinematic)
                {
                    held.Velocity = held.Body.linearVelocity;
                    held.Angular = held.Body.angularVelocity;
                    held.Body.isKinematic = true;
                }
            }

            _targets.Clear();
            go.GetComponents(_targets);
            foreach (ICollisionGuardTarget t in _targets)
            {
                t.OnCollisionGuardHold();
            }

            _held.Add(held);
            return true;
        }

        /// <summary>Releases objects whose ground is ready.</summary>
        public void Tick()
        {
            for (int i = _held.Count - 1; i >= 0; i--)
            {
                Held h = _held[i];
                if (h.Object == null)
                {
                    _held.RemoveAt(i);
                    continue;
                }

                if (_isReady(h.Object.transform.position))
                {
                    Release(i);
                }
            }
        }

        /// <summary>Stops holding an object without waiting (despawn, freeze, unregister).</summary>
        public void Forget(GameObject go, bool restore)
        {
            int i = IndexOf(go);
            if (i < 0)
            {
                return;
            }

            if (restore)
            {
                Release(i);
            }
            else
            {
                _held.RemoveAt(i);
            }
        }

        private void Release(int i)
        {
            Held h = _held[i];
            _held.RemoveAt(i);
            ReleasedCount++;
            if (h.Body != null && !h.WasKinematic)
            {
                h.Body.isKinematic = false;
                h.Body.linearVelocity = h.Velocity;
                h.Body.angularVelocity = h.Angular;
            }

            _targets.Clear();
            h.Object.GetComponents(_targets);
            foreach (ICollisionGuardTarget t in _targets)
            {
                t.OnCollisionGuardRelease();
            }
        }

        private int IndexOf(GameObject go)
        {
            for (int i = 0; i < _held.Count; i++)
            {
                if (_held[i].Object == go)
                {
                    return i;
                }
            }

            return -1;
        }
    }
}

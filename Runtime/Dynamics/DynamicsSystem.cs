using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Settings;
using LowPolyWorldbuilder.Streaming;
using LowPolyWorldbuilder.Streaming.Assets;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Dynamics
{
    /// <summary>Wiring of a <see cref="DynamicsSystem"/> to its world (built by <c>WorldInstance</c>).</summary>
    public sealed class DynamicsContext
    {
        /// <summary>The world's streamer (pins, chunk states).</summary>
        public ChunkStreamer Streamer;

        /// <summary>The world's interest sources (World Interest components join them).</summary>
        public InterestSet Interests;

        /// <summary>Layer whose chunk state decides whether an object's chunk is loaded (terrain collision, else terrain).</summary>
        public int ReferenceLayer;

        /// <summary>Layers kept by <see cref="PinDetail.Collision"/>.</summary>
        public uint CollisionMask;

        /// <summary>Layers kept by <see cref="PinDetail.Full"/>.</summary>
        public uint FullMask;

        /// <summary>True if terrain collision is loaded around a position (radius in metres).</summary>
        public Func<float3, float, bool> CollisionReady;

        /// <summary>Spawn records and prefabs (null for none).</summary>
        public WorldPrefabRegistry Registry;

        /// <summary>The pool spawned objects come from (null: no spawned objects).</summary>
        public IWorldObjectPool Pool;

        /// <summary>Defaults (null uses a default profile).</summary>
        public DynamicProfile Profile;

        /// <summary>The world's floating origin (T-43), or null for none.</summary>
        public OriginFrame Origin;

        /// <summary>The world's runtime root: objects under it move with it on an origin shift (T-43).</summary>
        public Transform Root;
    }

    /// <summary>
    /// The dynamic objects of a world (T-32, DY-01 to DY-09): registration (components or <see cref="Register(GameObject, DynamicMode, UnloadPolicy)"/>),
    /// chunk membership (<see cref="ChunkMembershipTracker"/>), the unload policies Keep Chunk Loaded (streamer pins),
    /// Freeze (<see cref="FreezeState"/>), Despawn (pool, state kept through <see cref="IWorldPersistent"/>, respawn at home)
    /// and Custom (<see cref="IWorldDynamicHandler"/>), the collision guard, Spawned objects (<see cref="DynamicSpawnLayer"/>)
    /// and World Interest sources with look-ahead.
    /// </summary>
    public sealed class DynamicsSystem : IDisposable
    {
        private readonly DynamicsContext _context;
        private readonly DynamicProfile _profile;
        private readonly ChunkMembershipTracker _tracker;
        private readonly Dictionary<WorldDynamic, Dyn> _byComponent = new Dictionary<WorldDynamic, Dyn>(64);
        private readonly List<Dyn> _all = new List<Dyn>(64);
        private readonly List<Dyn> _bySlot = new List<Dyn>(64);
        private readonly Dictionary<string, string> _states = new Dictionary<string, string>(64);
        private readonly List<WorldInterest> _interests = new List<WorldInterest>(4);
        private readonly SpawnSlot[] _spawns;
        private readonly Dictionary<string, int> _recordOf = new Dictionary<string, int>(16);
        private readonly List<IWorldPersistent> _persistent = new List<IWorldPersistent>(2);
        private readonly List<IWorldDynamicHandler> _handlers = new List<IWorldDynamicHandler>(2);
        private readonly bool _ownsProfile;
        private readonly ChunkCoord[] _pinScratch = new ChunkCoord[4];
        private readonly PinHandle[] _oldPins = new PinHandle[4];
        private int _pendingRecord = -1;
        private bool _disposed;

        private sealed class Dyn
        {
            public WorldDynamic Component;
            public int Slot = -1;
            public int Record = -1;
            public readonly PinHandle[] Pins = new PinHandle[4];
            public int PinCount;
            public readonly FreezeState Freeze = new FreezeState();
            public bool Despawned;
            public bool ChunkLoaded = true;
            public bool SeenLoaded;
            public bool HomeLoaded = true;
            public Vector3 HomePosition; // absolute world coordinates (T-43)
            public Quaternion HomeRotation;
        }

        private struct SpawnSlot
        {
            public GameObject Instance;
            public bool EverSpawned;
            public bool Despawned;
            public bool Disabled;
        }

        /// <summary>Creates the system.</summary>
        public DynamicsSystem(DynamicsContext context)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _profile = context.Profile;
            if (_profile == null)
            {
                _profile = ScriptableObject.CreateInstance<DynamicProfile>();
                _profile.hideFlags = HideFlags.HideAndDontSave;
                _ownsProfile = true;
            }

            _tracker = new ChunkMembershipTracker(context.Streamer.Grid) { Origin = context.Origin };
            _tracker.EnterChunk += OnEnter;
            _tracker.LeaveChunk += OnLeave;
            _spawns = new SpawnSlot[context.Registry != null ? context.Registry.Spawns.Count : 0];
            for (int i = 0; i < _spawns.Length; i++)
            {
                string guid = context.Registry.Spawns[i].Guid;
                if (!string.IsNullOrEmpty(guid))
                {
                    _recordOf[guid] = i;
                }
            }

            Guard = new CollisionGuard(p => _context.CollisionReady == null || _context.CollisionReady(p, _profile.GuardRadius));
        }

        /// <summary>Raised when a dynamic object enters a chunk (DY-04).</summary>
        public event Action<WorldDynamic, ChunkCoord> OnEnterChunk;

        /// <summary>Raised after an object was frozen (T-33, RT-52).</summary>
        public event Action<WorldDynamic> OnFrozen;

        /// <summary>Raised after a frozen object resumed.</summary>
        public event Action<WorldDynamic> OnResumed;

        /// <summary>Raised after a Spawned object was spawned or a despawned Tracked object came back.</summary>
        public event Action<WorldDynamic> OnSpawned;

        /// <summary>Raised when an object is despawned (before it goes back to the pool or is deactivated).</summary>
        public event Action<WorldDynamic> OnDespawned;

        /// <summary>Set by the world: true if a spawn record's home chunk is loaded.</summary>
        internal Func<int, bool> HomeLoaded { get; set; }

        /// <summary>The spawn record of a Spawned object's GUID (-1 if none).</summary>
        public int RecordOf(string guid) => guid != null && _recordOf.TryGetValue(guid, out int r) ? r : -1;

        /// <summary>True unless the spawn record was disabled (T-33: a killed enemy that must not respawn).</summary>
        public bool IsRecordEnabled(int record) => (uint)record < (uint)_spawns.Length && !_spawns[record].Disabled;

        /// <summary>
        /// Enables or disables a spawn record (T-33, RT-60): a disabled record despawns its instance (state kept) and is
        /// never spawned again until enabled; enabling spawns it at once if its home chunk is loaded.
        /// </summary>
        public void SetRecordEnabled(int record, bool enabled)
        {
            if ((uint)record >= (uint)_spawns.Length || _spawns[record].Disabled == !enabled)
            {
                return;
            }

            _spawns[record].Disabled = !enabled;
            GameObject instance = _spawns[record].Instance;
            if (!enabled && instance != null)
            {
                var d = instance.GetComponent<WorldDynamic>();
                if (d != null && _byComponent.TryGetValue(d, out Dyn x))
                {
                    Despawn(x);
                }
                else
                {
                    _spawns[record].Instance = null;
                    _spawns[record].Despawned = true;
                    SpawnedAliveCount--;
                    _context.Pool?.Despawn(_context.Registry.Spawns[record].Prefab, instance);
                }
            }
            else if (enabled && HomeLoaded != null && HomeLoaded(record))
            {
                SpawnRecord(record);
            }
        }

        /// <summary>
        /// Captures the persistent state of every live object (<see cref="IWorldPersistent"/>) and copies all states by
        /// GUID, including those of despawned objects, to <paramref name="output"/> (T-33, DY-08).
        /// </summary>
        public void CaptureStates(Dictionary<string, string> output)
        {
            for (int i = 0; i < _all.Count; i++)
            {
                Dyn x = _all[i];
                if (x.Component != null && !x.Despawned)
                {
                    Capture(x);
                }
            }

            output.Clear();
            foreach (KeyValuePair<string, string> kv in _states)
            {
                output[kv.Key] = kv.Value;
            }
        }

        /// <summary>Replaces every stored state (T-33, snapshot restore) and restores live objects whose GUID has one.</summary>
        public void RestoreStates(IReadOnlyDictionary<string, string> states)
        {
            _states.Clear();
            if (states != null)
            {
                foreach (KeyValuePair<string, string> kv in states)
                {
                    _states[kv.Key] = kv.Value;
                }
            }

            for (int i = 0; i < _all.Count; i++)
            {
                Dyn x = _all[i];
                if (x.Component != null && !x.Despawned && _states.TryGetValue(KeyOf(x), out string state))
                {
                    Restore(x.Component.gameObject, state);
                }
            }
        }

        /// <summary>Copies the GUIDs of disabled spawn records to <paramref name="output"/>.</summary>
        public void DisabledRecords(List<string> output)
        {
            output.Clear();
            for (int i = 0; i < _spawns.Length; i++)
            {
                if (_spawns[i].Disabled)
                {
                    output.Add(_context.Registry.Spawns[i].Guid);
                }
            }
        }

        /// <summary>Raised when a dynamic object leaves a chunk (DY-04).</summary>
        public event Action<WorldDynamic, ChunkCoord> OnLeaveChunk;

        /// <summary>The defaults in use.</summary>
        public DynamicProfile Profile => _profile;

        /// <summary>The collision guard (DY-05); also for the player: <c>Guard.Hold(player)</c>, <c>Guard.IsReady(position)</c>.</summary>
        public CollisionGuard Guard { get; }

        /// <summary>The membership tracker.</summary>
        public ChunkMembershipTracker Tracker => _tracker;

        /// <summary>Registered objects.</summary>
        public int Count => _all.Count;

        /// <summary>Objects frozen now.</summary>
        public int FrozenCount { get; private set; }

        /// <summary>Objects despawned now (waiting to respawn).</summary>
        public int DespawnedCount { get; private set; }

        /// <summary>Spawned objects alive now.</summary>
        public int SpawnedAliveCount { get; private set; }

        /// <summary>Total despawns so far.</summary>
        public int DespawnCount { get; private set; }

        /// <summary>Total spawns so far (first spawns and respawns).</summary>
        public int SpawnCount { get; private set; }

        /// <summary>The instance of a spawn record, or null while not spawned.</summary>
        public GameObject SpawnedInstance(int record) => _spawns[record].Instance;

        /// <summary>A captured state by key (the GUID of a Spawned or registered object), or null.</summary>
        public string GetState(string key) => key != null && _states.TryGetValue(key, out string s) ? s : null;

        /// <summary>True if an object is registered and frozen.</summary>
        public bool IsFrozen(WorldDynamic d) => d != null && _byComponent.TryGetValue(d, out Dyn x) && x.Freeze.IsFrozen;

        /// <summary>True if an object is registered and despawned.</summary>
        public bool IsDespawned(WorldDynamic d) => d != null && _byComponent.TryGetValue(d, out Dyn x) && x.Despawned;

        /// <summary>True while the system holds an object deactivated (Despawn of a Tracked object); it stays registered.</summary>
        public bool IsHolding(WorldDynamic d) => IsDespawned(d);

        /// <summary>The chunk an object belongs to (with hysteresis).</summary>
        public bool TryGetChunk(WorldDynamic d, out ChunkCoord chunk)
        {
            chunk = default;
            if (d == null || !_byComponent.TryGetValue(d, out Dyn x) || x.Slot < 0)
            {
                return false;
            }

            chunk = _tracker.ChunkOf(x.Slot);
            return true;
        }

        /// <summary>
        /// Registers a GameObject (DY-01): adds a <see cref="WorldDynamic"/> if needed and sets its mode and policy.
        /// </summary>
        public WorldDynamic Register(GameObject go, DynamicMode mode = DynamicMode.Tracked, UnloadPolicy policy = UnloadPolicy.Freeze)
        {
            var d = go.GetComponent<WorldDynamic>();
            bool added = d == null;
            if (added)
            {
                bool active = go.activeSelf;
                go.SetActive(false); // configure before OnEnable registers it
                d = go.AddComponent<WorldDynamic>();
                d.Mode = mode;
                d.UseProfilePolicy = false;
                d.Policy = policy;
                go.SetActive(active);
            }
            else
            {
                d.Mode = mode;
                d.UseProfilePolicy = false;
                d.Policy = policy;
            }

            Register(d);
            return d;
        }

        /// <summary>
        /// Moves a registered object and holds it until the collision there is ready (DY-05): the safe way to teleport.
        /// </summary>
        public void Teleport(WorldDynamic d, Vector3 position, Quaternion rotation)
        {
            if (d == null)
            {
                return;
            }

            d.transform.SetPositionAndRotation(position, rotation);
            Physics.SyncTransforms();
            if (_byComponent.TryGetValue(d, out Dyn x) && x.Slot >= 0)
            {
                _tracker.Reset(x.Slot, Time.time);
                _tracker.TakeTeleported(x.Slot);
                UpdatePins(x);
            }

            if (d.NeedsTerrainCollision)
            {
                Guard.Hold(d.gameObject);
            }
        }

        /// <summary>The world's floating origin (T-43), or null.</summary>
        public OriginFrame Origin => _context.Origin;

        private float3 ToWorld(float3 unity) => _context.Origin != null ? _context.Origin.ToWorld(unity) : unity;

        private float3 ToUnity(float3 world) => _context.Origin != null ? _context.Origin.ToUnity(world) : world;

        /// <summary>
        /// Re-bases registered objects after the origin moved by <paramref name="delta"/> (T-43): objects outside the
        /// runtime root move by -delta (those under it moved with it), with their rigidbodies. Membership, pins and homes
        /// are kept in world coordinates, so nothing else changes.
        /// </summary>
        internal void ShiftOrigin(float3 delta)
        {
            var move = (Vector3)(-delta);
            for (int i = 0; i < _all.Count; i++)
            {
                WorldDynamic d = _all[i].Component;
                if (d == null || (_context.Root != null && d.transform.IsChildOf(_context.Root)))
                {
                    continue;
                }

                Transform t = d.transform;
                t.position += move;
                if (t.TryGetComponent(out Rigidbody body))
                {
                    body.position = t.position;
                }
            }
        }

        /// <summary>Registers a component (called by <see cref="WorldDynamic"/> when it is enabled in a loaded world).</summary>
        public void Register(WorldDynamic d)
        {
            if (_disposed || d == null || _byComponent.ContainsKey(d))
            {
                return;
            }

            var x = new Dyn { Component = d, HomePosition = ToWorld(d.transform.position), HomeRotation = d.transform.rotation, Record = _pendingRecord };
            d.System = this;
            _byComponent.Add(d, x);
            _all.Add(x);
            if (d.Mode == DynamicMode.Independent)
            {
                return;
            }

            x.Slot = _tracker.Add(d.transform, Time.time);
            while (_bySlot.Count <= x.Slot)
            {
                _bySlot.Add(null);
            }

            _bySlot[x.Slot] = x;
            if (d.NeedsTerrainCollision)
            {
                Guard.Hold(d.gameObject);
            }

            UpdatePins(x);
        }

        /// <summary>Stops managing an object (restores it if frozen).</summary>
        public void Unregister(WorldDynamic d)
        {
            if (d == null || !_byComponent.TryGetValue(d, out Dyn x))
            {
                return;
            }

            if (x.Freeze.IsFrozen)
            {
                x.Freeze.Resume();
            }

            Guard.Forget(d.gameObject, true);
            Unpin(x);
            if (x.Slot >= 0)
            {
                _bySlot[x.Slot] = null;
                _tracker.Remove(x.Slot);
            }

            _byComponent.Remove(d);
            _all.Remove(x);
            d.System = null;
        }

        /// <summary>Adds a World Interest source.</summary>
        public void AddInterest(WorldInterest interest)
        {
            if (interest == null || _interests.Contains(interest))
            {
                return;
            }

            interest.Attach(this);
            _interests.Add(interest);
            _context.Interests.Add(interest);
            _context.Interests.Add(interest.LookAhead);
        }

        /// <summary>Removes a World Interest source.</summary>
        public void RemoveInterest(WorldInterest interest)
        {
            if (_interests.Remove(interest))
            {
                _context.Interests.Remove(interest);
                _context.Interests.Remove(interest.LookAhead);
            }
        }

        /// <summary>Finds the World Dynamic and World Interest components enabled before the world loaded.</summary>
        public void RegisterExisting()
        {
            foreach (WorldDynamic d in UnityEngine.Object.FindObjectsByType<WorldDynamic>(FindObjectsInactive.Exclude))
            {
                Register(d);
            }

            foreach (WorldInterest i in UnityEngine.Object.FindObjectsByType<WorldInterest>(FindObjectsInactive.Exclude))
            {
                AddInterest(i);
            }
        }

        /// <summary>Runs memberships, policies and the guard (once per frame, after the streamer).</summary>
        public void Tick(float time)
        {
            if (_disposed)
            {
                return;
            }

            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < _interests.Count; i++)
            {
                _interests[i].UpdateVelocity(time);
            }

            _tracker.Update(time, _profile.UpdateInterval, _profile.MinMove, _profile.MaxUpdatesPerFrame, _profile.Hysteresis, _profile.TeleportDistance);
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            int frozen = 0, despawned = 0;
            for (int i = 0; i < _all.Count; i++)
            {
                Dyn x = _all[i];
                if (x.Slot < 0 || x.Component == null)
                {
                    continue;
                }

                if (_tracker.TakeTeleported(x.Slot) && x.Component.NeedsTerrainCollision && !x.Freeze.IsFrozen && !x.Despawned)
                {
                    Guard.Hold(x.Component.gameObject);
                }

                ApplyPolicy(x, time);
                if (i < _all.Count && _all[i] == x)
                {
                    frozen += x.Freeze.IsFrozen ? 1 : 0;
                    despawned += x.Despawned ? 1 : 0;
                }
            }

            FrozenCount = frozen;
            DespawnedCount = despawned;
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            Guard.Tick();
            double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            LastTickPhases = new double3((t1 - t0) * ms, (t2 - t1) * ms, (System.Diagnostics.Stopwatch.GetTimestamp() - t2) * ms);
        }

        /// <summary>Main-thread milliseconds of the last <see cref="Tick"/> by part (T-43): x memberships, y policies, z terrain-collision guard.</summary>
        public double3 LastTickPhases { get; private set; }

        /// <summary>Called by <see cref="DynamicSpawnLayer"/> when a home chunk becomes active: spawns its records.</summary>
        public void SpawnRecord(int record)
        {
            if (_context.Pool == null || (uint)record >= (uint)_spawns.Length)
            {
                return;
            }

            ref SpawnSlot slot = ref _spawns[record];
            if (slot.Instance != null)
            {
                return;
            }

            SpawnRecord r = _context.Registry.Spawns[record];
            if (slot.Disabled || (slot.EverSpawned && slot.Despawned && !RespawnsAtHome(r)))
            {
                return;
            }

            _pendingRecord = record;
            GameObject go;
            try
            {
                float4x4 m = r.LocalToWorld;
                m.c3.xyz = ToUnity(m.c3.xyz); // pools place in Unity space (T-43)
                go = _context.Pool.Spawn(r.Prefab, m, r.Layer, r.Tag);
            }
            finally
            {
                _pendingRecord = -1;
            }

            if (go == null)
            {
                return;
            }

            slot.Instance = go;
            slot.Despawned = false;
            SpawnCount++;
            SpawnedAliveCount++;
            var d = go.GetComponent<WorldDynamic>();
            if (d != null && d.System == null)
            {
                _pendingRecord = record;
                Register(d);
                _pendingRecord = -1;
            }

            Restore(go, GetState(r.Guid) ?? r.Parameters);
            slot.EverSpawned = true;
            if (d != null)
            {
                OnSpawned?.Invoke(d);
            }
        }

        /// <summary>Adds layers to both pin masks (the spawn layer is created after the system).</summary>
        public void SpawnMasks(uint layers)
        {
            _context.CollisionMask |= layers;
            _context.FullMask |= layers;
        }

        /// <summary>Stops every policy, restores frozen objects and unpins.</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            for (int i = _all.Count - 1; i >= 0; i--)
            {
                Unregister(_all[i].Component);
            }

            foreach (WorldInterest interest in _interests.ToArray())
            {
                RemoveInterest(interest);
            }

            _disposed = true;
            if (_ownsProfile)
            {
                if (Application.isPlaying)
                {
                    UnityEngine.Object.Destroy(_profile);
                }
                else
                {
                    UnityEngine.Object.DestroyImmediate(_profile);
                }
            }
        }

        private bool RespawnsAtHome(SpawnRecord r)
        {
            GameObject prefab = (uint)r.Prefab < (uint)_context.Registry.Prefabs.Count ? _context.Registry.Prefabs[r.Prefab] : null;
            return prefab == null || !prefab.TryGetComponent(out WorldDynamic d) || d.RespawnAtHome;
        }

        private UnloadPolicy PolicyOf(WorldDynamic d) =>
            !d.UseProfilePolicy ? d.Policy : d.Mode == DynamicMode.Spawned ? _profile.SpawnedPolicy : _profile.TrackedPolicy;

        private bool IsLoaded(ChunkCoord chunk) => _context.Streamer.GetState(_context.ReferenceLayer, chunk) == ChunkState.Active;

        private void ApplyPolicy(Dyn x, float time)
        {
            WorldDynamic d = x.Component;
            UnloadPolicy policy = PolicyOf(d);
            if (policy == UnloadPolicy.KeepChunkLoaded)
            {
                UpdatePins(x);
                if (x.Freeze.IsFrozen)
                {
                    Resume(x);
                }

                return;
            }

            Unpin(x);
            ChunkCoord chunk = _tracker.ChunkOf(x.Slot);
            bool loaded = IsLoaded(chunk);
            x.SeenLoaded |= loaded;
            if (x.Record >= 0 && !x.SeenLoaded)
            {
                return; // just spawned: its chunk's collision may follow the spawn layer by a frame or two
            }

            switch (policy)
            {
                case UnloadPolicy.Freeze:
                    if (!loaded && !x.Freeze.IsFrozen)
                    {
                        Capture(x);
                        Guard.Forget(d.gameObject, true);
                        x.Freeze.Freeze(d.gameObject);
                        OnFrozen?.Invoke(d);
                    }
                    else if (loaded && x.Freeze.IsFrozen)
                    {
                        Resume(x);
                    }

                    break;
                case UnloadPolicy.Despawn:
                    if (!x.Despawned && !loaded)
                    {
                        Despawn(x);
                    }
                    else if (x.Despawned && x.Record < 0 && d.RespawnAtHome)
                    {
                        // A Tracked object comes back at home when its home chunk loads again.
                        bool homeLoaded = IsLoaded(_context.Streamer.Grid.WorldToChunk((float3)x.HomePosition));
                        if (homeLoaded && !x.HomeLoaded)
                        {
                            RespawnTracked(x, time);
                        }

                        x.HomeLoaded = homeLoaded;
                    }

                    break;
                case UnloadPolicy.Custom:
                    if (loaded != x.ChunkLoaded)
                    {
                        _handlers.Clear();
                        d.GetComponents(_handlers);
                        foreach (IWorldDynamicHandler h in _handlers)
                        {
                            if (loaded)
                            {
                                h.OnChunkLoaded(d, chunk);
                            }
                            else
                            {
                                h.OnChunkUnloading(d, chunk);
                            }
                        }
                    }

                    break;
            }

            x.ChunkLoaded = loaded;
        }

        private void Resume(Dyn x)
        {
            x.Freeze.Resume();
            Restore(x.Component.gameObject, null);
            OnResumed?.Invoke(x.Component);
            if (x.Component.NeedsTerrainCollision)
            {
                Guard.Hold(x.Component.gameObject);
            }
        }

        private void Despawn(Dyn x)
        {
            WorldDynamic d = x.Component;
            Capture(x);
            OnDespawned?.Invoke(d);
            Guard.Forget(d.gameObject, true);
            DespawnCount++;
            if (x.Record >= 0)
            {
                // Spawned: back to the pool; the record respawns when its home chunk loads again.
                int record = x.Record;
                Unregister(d);
                ref SpawnSlot slot = ref _spawns[record];
                slot.Instance = null;
                slot.Despawned = true;
                SpawnedAliveCount--;
                _context.Pool?.Despawn(_context.Registry.Spawns[record].Prefab, d.gameObject);
                return;
            }

            x.Despawned = true;
            x.HomeLoaded = IsLoaded(_context.Streamer.Grid.WorldToChunk((float3)x.HomePosition));
            d.gameObject.SetActive(false);
        }

        private void RespawnTracked(Dyn x, float time)
        {
            WorldDynamic d = x.Component;
            d.transform.SetPositionAndRotation(ToUnity(x.HomePosition), x.HomeRotation);
            x.Despawned = false;
            d.gameObject.SetActive(true);
            _tracker.Reset(x.Slot, time);
            SpawnCount++;
            Restore(d.gameObject, GetState(KeyOf(x)));
            if (d.NeedsTerrainCollision)
            {
                Guard.Hold(d.gameObject);
            }

            OnSpawned?.Invoke(d);
        }

        private void Capture(Dyn x)
        {
            _persistent.Clear();
            x.Component.GetComponents(_persistent);
            string key = KeyOf(x);
            foreach (IWorldPersistent p in _persistent)
            {
                _states[key] = p.CaptureState();
            }
        }

        private void Restore(GameObject go, string state)
        {
            if (state == null)
            {
                return;
            }

            _persistent.Clear();
            go.GetComponents(_persistent);
            foreach (IWorldPersistent p in _persistent)
            {
                p.RestoreState(state);
            }
        }

        private string KeyOf(Dyn x)
        {
            if (x.Record >= 0)
            {
                return _context.Registry.Spawns[x.Record].Guid;
            }

            x.Component.EnsureGuid();
            return x.Component.Guid;
        }

        private void UpdatePins(Dyn x)
        {
            if (x.Slot < 0 || PolicyOf(x.Component) != UnloadPolicy.KeepChunkLoaded)
            {
                return;
            }

            // Every chunk within the pin margin (at most four), so the chunk ahead loads before a border is crossed.
            uint mask = x.Component.PinDetail == PinDetail.Full ? _context.FullMask : _context.CollisionMask;
            ChunkGrid grid = _context.Streamer.Grid;
            float3 p = ToWorld(x.Component.transform.position);
            grid.ChunksInRadius(p.xz, _profile.PinMargin, out int2 min, out int2 max);
            max = math.min(max, min + 1);
            int wanted = 0;
            bool same = true;
            for (int z = min.y; z <= max.y; z++)
            {
                for (int cx = min.x; cx <= max.x; cx++)
                {
                    var chunk = new ChunkCoord(cx, z);
                    if (grid.DistanceToChunk(p.xz, chunk) > _profile.PinMargin)
                    {
                        continue;
                    }

                    same &= wanted < x.PinCount && x.Pins[wanted].Chunk.Equals(chunk) && x.Pins[wanted].LayerMask == mask;
                    _pinScratch[wanted++] = chunk;
                }
            }

            if (same && wanted == x.PinCount)
            {
                return;
            }

            // Pin the new set before dropping the old one, so a chunk in both never unloads in between.
            int oldCount = x.PinCount;
            for (int i = 0; i < oldCount; i++)
            {
                _oldPins[i] = x.Pins[i];
            }

            for (int i = 0; i < wanted; i++)
            {
                x.Pins[i] = _context.Streamer.Pin(_pinScratch[i], mask);
            }

            x.PinCount = wanted;
            for (int i = 0; i < oldCount; i++)
            {
                _context.Streamer.Unpin(_oldPins[i]);
            }
        }

        private void Unpin(Dyn x)
        {
            for (int i = 0; i < x.PinCount; i++)
            {
                _context.Streamer.Unpin(x.Pins[i]);
                x.Pins[i] = default;
            }

            x.PinCount = 0;
        }

        private void OnEnter(int slot, ChunkCoord chunk)
        {
            Dyn x = slot < _bySlot.Count ? _bySlot[slot] : null;
            if (x != null)
            {
                UpdatePins(x);
                OnEnterChunk?.Invoke(x.Component, chunk);
            }
        }

        private void OnLeave(int slot, ChunkCoord chunk)
        {
            Dyn x = slot < _bySlot.Count ? _bySlot[slot] : null;
            if (x != null)
            {
                OnLeaveChunk?.Invoke(x.Component, chunk);
            }
        }
    }

    /// <summary>
    /// Spawns the world's Spawned dynamic objects when their home chunk becomes active (T-32, DY-02). Spawn records live in
    /// the prefab registry (no chunk I/O); the layer loads within the terrain collision radius, so spawned objects always
    /// have ground. Despawning follows the object's own policy in <see cref="DynamicsSystem"/>.
    /// </summary>
    public sealed class DynamicSpawnLayer : IChunkLayer
    {
        private readonly DynamicsSystem _system;
        private readonly Dictionary<ChunkCoord, List<int>> _byChunk = new Dictionary<ChunkCoord, List<int>>();

        /// <summary>Creates the layer over a registry's spawn records.</summary>
        public DynamicSpawnLayer(WorldPrefabRegistry registry, ChunkGrid grid, DynamicsSystem system)
        {
            _system = system ?? throw new ArgumentNullException(nameof(system));
            if (registry == null)
            {
                return;
            }

            for (int i = 0; i < registry.Spawns.Count; i++)
            {
                Vector3 home = registry.Spawns[i].LocalToWorld.GetColumn(3);
                ChunkCoord chunk = grid.WorldToChunk((float3)home);
                if (!_byChunk.TryGetValue(chunk, out List<int> list))
                {
                    _byChunk.Add(chunk, list = new List<int>(2));
                }

                list.Add(i);
            }
        }

        /// <inheritdoc/>
        public string Name => "Dynamic Spawns";

        /// <summary>Number of chunks with spawn records.</summary>
        public int ChunkCount => _byChunk.Count;

        /// <inheritdoc/>
        public float GetRadius(in LayerRadii radii) => radii.TerrainCollision;

        /// <inheritdoc/>
        public bool HasData(ChunkCoord chunk) => _byChunk.ContainsKey(chunk);

        /// <inheritdoc/>
        public void BeginFrame()
        {
        }

        /// <inheritdoc/>
        public void Load(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public bool PollLoaded(ChunkEntry entry, out bool failed)
        {
            failed = false;
            return true;
        }

        /// <inheritdoc/>
        public bool Activate(ChunkEntry entry, FrameBudget budget)
        {
            if (_byChunk.TryGetValue(entry.Chunk, out List<int> records))
            {
                foreach (int r in records)
                {
                    _system.SpawnRecord(r);
                }
            }

            return true;
        }

        /// <inheritdoc/>
        public void Deactivate(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void Release(ChunkEntry entry)
        {
        }

        /// <inheritdoc/>
        public void EndFrame(FrameBudget budget)
        {
        }

        /// <inheritdoc/>
        public void Dispose()
        {
        }
    }

    /// <summary>The default pool of spawned objects (DY-09): instances of the world's prefab pool.</summary>
    public sealed class DefaultWorldObjectPool : IWorldObjectPool
    {
        private readonly PrefabInstancePool _pool;
        private readonly OriginFrame _origin;

        /// <summary>Wraps a prefab pool whose instances live under the runtime root.</summary>
        /// <param name="pool">The prefab pool.</param>
        /// <param name="origin">The world's floating origin (T-43), or null.</param>
        public DefaultWorldObjectPool(PrefabInstancePool pool, OriginFrame origin = null)
        {
            _pool = pool ?? throw new ArgumentNullException(nameof(pool));
            _origin = origin;
        }

        /// <inheritdoc/>
        public GameObject Spawn(int prefab, in float4x4 localToWorld, int layer, int tag)
        {
            // Unity space in; the pool places root-relative, which is absolute world coordinates.
            float4x4 m = localToWorld;
            if (_origin != null)
            {
                m.c3.xyz = _origin.ToWorld(m.c3.xyz);
            }

            return _pool.Acquire(prefab, m, layer, tag, true);
        }

        /// <inheritdoc/>
        public void Despawn(int prefab, GameObject instance) => _pool.Release(prefab, instance);
    }
}

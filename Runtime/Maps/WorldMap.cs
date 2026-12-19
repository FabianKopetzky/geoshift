using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Zones;
using Unity.Mathematics;
using UnityEngine;

namespace LowPolyWorldbuilder.Maps
{
    /// <summary>Identifies a runtime marker. A handle of a removed marker stays invalid even when its slot is reused.</summary>
    public readonly struct MarkerHandle : IEquatable<MarkerHandle>
    {
        /// <summary>The slot in <see cref="WorldMap"/>'s marker array.</summary>
        public readonly int Slot;

        /// <summary>Generation of the slot when the handle was made.</summary>
        public readonly int Generation;

        internal MarkerHandle(int slot, int generation)
        {
            Slot = slot;
            Generation = generation;
        }

        /// <summary>True for the default (no marker) handle.</summary>
        public bool IsNone => Generation == 0;

        /// <inheritdoc/>
        public bool Equals(MarkerHandle other) => Slot == other.Slot && Generation == other.Generation;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is MarkerHandle h && Equals(h);

        /// <inheritdoc/>
        public override int GetHashCode() => Slot * 397 ^ Generation;
    }

    /// <summary>One marker slot of <see cref="WorldMap"/>. UI controls read these from the map's single array.</summary>
    public struct MapMarkerRecord
    {
        /// <summary>The marker's type.</summary>
        public MapMarkerType Type;

        /// <summary>World position.</summary>
        public float3 Position;

        /// <summary>Heading in degrees clockwise from north.</summary>
        public float Yaw;

        /// <summary>Label text.</summary>
        public string Text;

        /// <summary>Shown or hidden by code.</summary>
        public bool Visible;

        /// <summary>False until the player discovers the marker.</summary>
        public bool Discovered;

        /// <summary>The transform the marker follows, or null.</summary>
        public Transform Follow;

        /// <summary>True if the slot holds a marker.</summary>
        public bool Alive;

        /// <summary>True if the marker came from the world data.</summary>
        public bool Authored;

        internal int Generation;
    }

    /// <summary>
    /// The runtime map of a world (MM-06, T-37; <c>world.Map</c>): markers with handles, the world-to-map transform of the
    /// <see cref="MapAsset"/> and the zone index for the overlay. Markers live in one array that
    /// <see cref="GetRecord"/> exposes, so UI controls read them without allocating; a follower's position is refreshed in
    /// <see cref="Tick"/> (the world calls it every frame).
    /// </summary>
    public sealed class WorldMap
    {
        private MapMarkerRecord[] _records = new MapMarkerRecord[16];
        private readonly Stack<int> _free = new Stack<int>();
        private int _slotCount;
        private int _followers;

        /// <summary>Creates a map for an asset (may be null: markers still work, map coordinates are zero).</summary>
        /// <param name="asset">The captured map.</param>
        /// <param name="zones">The world's zones for the overlay, or null.</param>
        public WorldMap(MapAsset asset, ZoneIndex zones)
        {
            Asset = asset;
            Zones = zones;
        }

        /// <summary>The captured map, or null.</summary>
        public MapAsset Asset { get; }

        /// <summary>Zones for the overlay and area labels (<see cref="ZoneIndex.MapEntries"/>), or null.</summary>
        public ZoneIndex Zones { get; }

        /// <summary>Number of slots in use (some may be free): iterate <c>0</c> to this and skip records that are not alive.</summary>
        public int SlotCount => _slotCount;

        /// <summary>Number of markers.</summary>
        public int Count { get; private set; }

        /// <summary>Increases whenever a marker is added, removed or changed, and when a follower moves.</summary>
        public int Version { get; private set; }

        /// <summary>A marker was added.</summary>
        public event Action<MarkerHandle> MarkerAdded;

        /// <summary>A marker was removed (its handle is already invalid).</summary>
        public event Action<MarkerHandle> MarkerRemoved;

        /// <summary>A marker was moved by code, shown, hidden, discovered or renamed.</summary>
        public event Action<MarkerHandle> MarkerChanged;

        /// <summary>Reads a slot (no copy). Check <see cref="MapMarkerRecord.Alive"/>.</summary>
        public ref readonly MapMarkerRecord GetRecord(int slot) => ref _records[slot];

        /// <summary>The handle of a live slot.</summary>
        public MarkerHandle HandleOf(int slot) => new MarkerHandle(slot, _records[slot].Generation);

        /// <summary>True if the handle names a live marker.</summary>
        public bool IsValid(MarkerHandle handle) => handle.Generation != 0 && handle.Slot >= 0 && handle.Slot < _slotCount
            && _records[handle.Slot].Alive && _records[handle.Slot].Generation == handle.Generation;

        /// <summary>Adds a marker at a position.</summary>
        /// <summary>
        /// The loaded world's floating origin (T-43), or null. The API takes and returns Unity-space positions; records
        /// (<see cref="GetRecord"/>) keep world coordinates, which is what map views draw.
        /// </summary>
        public LowPolyWorldbuilder.Core.OriginFrame Origin { get; set; }

        private float3 ToWorld(float3 unity) => Origin != null ? Origin.ToWorld(unity) : unity;

        private float3 ToUnity(float3 world) => Origin != null ? Origin.ToUnity(world) : world;

        public MarkerHandle AddMarker(MapMarkerType type, float3 position, string text = "")
        {
            return Add(type, ToWorld(position), 0f, text, null, true, false);
        }

        /// <summary>Adds a marker that follows a transform (position, and heading if the type rotates with its owner).</summary>
        public MarkerHandle AddMarker(MapMarkerType type, Transform follow, string text = "")
        {
            if (follow == null)
            {
                throw new ArgumentNullException(nameof(follow));
            }

            return Add(type, ToWorld(follow.position), follow.eulerAngles.y, text, follow, true, false);
        }

        /// <summary>Adds the markers authored in the world data. Types are looked up by name on the map asset.</summary>
        public void AddAuthored(MapMarkerSet set)
        {
            if (set == null)
            {
                return;
            }

            foreach (AuthoredMarker m in set.Markers)
            {
                MapMarkerType type = null;
                if (Asset != null)
                {
                    foreach (MapMarkerType t in Asset.MarkerTypes)
                    {
                        if (t != null && t.name == m.TypeName)
                        {
                            type = t;
                            break;
                        }
                    }
                }

                if (type != null)
                {
                    Add(type, m.Position, m.Yaw, m.Text, null, m.Discovered, true);
                }
            }
        }

        /// <summary>Removes a marker. Returns false if the handle is not valid.</summary>
        public bool Remove(MarkerHandle handle)
        {
            if (!IsValid(handle))
            {
                return false;
            }

            ref MapMarkerRecord r = ref _records[handle.Slot];
            if (r.Follow != null)
            {
                _followers--;
            }

            int generation = r.Generation;
            r = default;
            r.Generation = generation;
            _free.Push(handle.Slot);
            Count--;
            Version++;
            MarkerRemoved?.Invoke(handle);
            return true;
        }

        /// <summary>Moves a marker to a position and stops it following a transform.</summary>
        public bool Move(MarkerHandle handle, float3 position)
        {
            if (!IsValid(handle))
            {
                return false;
            }

            ref MapMarkerRecord r = ref _records[handle.Slot];
            if (r.Follow != null)
            {
                _followers--;
                r.Follow = null;
            }

            r.Position = ToWorld(position);
            Changed(handle);
            return true;
        }

        /// <summary>Makes a marker follow a transform.</summary>
        public bool Follow(MarkerHandle handle, Transform target)
        {
            if (!IsValid(handle) || target == null)
            {
                return false;
            }

            ref MapMarkerRecord r = ref _records[handle.Slot];
            if (r.Follow == null)
            {
                _followers++;
            }

            r.Follow = target;
            Changed(handle);
            return true;
        }

        /// <summary>Shows or hides a marker.</summary>
        public bool SetVisible(MarkerHandle handle, bool visible)
        {
            if (!IsValid(handle))
            {
                return false;
            }

            _records[handle.Slot].Visible = visible;
            Changed(handle);
            return true;
        }

        /// <summary>Marks a marker as discovered (or not). Undiscovered markers are not shown.</summary>
        public bool SetDiscovered(MarkerHandle handle, bool discovered)
        {
            if (!IsValid(handle))
            {
                return false;
            }

            _records[handle.Slot].Discovered = discovered;
            Changed(handle);
            return true;
        }

        /// <summary>Changes the label text.</summary>
        public bool SetText(MarkerHandle handle, string text)
        {
            if (!IsValid(handle))
            {
                return false;
            }

            _records[handle.Slot].Text = text ?? "";
            Changed(handle);
            return true;
        }

        /// <summary>Current position of a marker.</summary>
        public bool TryGetPosition(MarkerHandle handle, out float3 position)
        {
            position = default;
            if (!IsValid(handle))
            {
                return false;
            }

            position = ToUnity(_records[handle.Slot].Position);
            return true;
        }

        /// <summary>World position to normalised map coordinates (0, 0 south-west to 1, 1 north-east); zero without a map asset.</summary>
        public float2 WorldToMap(float3 world) => Asset != null ? Asset.WorldToMap(ToWorld(world)) : float2.zero;

        /// <summary>Normalised map coordinates to world (x, z); zero without a map asset.</summary>
        public float2 MapToWorld(float2 map) => Asset != null ? ToUnity(new float3(Asset.MapToWorld(map).x, 0f, Asset.MapToWorld(map).y)).xz : float2.zero;

        /// <summary>
        /// Appends the handles of the visible, discovered markers inside a world rectangle (x, z) to <paramref name="results"/>
        /// (the list is not cleared). Allocates nothing if the list has room.
        /// </summary>
        /// <returns>The number added.</returns>
        public int GetMarkersInRect(Rect worldRect, List<MarkerHandle> results, bool includeHidden = false)
        {
            int added = 0;
            if (Origin != null)
            {
                worldRect.position += new Vector2(Origin.OffsetF.x, Origin.OffsetF.z); // Unity-space rectangle (T-43)
            }

            for (int i = 0; i < _slotCount; i++)
            {
                ref MapMarkerRecord r = ref _records[i];
                if (!r.Alive || (!includeHidden && (!r.Visible || !r.Discovered)))
                {
                    continue;
                }

                if (r.Position.x >= worldRect.xMin && r.Position.x <= worldRect.xMax && r.Position.z >= worldRect.yMin && r.Position.z <= worldRect.yMax)
                {
                    results.Add(new MarkerHandle(i, r.Generation));
                    added++;
                }
            }

            return added;
        }

        /// <summary>Refreshes the positions of markers that follow a transform. Called every frame by the world; allocates nothing.</summary>
        public void Tick()
        {
            if (_followers == 0)
            {
                return;
            }

            bool moved = false;
            for (int i = 0; i < _slotCount; i++)
            {
                ref MapMarkerRecord r = ref _records[i];
                if (!r.Alive || r.Follow == null)
                {
                    if (r.Alive && ReferenceEquals(r.Follow, null) == false)
                    {
                        // Destroyed owner: the marker stays where it was.
                        r.Follow = null;
                        _followers--;
                    }

                    continue;
                }

                float3 p = ToWorld(r.Follow.position);
                float yaw = r.Follow.eulerAngles.y;
                if (p.x != r.Position.x || p.y != r.Position.y || p.z != r.Position.z || yaw != r.Yaw)
                {
                    r.Position = new float3(p.x, p.y, p.z);
                    r.Yaw = yaw;
                    moved = true;
                }
            }

            if (moved)
            {
                Version++;
            }
        }

        private MarkerHandle Add(MapMarkerType type, float3 position, float yaw, string text, Transform follow, bool discovered, bool authored)
        {
            if (type == null)
            {
                throw new ArgumentNullException(nameof(type));
            }

            int slot;
            if (_free.Count > 0)
            {
                slot = _free.Pop();
            }
            else
            {
                if (_slotCount == _records.Length)
                {
                    Array.Resize(ref _records, _records.Length * 2);
                }

                slot = _slotCount++;
            }

            int generation = _records[slot].Generation + 1;
            _records[slot] = new MapMarkerRecord
            {
                Type = type, Position = position, Yaw = yaw, Text = text ?? "", Visible = true, Discovered = discovered, Follow = follow, Alive = true, Authored = authored,
                Generation = generation,
            };
            if (follow != null)
            {
                _followers++;
            }

            Count++;
            Version++;
            var handle = new MarkerHandle(slot, generation);
            MarkerAdded?.Invoke(handle);
            return handle;
        }

        private void Changed(MarkerHandle handle)
        {
            Version++;
            MarkerChanged?.Invoke(handle);
        }
    }
}

using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using Unity.Collections;
using Unity.Mathematics;

namespace LowPolyWorldbuilder.Foliage
{
    /// <summary>
    /// One removed foliage instance (T-33, FO-36): its index in the chunk blob plus type and position, so a removal from
    /// an older bake can be matched again after the chunk was re-baked (product owner T33-0).
    /// </summary>
    public struct FoliageRemoval
    {
        /// <summary>Index in the chunk's foliage blob (-1 once matching failed).</summary>
        public int Index;

        /// <summary>Foliage type index (<see cref="FoliageInstance.TypeId"/>); -1 if unknown (matched by index only).</summary>
        public int Type;

        /// <summary>World position of the instance.</summary>
        public float3 Position;

        /// <summary>1 once matched against the loaded blob.</summary>
        public int Verified;
    }

    /// <summary>
    /// Identifies one baked foliage instance (T-33): its chunk and its index in the chunk's blob. Stable for a given bake;
    /// snapshots also store type and position, so removals survive a re-bake (product owner T33-0).
    /// </summary>
    public readonly struct FoliageInstanceId : System.IEquatable<FoliageInstanceId>
    {
        /// <summary>Creates an id.</summary>
        public FoliageInstanceId(ChunkCoord chunk, int index)
        {
            Chunk = chunk;
            Index = index;
        }

        /// <summary>The chunk.</summary>
        public ChunkCoord Chunk { get; }

        /// <summary>Index in the chunk's blob.</summary>
        public int Index { get; }

        /// <inheritdoc/>
        public bool Equals(FoliageInstanceId other) => Chunk.Equals(other.Chunk) && Index == other.Index;

        /// <inheritdoc/>
        public override bool Equals(object obj) => obj is FoliageInstanceId other && Equals(other);

        /// <inheritdoc/>
        public override int GetHashCode() => Chunk.GetHashCode() * 397 ^ Index;

        /// <inheritdoc/>
        public override string ToString() => $"Foliage {Chunk}#{Index}";
    }

    /// <summary>
    /// Removed foliage instances per chunk (T-33, RT-60, FO-36): the foliage layers skip them whenever a chunk loads, so a
    /// chopped tree stays chopped. Owned by the world.
    /// </summary>
    public sealed class FoliageRemovals
    {
        /// <summary>A removal matches its index if the instance there has its type and lies within this distance.</summary>
        public const float SameInstanceDistance = 0.05f;

        /// <summary>Otherwise the nearest instance of the same type within this distance is taken (re-baked chunks).</summary>
        public const float MatchDistance = 0.5f;

        private readonly Dictionary<ChunkCoord, List<FoliageRemoval>> _chunks = new Dictionary<ChunkCoord, List<FoliageRemoval>>(16);

        /// <summary>Incremented on every change.</summary>
        public int Version { get; private set; }

        /// <summary>Removed instances in total.</summary>
        public int Count { get; private set; }

        /// <summary>The chunks with removals.</summary>
        public IEnumerable<ChunkCoord> Chunks => _chunks.Keys;

        /// <summary>The removals of a chunk (empty if none).</summary>
        public IReadOnlyList<FoliageRemoval> Of(ChunkCoord chunk) =>
            _chunks.TryGetValue(chunk, out List<FoliageRemoval> list) ? list : (IReadOnlyList<FoliageRemoval>)System.Array.Empty<FoliageRemoval>();

        /// <summary>True if the chunk has removals.</summary>
        public bool Has(ChunkCoord chunk) => _chunks.Count > 0 && _chunks.ContainsKey(chunk);

        /// <summary>True if the instance at a blob index is removed.</summary>
        public bool Contains(ChunkCoord chunk, int index)
        {
            if (!_chunks.TryGetValue(chunk, out List<FoliageRemoval> list))
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Index == index)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Adds a removal; false if that index is already removed.</summary>
        public bool Add(ChunkCoord chunk, FoliageRemoval removal)
        {
            if (Contains(chunk, removal.Index))
            {
                return false;
            }

            if (!_chunks.TryGetValue(chunk, out List<FoliageRemoval> list))
            {
                list = new List<FoliageRemoval>(4);
                _chunks.Add(chunk, list);
            }

            list.Add(removal);
            Count++;
            Version++;
            return true;
        }

        /// <summary>Restores an instance; false if it was not removed.</summary>
        public bool Remove(ChunkCoord chunk, int index)
        {
            if (!_chunks.TryGetValue(chunk, out List<FoliageRemoval> list))
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Index == index)
                {
                    list.RemoveAt(i);
                    Count--;
                    Version++;
                    if (list.Count == 0)
                    {
                        _chunks.Remove(chunk);
                    }

                    return true;
                }
            }

            return false;
        }

        /// <summary>Removes everything.</summary>
        public void Clear()
        {
            _chunks.Clear();
            Count = 0;
            Version++;
        }

        /// <summary>Copies a chunk's removals into a job input list.</summary>
        public void CopyTo(ChunkCoord chunk, NativeList<FoliageRemoval> output)
        {
            output.Clear();
            if (!_chunks.TryGetValue(chunk, out List<FoliageRemoval> list))
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                output.Add(list[i]);
            }
        }

        /// <summary>
        /// Applies the matches a decode job found (<see cref="Match"/>): indices move to the matched instance, unmatched
        /// removals are dropped. Only removals still present (by their old index) are updated.
        /// </summary>
        public void ApplyMatches(ChunkCoord chunk, NativeList<FoliageRemoval> input, NativeList<int> matched)
        {
            if (!_chunks.TryGetValue(chunk, out List<FoliageRemoval> list) || input.Length == 0)
            {
                return;
            }

            bool changed = false;
            for (int k = 0; k < input.Length && k < matched.Length; k++)
            {
                FoliageRemoval before = input[k];
                if (before.Verified != 0 && matched[k] == before.Index)
                {
                    continue;
                }

                for (int i = 0; i < list.Count; i++)
                {
                    // The same removal: index, type and position as copied (an index moved earlier in this loop never matches).
                    if (list[i].Index != before.Index || list[i].Type != before.Type || !list[i].Position.Equals(before.Position))
                    {
                        continue;
                    }

                    if (matched[k] < 0)
                    {
                        list.RemoveAt(i);
                        Count--;
                    }
                    else
                    {
                        FoliageRemoval r = list[i];
                        r.Index = matched[k];
                        r.Verified = 1;
                        list[i] = r;
                    }

                    changed = true;
                    break;
                }
            }

            if (list.Count == 0)
            {
                _chunks.Remove(chunk);
            }

            if (changed)
            {
                Version++;
            }
        }

        /// <summary>
        /// Matches removals against a chunk's instances (Burst-compatible, called by the decode jobs): the stored index if
        /// type and position agree, else the nearest instance of the same type within <see cref="MatchDistance"/>, else -1.
        /// Marks the matched instances in <paramref name="skip"/> (one byte per instance).
        /// </summary>
        public static void Match(NativeArray<FoliageInstance> instances, in FoliageQuantizer quantizer, NativeList<FoliageRemoval> removals, NativeList<int> matched,
            NativeList<byte> skip)
        {
            matched.Clear();
            skip.Clear();
            if (removals.Length == 0)
            {
                return;
            }

            skip.Resize(instances.Length, NativeArrayOptions.ClearMemory);
            for (int k = 0; k < removals.Length; k++)
            {
                FoliageRemoval r = removals[k];
                int found = -1;
                if ((uint)r.Index < (uint)instances.Length &&
                    (r.Type < 0 || (instances[r.Index].TypeId == r.Type && math.distance(quantizer.Decode(instances[r.Index]), r.Position) <= SameInstanceDistance)))
                {
                    found = r.Index;
                }
                else if (r.Type >= 0)
                {
                    float best = MatchDistance;
                    for (int i = 0; i < instances.Length; i++)
                    {
                        if (instances[i].TypeId != r.Type || skip[i] != 0)
                        {
                            continue;
                        }

                        float d = math.distance(quantizer.Decode(instances[i]), r.Position);
                        if (d <= best)
                        {
                            best = d;
                            found = i;
                        }
                    }
                }

                matched.Add(found);
                if (found >= 0)
                {
                    skip[found] = 1;
                }
            }
        }
    }
}

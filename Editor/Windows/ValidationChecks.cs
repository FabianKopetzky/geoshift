using System;
using System.Collections.Generic;
using System.IO;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Core;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using LowPolyWorldbuilder.Wind;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>How serious a validation issue is.</summary>
    public enum ValidationSeverity
    {
        /// <summary>Worth knowing.</summary>
        Info,

        /// <summary>Probably wrong or costly.</summary>
        Warning,

        /// <summary>Broken: the world will not work or bake as intended.</summary>
        Error,
    }

    /// <summary>One problem found by an <see cref="IValidationCheck"/> (T-41, UX-08).</summary>
    public sealed class ValidationIssue
    {
        /// <summary>Name of the check that found it.</summary>
        public string Check = "";

        /// <summary>Severity.</summary>
        public ValidationSeverity Severity = ValidationSeverity.Warning;

        /// <summary>What is wrong, in one sentence.</summary>
        public string Message = "";

        /// <summary>Where it is (focused on click), if anywhere.</summary>
        public Vector3? Position;

        /// <summary>Size of the area to frame when focusing.</summary>
        public float FocusSize = 10f;

        /// <summary>Object to select when focusing, if any.</summary>
        public Object Target;

        /// <summary>Label of the fix button, or null if there is no automatic fix.</summary>
        public string FixLabel;

        /// <summary>The fix; returns true if it changed something.</summary>
        public Func<bool> Fix;

        /// <summary>True if the issue has an automatic fix.</summary>
        public bool CanFix => Fix != null;
    }

    /// <summary>What a check can look at: the loaded world, its asset and the last bake report.</summary>
    public sealed class ValidationContext
    {
        /// <summary>The loaded world (may be null when only the asset is checked).</summary>
        public AuthoringContext World;

        /// <summary>The world asset.</summary>
        public WorldAsset Asset;

        /// <summary>The last bake report, or null if the world was not baked.</summary>
        public BakeReport Report;

        /// <summary>Foliage cell edge for hot-spot detection in metres.</summary>
        public float HotSpotCellSize = 16f;

        /// <summary>Most foliage instances allowed in one hot-spot cell.</summary>
        public int HotSpotLimit = 10000;

        /// <summary>Objects farther than this outside the world's tiles count as far outside (metres).</summary>
        public float OutsideMargin = 32f;

        /// <summary>Gap between an object's bottom and the ground below that counts as floating (metres).</summary>
        public float FloatTolerance = 0.3f;

        /// <summary>Placed objects in the open scenes.</summary>
        public WorldObject[] Objects = Array.Empty<WorldObject>();

        /// <summary>Foliage types used by the world (its type table).</summary>
        public List<FoliageType> FoliageTypes = new List<FoliageType>();
    }

    /// <summary>
    /// A pluggable world check (T-41, UX-08). Implementations with a public parameterless constructor are found by
    /// <see cref="WorldValidator"/> through the type cache, so projects can add their own.
    /// </summary>
    public interface IValidationCheck
    {
        /// <summary>Display name.</summary>
        string Name { get; }

        /// <summary>Adds the problems found to <paramref name="issues"/>.</summary>
        void Run(ValidationContext context, List<ValidationIssue> issues);
    }

    /// <summary>Placed objects whose prefab is missing, objects with missing scripts, and foliage types with empty variants.</summary>
    public sealed class MissingPrefabCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Missing prefabs";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            foreach (WorldObject obj in context.Objects)
            {
                GameObject go = obj.gameObject;
                if (PrefabUtility.IsPrefabAssetMissing(go) || PrefabUtility.GetPrefabInstanceStatus(go) == PrefabInstanceStatus.MissingAsset)
                {
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Error, Message = $"'{go.name}' is an instance of a prefab that no longer exists.",
                        Position = go.transform.position, Target = go,
                    });
                }

                int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
                if (missing > 0)
                {
                    GameObject target = go;
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Error, Message = $"'{go.name}' has {missing} missing script(s).", Position = go.transform.position,
                        Target = go, FixLabel = "Remove missing scripts",
                        Fix = () =>
                        {
                            Undo.RegisterCompleteObjectUndo(target, "Remove Missing Scripts");
                            return GameObjectUtility.RemoveMonoBehavioursWithMissingScript(target) > 0;
                        },
                    });
                }
            }

            foreach (FoliageType type in context.FoliageTypes)
            {
                if (type == null)
                {
                    continue;
                }

                int empty = type.Variants.FindAll(v => v == null || v.Prefab == null).Count;
                if (empty > 0)
                {
                    FoliageType t = type;
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = type.Variants.Count == empty ? ValidationSeverity.Error : ValidationSeverity.Warning,
                        Message = $"Foliage type '{type.name}' has {empty} variant(s) without a prefab.", Target = type,
                        FixLabel = type.Variants.Count > empty ? "Remove empty variants" : null,
                        Fix = type.Variants.Count > empty
                            ? () =>
                            {
                                Undo.RecordObject(t, "Remove Empty Variants");
                                t.Variants.RemoveAll(v => v == null || v.Prefab == null);
                                t.RefreshMeshes();
                                EditorUtility.SetDirty(t);
                                return true;
                            }
                            : (Func<bool>)null,
                    });
                }
            }

            if (context.World != null)
            {
                FoliageTypeTable table = context.World.Foliage.Types;
                var unknown = new HashSet<int>();
                foreach (int2 coord in context.World.Foliage.SortedTiles())
                {
                    FoliageTile tile = context.World.Foliage.GetTile(coord);
                    NativeArray<FoliageInstance> instances = tile.Instances;
                    for (int i = 0; i < instances.Length; i++)
                    {
                        int id = instances[i].TypeId;
                        if (table == null || table.TypeOf(id) == null)
                        {
                            unknown.Add(id);
                        }
                    }
                }

                foreach (int id in unknown)
                {
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Error,
                        Message = $"Foliage instances use type id {id}, whose foliage type asset is missing (GUID {table?.GuidOf(id) ?? "unknown"}).",
                    });
                }
            }
        }
    }

    /// <summary>Placed objects far outside the world's tiles.</summary>
    public sealed class OutsideWorldCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Objects outside the world";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            WorldAsset asset = context.Asset;
            if (asset == null || asset.Tiles.Count == 0)
            {
                return;
            }

            float tile = asset.TileWorldSize;
            foreach (WorldObject obj in context.Objects)
            {
                Vector3 p = obj.transform.position;
                float distance = DistanceOutside(asset, tile, p);
                if (distance > context.OutsideMargin)
                {
                    GameObject go = obj.gameObject;
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Warning, Message = $"'{go.name}' is {distance:0} m outside the world's tiles; it is never streamed in.",
                        Position = p, Target = go, FixLabel = "Delete",
                        Fix = () =>
                        {
                            Undo.DestroyObjectImmediate(go);
                            return true;
                        },
                    });
                }
            }
        }

        /// <summary>Horizontal distance from a point to the nearest tile of the world (0 inside).</summary>
        public static float DistanceOutside(WorldAsset asset, float tile, Vector3 p)
        {
            float best = float.MaxValue;
            foreach (Vector2Int t in asset.Tiles)
            {
                float dx = Mathf.Max(t.x * tile - p.x, 0f, p.x - (t.x + 1) * tile);
                float dz = Mathf.Max(t.y * tile - p.z, 0f, p.z - (t.y + 1) * tile);
                best = Mathf.Min(best, Mathf.Sqrt(dx * dx + dz * dz));
            }

            return best;
        }
    }

    /// <summary>Grounded objects that float above the terrain, and objects buried completely in it.</summary>
    public sealed class GroundingCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Floating or buried objects";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            if (context.World == null)
            {
                return;
            }

            using (var scope = new NativeScope("GroundingCheck"))
            using (var raycaster = new FieldRaycaster(scope))
            {
                var sampler = new FieldSampler(context.World.Field.Snapshot);
                foreach (WorldObject obj in context.Objects)
                {
                    if (!TryBounds(obj.gameObject, out Bounds bounds) ||
                        (context.Asset != null && OutsideWorldCheck.DistanceOutside(context.Asset, context.Asset.TileWorldSize, bounds.center) > 0f))
                    {
                        continue; // objects outside the tiles are reported by OutsideWorldCheck
                    }

                    GameObject go = obj.gameObject;
                    var top = new float3(bounds.center.x, bounds.max.y, bounds.center.z);
                    var bottom = new float3(bounds.center.x, bounds.min.y, bounds.center.z);
                    if (sampler.SampleWorld(top) < -0.05f)
                    {
                        issues.Add(Issue(context, go, bounds, ValidationSeverity.Error, $"'{go.name}' is buried: its top is {-sampler.SampleWorld(top):0.0} m inside the terrain.", raycaster));
                        continue;
                    }

                    if (!obj.Grounded || sampler.SampleWorld(bottom) <= 0f)
                    {
                        continue;
                    }

                    bool hit = raycaster.Raycast(context.World.Field, bottom + new float3(0f, 0.01f, 0f), new float3(0f, -1f, 0f), 1000f, context.World.Extent, out FieldHit below);
                    float gap = hit ? below.Distance : float.PositiveInfinity;
                    if (gap > context.FloatTolerance)
                    {
                        issues.Add(Issue(context, go, bounds, ValidationSeverity.Warning,
                            hit ? $"'{go.name}' floats {gap:0.0} m above the ground." : $"'{go.name}' has no ground below it.", raycaster));
                    }
                }
            }
        }

        private static ValidationIssue Issue(ValidationContext context, GameObject go, Bounds bounds, ValidationSeverity severity, string message, FieldRaycaster unused)
        {
            AuthoringContext world = context.World;
            return new ValidationIssue
            {
                Check = "Floating or buried objects", Severity = severity, Message = message, Position = bounds.center, FocusSize = Mathf.Max(4f, bounds.size.magnitude * 2f),
                Target = go, FixLabel = "Snap to ground", Fix = () => SnapToGround(world, go),
            };
        }

        /// <summary>Moves an object so its bounds rest on the topmost terrain surface below its centre (undoable).</summary>
        public static bool SnapToGround(AuthoringContext world, GameObject go)
        {
            if (go == null || !TryBounds(go, out Bounds bounds))
            {
                return false;
            }

            using (var scope = new NativeScope("SnapToGround"))
            using (var raycaster = new FieldRaycaster(scope))
            {
                float top = math.max(bounds.max.y, world.Field.WorldBounds.Max.y) + 10f;
                if (!raycaster.Raycast(world.Field, new float3(bounds.center.x, top, bounds.center.z), new float3(0f, -1f, 0f), top + 2000f, world.Extent, out FieldHit hit))
                {
                    return false;
                }

                Undo.RecordObject(go.transform, "Snap to Ground");
                go.transform.position += new Vector3(0f, hit.Position.y - bounds.min.y, 0f);
                return true;
            }
        }

        /// <summary>Combined renderer bounds of an object (colliders when it has no renderer).</summary>
        public static bool TryBounds(GameObject go, out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>())
            {
                if (any)
                {
                    bounds.Encapsulate(r.bounds);
                }
                else
                {
                    bounds = r.bounds;
                    any = true;
                }
            }

            if (!any)
            {
                foreach (Collider c in go.GetComponentsInChildren<Collider>())
                {
                    if (any)
                    {
                        bounds.Encapsulate(c.bounds);
                    }
                    else
                    {
                        bounds = c.bounds;
                        any = true;
                    }
                }
            }

            return any;
        }
    }

    /// <summary>Foliage cells holding more instances than the hot-spot limit.</summary>
    public sealed class FoliageHotSpotCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Foliage hot spots";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            if (context.World == null)
            {
                return;
            }

            FoliageGrid grid = context.World.Foliage;
            float cell = context.HotSpotCellSize;
            var counts = new Dictionary<int2, int>();
            foreach (int2 coord in grid.SortedTiles())
            {
                FoliageTile tile = grid.GetTile(coord);
                for (int i = 0; i < tile.Count; i++)
                {
                    var key = (int2)math.floor(tile.GetPosition(i).xz / cell);
                    counts.TryGetValue(key, out int n);
                    counts[key] = n + 1;
                }
            }

            foreach (KeyValuePair<int2, int> pair in counts)
            {
                if (pair.Value <= context.HotSpotLimit)
                {
                    continue;
                }

                int2 key = pair.Key;
                float3 center = new float3((key.x + 0.5f) * cell, 0f, (key.y + 0.5f) * cell);
                if (TileOperations.TrySurfaceHeight(context.World.Field, (int2)math.floor(center.xz / context.World.Field.VoxelSize), context.World.Field.WorldBounds.Max.y, 4096, out float h))
                {
                    center.y = h;
                }

                AuthoringContext world = context.World;
                int limit = context.HotSpotLimit;
                issues.Add(new ValidationIssue
                {
                    Check = Name, Severity = ValidationSeverity.Warning,
                    Message = $"{pair.Value:N0} foliage instances in one {cell:0} m cell around ({center.x:0}, {center.z:0}); the limit is {limit:N0}.",
                    Position = center, FocusSize = cell * 3f, FixLabel = $"Thin to {limit:N0}", Fix = () => Thin(world, key, cell, limit) > 0,
                });
            }
        }

        /// <summary>Removes random instances from a cell until it holds <paramref name="limit"/> (one undo step). Returns the number removed.</summary>
        public static int Thin(AuthoringContext world, int2 cellKey, float cell, int limit)
        {
            FoliageGrid grid = world.Foliage;
            float3 min = new float3(cellKey.x * cell, float.MinValue, cellKey.y * cell);
            float3 max = new float3((cellKey.x + 1) * cell, float.MaxValue, (cellKey.y + 1) * cell);
            var found = new List<FoliageRef>();
            grid.QueryBox(min, max, found);
            found.RemoveAll(r =>
            {
                float3 p = grid.GetPosition(r);
                return p.x >= max.x || p.z >= max.z; // half-open cells, as the check counts them
            });
            int remove = found.Count - limit;
            if (remove <= 0)
            {
                return 0;
            }

            // Keep a deterministic random subset: shuffle by hash, remove the first ones, highest index first per tile.
            found.Sort((a, b) => Hash.Hash32(new int3(a.Tile, a.Index), 0x7417u).CompareTo(Hash.Hash32(new int3(b.Tile, b.Index), 0x7417u)));
            List<FoliageRef> doomed = found.GetRange(0, remove);
            doomed.Sort((a, b) => a.Tile.x != b.Tile.x ? a.Tile.x.CompareTo(b.Tile.x) : a.Tile.y != b.Tile.y ? a.Tile.y.CompareTo(b.Tile.y) : b.Index.CompareTo(a.Index));
            FoliageUndoStack undo = FoliageUndoStack.Of(world);
            undo.BeginRecording();
            var touched = new HashSet<int2>();
            foreach (FoliageRef r in doomed)
            {
                if (touched.Add(r.Tile))
                {
                    undo.BeforeTileWrite(grid, r.Tile);
                }

                grid.Remove(r);
            }

            undo.EndRecording("Thin Foliage Hot Spot");
            return remove;
        }
    }

    /// <summary>Chunks over the triangle or instance budget, from the last bake report.</summary>
    public sealed class ChunkBudgetCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Chunk budgets";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            BakeReport report = context.Report;
            if (report == null)
            {
                issues.Add(new ValidationIssue { Check = Name, Severity = ValidationSeverity.Info, Message = "The world has not been baked yet; chunk budgets are checked after a bake." });
                return;
            }

            foreach (ChunkCost c in report.Chunks)
            {
                Vector3 center = report.ChunkCenter(c);
                if (c.Triangles > report.TriangleBudget)
                {
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Warning, Position = center, FocusSize = report.ChunkSize * 1.5f,
                        Message = $"Chunk ({c.X}, {c.Z}) has {c.Triangles:N0} terrain triangles (budget {report.TriangleBudget:N0}).",
                    });
                }

                if (c.Instances > report.InstanceBudget)
                {
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Warning, Position = center, FocusSize = report.ChunkSize * 1.5f,
                        Message = $"Chunk ({c.X}, {c.Z}) has {c.Instances:N0} instances (budget {report.InstanceBudget:N0}).",
                    });
                }
            }
        }
    }

    /// <summary>Foliage meshes that are not readable (needed to extract and bake them).</summary>
    public sealed class ReadableMeshCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Non-readable meshes";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            var seen = new HashSet<Mesh>();
            foreach (FoliageType type in context.FoliageTypes)
            {
                foreach (Mesh mesh in Meshes(type))
                {
                    if (mesh == null || mesh.isReadable || !seen.Add(mesh))
                    {
                        continue;
                    }

                    string path = AssetDatabase.GetAssetPath(mesh);
                    var importer = AssetImporter.GetAtPath(path) as ModelImporter;
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Warning, Target = mesh,
                        Message = $"Mesh '{mesh.name}' of foliage type '{type.name}' is not readable (Read/Write off); colliders and bakes cannot use it.",
                        FixLabel = importer != null ? "Enable Read/Write" : null,
                        Fix = importer != null
                            ? () =>
                            {
                                importer.isReadable = true;
                                importer.SaveAndReimport();
                                return true;
                            }
                            : (Func<bool>)null,
                    });
                }
            }
        }

        /// <summary>Every mesh of a foliage type's variants.</summary>
        public static IEnumerable<Mesh> Meshes(FoliageType type)
        {
            if (type == null)
            {
                yield break;
            }

            foreach (FoliageVariant variant in type.Variants)
            {
                if (variant?.Meshes == null)
                {
                    continue;
                }

                foreach (FoliageLod lod in variant.Meshes.Lods)
                {
                    foreach (FoliageMeshPart part in lod.Parts)
                    {
                        yield return part.Mesh;
                    }
                }
            }
        }

        /// <summary>Every material of a foliage type's variants.</summary>
        public static IEnumerable<Material> Materials(FoliageType type)
        {
            if (type == null)
            {
                yield break;
            }

            foreach (FoliageVariant variant in type.Variants)
            {
                if (variant?.Meshes == null)
                {
                    continue;
                }

                foreach (FoliageLod lod in variant.Meshes.Lods)
                {
                    foreach (FoliageMeshPart part in lod.Parts)
                    {
                        yield return part.Material;
                    }
                }
            }
        }
    }

    /// <summary>Foliage materials without GPU instancing, and Custom-wind materials whose shader does not use the LPW wind.</summary>
    public sealed class ShaderSupportCheck : IValidationCheck
    {
        /// <summary>Name of the converted foliage shader (instancing and wind built in).</summary>
        public const string FoliageShaderName = "LowPolyWorldbuilder/FoliageLit";

        /// <inheritdoc/>
        public string Name => "Shader support";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            var seen = new HashSet<Material>();
            foreach (FoliageType type in context.FoliageTypes)
            {
                if (type == null)
                {
                    continue;
                }

                foreach (Material material in ReadableMeshCheck.Materials(type))
                {
                    if (material == null || !seen.Add(material))
                    {
                        continue;
                    }

                    if (!material.enableInstancing && material.shader != null && material.shader.name != FoliageShaderName)
                    {
                        Material m = material;
                        issues.Add(new ValidationIssue
                        {
                            Check = Name, Severity = ValidationSeverity.Warning, Target = material,
                            Message = $"Material '{material.name}' (foliage type '{type.name}') has GPU instancing off.", FixLabel = "Enable instancing",
                            Fix = () =>
                            {
                                Undo.RecordObject(m, "Enable Instancing");
                                m.enableInstancing = true;
                                EditorUtility.SetDirty(m);
                                return true;
                            },
                        });
                    }

                    if (type.WindMode == WindMode.Custom && !SupportsWind(material.shader))
                    {
                        issues.Add(new ValidationIssue
                        {
                            Check = Name, Severity = ValidationSeverity.Warning, Target = material,
                            Message = $"Foliage type '{type.name}' uses Custom wind, but the shader of '{material.name}' does not include the LPW Wind subgraph or LPWWind.hlsl.",
                        });
                    }
                }
            }
        }

        /// <summary>True if a shader animates with the LPW wind (the foliage shader, or a shader that includes the wind code).</summary>
        public static bool SupportsWind(Shader shader)
        {
            if (shader == null)
            {
                return false;
            }

            if (shader.name == FoliageShaderName)
            {
                return true;
            }

            string path = AssetDatabase.GetAssetPath(shader);
            if (string.IsNullOrEmpty(path) || !File.Exists(Path.GetFullPath(path)))
            {
                return false;
            }

            string text = File.ReadAllText(Path.GetFullPath(path));
            string subgraph = AssetDatabase.AssetPathToGUID(PackagePaths.GetToolPath("Shaders/Include/LPW Wind.shadersubgraph") ?? "");
            return text.Contains("LPWWind.hlsl") || (!string.IsNullOrEmpty(subgraph) && text.Contains(subgraph));
        }
    }

    /// <summary>Errors in the world's settings and palette (the data schema).</summary>
    public sealed class SchemaCheck : IValidationCheck
    {
        /// <inheritdoc/>
        public string Name => "Schema";

        /// <inheritdoc/>
        public void Run(ValidationContext context, List<ValidationIssue> issues)
        {
            WorldAsset asset = context.Asset;
            if (asset == null)
            {
                return;
            }

            if (asset.Palette == null)
            {
                issues.Add(new ValidationIssue { Check = Name, Severity = ValidationSeverity.Error, Message = "The world has no material palette.", Target = asset });
            }
            else
            {
                foreach (string problem in asset.Palette.Validate())
                {
                    issues.Add(new ValidationIssue { Check = Name, Severity = ValidationSeverity.Warning, Message = "Palette: " + problem, Target = asset.Palette });
                }

                if (asset.BaseMaterial >= asset.Palette.Count)
                {
                    issues.Add(new ValidationIssue
                    {
                        Check = Name, Severity = ValidationSeverity.Error, Target = asset,
                        Message = $"The base material {asset.BaseMaterial} is not in the palette ({asset.Palette.Count} entries).",
                    });
                }
            }

            if (asset.Tiles.Count == 0)
            {
                issues.Add(new ValidationIssue { Check = Name, Severity = ValidationSeverity.Error, Message = "The world has no tiles.", Target = asset });
            }

            if (context.World != null)
            {
                foreach (WorldObject obj in context.Objects)
                {
                    if (string.IsNullOrEmpty(obj.Guid))
                    {
                        WorldObject o = obj;
                        issues.Add(new ValidationIssue
                        {
                            Check = Name, Severity = ValidationSeverity.Error, Message = $"'{obj.name}' has no object GUID.", Target = obj.gameObject,
                            Position = obj.transform.position, FixLabel = "Assign GUID",
                            Fix = () =>
                            {
                                Undo.RecordObject(o, "Assign GUID");
                                return o.EnsureGuid();
                            },
                        });
                    }
                }

                var guids = new Dictionary<string, WorldObject>();
                foreach (WorldObject obj in context.Objects)
                {
                    if (string.IsNullOrEmpty(obj.Guid))
                    {
                        continue;
                    }

                    if (guids.TryGetValue(obj.Guid, out WorldObject first))
                    {
                        WorldObject o = obj;
                        issues.Add(new ValidationIssue
                        {
                            Check = Name, Severity = ValidationSeverity.Error, Message = $"'{obj.name}' shares its object GUID with '{first.name}'.", Target = obj.gameObject,
                            Position = obj.transform.position, FixLabel = "New GUID",
                            Fix = () =>
                            {
                                Undo.RecordObject(o, "New GUID");
                                o.RegenerateGuid();
                                return true;
                            },
                        });
                    }
                    else
                    {
                        guids.Add(obj.Guid, obj);
                    }
                }
            }
        }
    }
}

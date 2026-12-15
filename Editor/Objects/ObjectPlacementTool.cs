using System.Collections.Generic;
using LowPolyWorldbuilder.Core;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Objects;
using LowPolyWorldbuilder.Terrain.Fields;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.Rendering;

namespace LowPolyWorldbuilder.Editor.Objects
{
    /// <summary>
    /// The Object Placement tool (T-31, PO-01, PO-04): in Click mode a ghost of the next object follows the mouse over the
    /// terrain and placed objects and a click places it; in Brush mode a stroke scatters objects with the palette's
    /// density and spacing. Prefabs, weights and random rotation and scale come from the palette overlay
    /// (<see cref="ObjectPaletteOverlay"/>). Every click or stroke is one undo step, including the foliage it clears.
    /// </summary>
    public sealed class ObjectPlacementTool : WorldTool
    {
        private readonly List<GameObject> _placed = new List<GameObject>();
        private readonly List<(Mesh mesh, int subMesh, Material material, Matrix4x4 local)> _ghost = new List<(Mesh, int, Material, Matrix4x4)>();
        private FieldRaycaster _raycaster;
        private GameObject _ghostPrefab;
        private bool _hasGhost;
        private PlacementHit _ghostHit;
        private int _undoGroup;

        private static ObjectPlacementSettings Settings => ObjectPlacementSettings.instance;

        /// <inheritdoc/>
        protected override bool UsesDabs => true;

        /// <summary>Selects the tool.</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Objects/Place Objects", false, 210)]
        public static void Select() => ToolManager.SetActiveTool<ObjectPlacementTool>();

        /// <summary>Snap to ground for the selected objects (PO-03).</summary>
        [MenuItem("Tools/Low Poly Worldbuilder/Objects/Snap Selection to Ground %#g", false, 211)]
        public static void SnapSelection()
        {
            AuthoringContext context = FindContext();
            if (context == null)
            {
                return;
            }

            int moved = ObjectPlacement.SnapToGround(context, GroundingService.Of(context).Raycaster, Selection.gameObjects);
            Undo.SetCurrentGroupName(ObjectPlacement.SnapUndoName);
            SceneView.lastActiveSceneView?.ShowNotification(new GUIContent(moved + " object(s) snapped to the ground."), 1.0);
        }

        [MenuItem("Tools/Low Poly Worldbuilder/Objects/Snap Selection to Ground %#g", true)]
        private static bool CanSnapSelection() => Selection.gameObjects.Length > 0 && FindContext() != null;

        /// <inheritdoc/>
        protected override void ToolGUI(AuthoringContext context, SceneView view, Event e)
        {
            _raycaster ??= new FieldRaycaster(Scope);
            ObjectPlacementSettings settings = Settings;
            GameObject next = settings.PickPrefab(new Rng(settings.Seed, 0x9E1Bu).NextFloat());
            if (settings.Mode != ObjectPlacementMode.Click || next == null || e.alt)
            {
                _hasGhost = false;
                return;
            }

            if (e.type == EventType.MouseMove || e.type == EventType.MouseDrag || e.type == EventType.Layout)
            {
                Ray ray = HandleUtility.GUIPointToWorldRay(e.mousePosition);
                _hasGhost = ObjectPlacement.Surface(context, _raycaster, ray, settings.OnObjects, null, out _ghostHit) &&
                            ObjectPlacement.Snap(context, _raycaster, settings.Snap, settings.GridSize, settings.OnObjects, ref _ghostHit);
                if (e.type == EventType.MouseMove)
                {
                    view.Repaint();
                }
            }

            if (e.type == EventType.Repaint && _hasGhost)
            {
                DrawGhost(view.camera, next, settings);
            }

            if (e.type == EventType.MouseDown && e.button == 0 && _hasGhost)
            {
                uint seed = settings.Seed++;
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                GameObject go = ObjectPlacement.Place(context, _raycaster, FindWorld(), next, _ghostHit, settings.ActiveVariation, seed, settings.Grounded,
                    settings.ClearFoliageUnder, settings.ScaleMultiplier);
                if (go != null)
                {
                    Physics.SyncTransforms();
                    ObjectPlacement.ClearFoliageUnder(context, new[] { go });
                    Undo.CollapseUndoOperations(group);
                    Undo.SetCurrentGroupName(ObjectPlacement.UndoName);
                    Selection.activeGameObject = go;
                }

                settings.Save();
                e.Use();
            }
        }

        /// <inheritdoc/>
        protected override void ShiftScroll(AuthoringContext context, float steps)
        {
            ObjectPlacementSettings settings = Settings;
            if (settings.Mode != ObjectPlacementMode.Click)
            {
                base.ShiftScroll(context, steps); // Brush mode: the brush size
                return;
            }

            // Click mode: scale the next object (T-42).
            settings.ScaleMultiplier = Mathf.Clamp(settings.ScaleMultiplier * Mathf.Pow(1.1f, steps), 0.05f, 20f);
            settings.Save();
            SceneView.lastActiveSceneView?.ShowNotification(new GUIContent($"Object scale × {settings.ScaleMultiplier:0.00}"), 0.6);
        }

        /// <inheritdoc/>
        protected override void StrokeBegin(AuthoringContext context)
        {
            _raycaster ??= new FieldRaycaster(Scope);
            _placed.Clear();
            Undo.IncrementCurrentGroup();
            _undoGroup = Undo.GetCurrentGroup();
            if (Settings.PickPrefab(0.5f) == null)
            {
                SceneView.lastActiveSceneView?.ShowNotification(new GUIContent("Choose an Object Set or a prefab in the Objects palette."), 1.5);
            }
        }

        /// <inheritdoc/>
        protected override void Dab(AuthoringContext context, in BrushShape shape, in BrushDab dab, float strength)
        {
            if (Settings.Mode != ObjectPlacementMode.Brush || strength <= 0f)
            {
                return;
            }

            uint dabSeed = Hash.Hash32(new int4((int)Settings.Seed, dab.Index, 0x0B1, 0), 0x2545F491u);
            ObjectPlacement.ScatterDab(context, _raycaster, FindWorld(), Settings, dab.Position, shape.Extents.x, strength, dabSeed, _placed);
        }

        /// <inheritdoc/>
        protected override void StrokeEnd(AuthoringContext context)
        {
            if (_placed.Count > 0)
            {
                ObjectPlacement.ClearFoliageUnder(context, _placed);
                Undo.CollapseUndoOperations(_undoGroup);
                Undo.SetCurrentGroupName(ObjectPlacement.UndoName);
                Settings.Save();
            }

            _placed.Clear();
        }

        /// <inheritdoc/>
        protected override void OnDisable()
        {
            _raycaster?.Dispose();
            _raycaster = null;
            base.OnDisable();
        }

        private static WorldAuthoring FindWorld() => Object.FindAnyObjectByType<WorldAuthoring>();

        private void DrawGhost(Camera camera, GameObject prefab, ObjectPlacementSettings settings)
        {
            if (_ghostPrefab != prefab)
            {
                _ghostPrefab = prefab;
                _ghost.Clear();
                Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
                foreach (MeshRenderer r in prefab.GetComponentsInChildren<MeshRenderer>())
                {
                    var f = r.GetComponent<MeshFilter>();
                    if (f == null || f.sharedMesh == null)
                    {
                        continue;
                    }

                    Material[] materials = r.sharedMaterials;
                    for (int s = 0; s < f.sharedMesh.subMeshCount; s++)
                    {
                        _ghost.Add((f.sharedMesh, s, materials.Length > 0 ? materials[math.min(s, materials.Length - 1)] : null, toRoot * r.transform.localToWorldMatrix));
                    }
                }
            }

            VariedTransform v = settings.ActiveVariation.Evaluate(settings.Seed, _ghostHit.Normal);
            Matrix4x4 root = Matrix4x4.TRS(_ghostHit.Point + (Vector3)v.Offset, v.Rotation, v.Scale * settings.ScaleMultiplier);
            foreach ((Mesh mesh, int subMesh, Material material, Matrix4x4 local) in _ghost)
            {
                if (material != null)
                {
                    Graphics.RenderMesh(new RenderParams(material) { camera = camera, shadowCastingMode = ShadowCastingMode.Off }, mesh, subMesh, root * local);
                }
            }

            Handles.color = new Color(0.3f, 0.8f, 1f, 0.9f);
            Handles.DrawWireDisc(_ghostHit.Point, _ghostHit.Normal, 0.5f * HandleUtility.GetHandleSize(_ghostHit.Point));
        }
    }
}

using System;
using LowPolyWorldbuilder.Editor.Brushes;
using LowPolyWorldbuilder.Terrain.Fields.Ops;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Tools
{
    /// <summary>The sections of the advanced terraform tools (T-38).</summary>
    public sealed partial class BrushSettingsOverlay
    {
        private static TerraformSettings Terraform => BrushSession.instance.Terraform;

        private void AddTerraformSections(VisualElement root)
        {
            root.Add(AddToolSection(typeof(TerraceTool), CreateTerraceSection()));
            root.Add(AddToolSection(typeof(ErodeTool), CreateErodeSection()));
            root.Add(AddToolSection(typeof(NaturalizeTool), CreateNaturalizeSection()));
            root.Add(AddToolSection(typeof(RoughenTool), CreateRoughenSection()));
            root.Add(AddToolSection(typeof(RampTool), CreateRampSection()));
            root.Add(AddToolSection(typeof(StampTool), CreateStampSection()));
        }

        private static EnumField TerraformEnum<T>(VisualElement section, string label, T value, string tooltip, Action<T> set) where T : Enum
        {
            var field = new EnumField(label, value) { tooltip = tooltip };
            field.RegisterValueChangedCallback(e => Apply(_ => set((T)e.newValue)));
            section.Add(field);
            return field;
        }

        private static IntegerField TerraformInt(VisualElement section, string label, int value, string tooltip, Action<int> set)
        {
            var field = new IntegerField(label) { value = value, tooltip = tooltip };
            field.RegisterValueChangedCallback(e => Apply(_ => set(e.newValue)));
            section.Add(field);
            return field;
        }

        private static Label TerraformStatus(VisualElement section, Func<string> status)
        {
            Label label = Hint("");
            section.Add(label);
            label.schedule.Execute(() => label.text = status() ?? string.Empty).Every(200);
            return label;
        }

        private static Button CommitButton(string text, Action action) => new Button(action) { text = text, style = { flexGrow = 1 } };

        private VisualElement CreateTerraceSection()
        {
            VisualElement section = Section("Terrace");
            CaveSlider(section, "Interval (m)", 0.5f, 10f, Terraform.TerraceInterval, "Height between two shelves.", v => Terraform.TerraceInterval = v);
            CaveSlider(section, "Shelf offset (m)", 0f, 10f, Terraform.TerraceOffset, "World height of a shelf is offset + k · interval.", v => Terraform.TerraceOffset = v);
            CaveSlider(section, "Risers", 0.02f, 1f, Terraform.TerraceSlope, "Share of each interval taken by the riser: small gives flat shelves with steep steps, 1 gentle waves.", v => Terraform.TerraceSlope = v);
            section.Add(Hint("Paint over a slope. Shift smooths instead."));
            return section;
        }

        private VisualElement CreateErodeSection()
        {
            VisualElement section = Section("Erode");
            TerraformEnum(section, "Type", Terraform.ErodeMode, "Thermal: steep slopes slump to the talus angle. Hydraulic: slope-weighted smoothing that rounds ridges and fills hollows.", v => Terraform.ErodeMode = v);
            CaveSlider(section, "Talus angle (°)", 10f, 80f, Terraform.ErodeTalus, "Slopes steeper than this slump (thermal).", v => Terraform.ErodeTalus = v);
            var region = new Toggle("Region") { value = Terraform.ErodeRegion, tooltip = "A click erodes a whole disc for many iterations, with progress and cancel. Off: every dab is one iteration." };
            region.RegisterValueChangedCallback(e => Apply(_ => Terraform.ErodeRegion = e.newValue));
            section.Add(region);
            CaveSlider(section, "Region radius (m)", 2f, 120f, Terraform.ErodeRegionRadius, "Radius of the eroded disc.", v => Terraform.ErodeRegionRadius = v);
            TerraformInt(section, "Iterations", Terraform.ErodeIterations, "Iterations of a region run.", v => Terraform.ErodeIterations = v);
            var cancel = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            cancel.Add(CommitButton("Cancel run (Esc)", () => ActiveTool<ErodeTool>()?.CancelRun()));
            section.Add(cancel);
            TerraformStatus(section, () => ActiveTool<ErodeTool>()?.Status);
            return section;
        }

        private VisualElement CreateNaturalizeSection()
        {
            VisualElement section = Section("Naturalize");
            CaveSlider(section, "Detail size (m)", 0.5f, 32f, Terraform.NaturalizeScale, "Wavelength of the fractal detail.", v => Terraform.NaturalizeScale = v);
            CaveSlider(section, "Amplitude (voxels)", 0f, RoughenOp.NaturalizeMaxVoxels, Terraform.NaturalizeAmplitude, "At most half a voxel per application.", v => Terraform.NaturalizeAmplitude = v);
            TerraformInt(section, "Seed", Terraform.NaturalizeSeed, "Noise seed.", v => Terraform.NaturalizeSeed = v);
            section.Add(Hint("Paint over smooth sculpts to break up the blobs. Overlapping dabs add up."));
            return section;
        }

        private VisualElement CreateRoughenSection()
        {
            VisualElement section = Section("Roughen");
            TerraformEnum(section, "Noise", Terraform.RoughenKind, "Perlin: rolling bumps. Ridged: sharp crests. Voronoi: rounded cells.", v => Terraform.RoughenKind = v);
            TerraformEnum(section, "Direction", Terraform.RoughenDirection, "Raise adds bumps, lower adds pits, both goes around the surface. Ctrl swaps raise and lower.", v => Terraform.RoughenDirection = v);
            CaveSlider(section, "Scale (m)", 0.5f, 64f, Terraform.RoughenScale, "Wavelength of the noise.", v => Terraform.RoughenScale = v);
            CaveSlider(section, "Amplitude (m)", 0f, 4f, Terraform.RoughenAmplitude, "Displacement of one application (at most 1.5 voxels); overlapping dabs add up.", v => Terraform.RoughenAmplitude = v);
            TerraformInt(section, "Seed", Terraform.RoughenSeed, "Noise seed.", v => Terraform.RoughenSeed = v);
            return section;
        }

        private VisualElement CreateRampSection()
        {
            VisualElement section = Section("Path / Ramp");
            CaveSlider(section, "Half width (m)", 0.5f, 40f, Terraform.RampWidth, "Half width of the bed at new nodes; drag a node's radius handle to change one node.", v => Terraform.RampWidth = v);
            CaveSlider(section, "Embankment (°)", 10f, 80f, Terraform.RampSlope, "Slope of the banks beside the bed.", v => Terraform.RampSlope = v);
            CaveSlider(section, "Reach (m)", 2f, 80f, Terraform.RampReach, "How far the banks reach beyond the bed's edge.", v => Terraform.RampReach = v);
            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            buttons.Add(CommitButton("Commit (Enter)", () => ActiveTool<RampTool>()?.Commit(WorldTool.FindContext())));
            buttons.Add(CommitButton("Cancel (Esc)", () => ActiveTool<RampTool>()?.Cancel()));
            section.Add(buttons);
            section.Add(Hint("Click to add nodes; the node's height is the road height there. Drag nodes up or down to change the grade."));
            TerraformStatus(section, () => ActiveTool<RampTool>()?.Status);
            return section;
        }

        private VisualElement CreateStampSection()
        {
            VisualElement section = Section("Stamp");
            TerraformEnum(section, "Shape", Terraform.StampShape, "Primitive to stamp.", v => Terraform.StampShape = v);
            TerraformEnum(section, "Mode", Terraform.StampMode, "Add, subtract, or the smooth versions that blend over the blend width.", v => Terraform.StampMode = v);
            var size = new Vector3Field("Size (m)") { value = Terraform.StampSize, tooltip = "Radii or half extents (capsule and cone: x radius, y half length)." };
            size.RegisterValueChangedCallback(e => Apply(_ => Terraform.StampSize = e.newValue));
            section.Add(size);
            CaveSlider(section, "Blend (m)", 0f, 16f, Terraform.StampSmooth, "Blend width of the smooth modes.", v => Terraform.StampSmooth = v);
            var handles = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            handles.Add(CommitButton("Move (W)", () => SetStampHandle(StampTool.HandleMode.Move)));
            handles.Add(CommitButton("Rotate (E)", () => SetStampHandle(StampTool.HandleMode.Rotate)));
            handles.Add(CommitButton("Scale (R)", () => SetStampHandle(StampTool.HandleMode.Scale)));
            section.Add(handles);
            var buttons = new VisualElement { style = { flexDirection = FlexDirection.Row } };
            buttons.Add(CommitButton("Commit (Enter)", () => ActiveTool<StampTool>()?.Commit(WorldTool.FindContext())));
            buttons.Add(CommitButton("Cancel (Esc)", () => ActiveTool<StampTool>()?.Cancel()));
            section.Add(buttons);
            TerraformStatus(section, () => ActiveTool<StampTool>()?.Status);
            return section;
        }

        private static void SetStampHandle(StampTool.HandleMode mode)
        {
            StampTool tool = ActiveTool<StampTool>();
            if (tool != null)
            {
                tool.Handle = mode;
                UnityEditor.SceneView.RepaintAll();
            }
        }

        private static T ActiveTool<T>() where T : EditorTool
        {
            if (ToolManager.activeToolType != typeof(T))
            {
                return null;
            }

            T[] tools = Resources.FindObjectsOfTypeAll<T>();
            return tools.Length > 0 ? tools[0] : null;
        }
    }
}

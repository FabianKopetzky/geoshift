using System;
using System.Collections.Generic;
using LowPolyWorldbuilder.Editor.Baking;
using LowPolyWorldbuilder.Editor.Tools;
using LowPolyWorldbuilder.Foliage;
using LowPolyWorldbuilder.Objects;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace LowPolyWorldbuilder.Editor.Windows
{
    /// <summary>
    /// World validator (T-41, UX-08): runs every <see cref="IValidationCheck"/> (built-in and project ones, found through the
    /// type cache) over the loaded world and lists the issues. Clicking an issue frames it in the Scene view and selects
    /// its object; <i>Fix</i> applies the automatic fix where one exists (undoable). Menu: Tools > Geoshift >
    /// Validate World, and the World window's Overview tab.
    /// </summary>
    public sealed class WorldValidator : EditorWindow
    {
        /// <summary>Opens the window and runs the checks.</summary>
        [MenuItem("Tools/Geoshift/Validate World", false, 22)]
        public static void Open()
        {
            var window = GetWindow<WorldValidator>("Validate World");
            window.minSize = new Vector2(420f, 240f);
        }

        /// <summary>Instances of every check, built-in ones first.</summary>
        public static List<IValidationCheck> CreateChecks()
        {
            var checks = new List<IValidationCheck>
            {
                new MissingPrefabCheck(), new OutsideWorldCheck(), new GroundingCheck(), new FoliageHotSpotCheck(), new ChunkBudgetCheck(),
                new ReadableMeshCheck(), new ShaderSupportCheck(), new SchemaCheck(),
            };
            var builtIn = new HashSet<Type>();
            foreach (IValidationCheck c in checks)
            {
                builtIn.Add(c.GetType());
            }

            foreach (Type type in TypeCache.GetTypesDerivedFrom<IValidationCheck>())
            {
                if (type.IsAbstract || builtIn.Contains(type) || type.GetConstructor(Type.EmptyTypes) == null)
                {
                    continue;
                }

                checks.Add((IValidationCheck)Activator.CreateInstance(type));
            }

            return checks;
        }

        /// <summary>Builds the context of a loaded world (objects, foliage types, last bake report).</summary>
        public static ValidationContext CreateContext(AuthoringContext world, WorldAsset asset = null)
        {
            asset ??= world?.Asset;
            world?.EnsureFieldLoaded(); // the checks read the whole field (lazy loading, T-43)
            var context = new ValidationContext
            {
                World = world,
                Asset = asset,
                Report = asset != null ? BakeReport.Load(BakeReport.PathOf(asset)) : null,
                Objects = UnityEngine.Object.FindObjectsByType<WorldObject>(FindObjectsInactive.Exclude),
            };
            FoliageTypeTable table = world?.Foliage.Types;
            if (table != null)
            {
                for (int i = 0; i < table.Count; i++)
                {
                    FoliageType type = table.TypeOf(i);
                    if (type != null && !context.FoliageTypes.Contains(type))
                    {
                        context.FoliageTypes.Add(type);
                    }
                }
            }

            return context;
        }

        /// <summary>Runs checks and returns the issues, errors first. A check that throws becomes an error issue.</summary>
        public static List<ValidationIssue> Run(ValidationContext context, IEnumerable<IValidationCheck> checks = null)
        {
            var issues = new List<ValidationIssue>();
            foreach (IValidationCheck check in checks ?? CreateChecks())
            {
                try
                {
                    check.Run(context, issues);
                }
                catch (Exception e)
                {
                    issues.Add(new ValidationIssue { Check = check.Name, Severity = ValidationSeverity.Error, Message = $"The check failed: {e.Message}" });
                    Debug.LogException(e);
                }
            }

            var order = new Dictionary<ValidationIssue, int>();
            for (int i = 0; i < issues.Count; i++)
            {
                order[issues[i]] = i;
            }

            issues.Sort((a, b) => a.Severity != b.Severity ? b.Severity.CompareTo(a.Severity) : order[a].CompareTo(order[b]));
            return issues;
        }

        /// <summary>Frames an issue in the last active Scene view and selects its object.</summary>
        public static void Focus(ValidationIssue issue)
        {
            if (issue.Target != null)
            {
                Selection.activeObject = issue.Target;
                EditorGUIUtility.PingObject(issue.Target);
            }

            SceneView view = SceneView.lastActiveSceneView;
            if (view != null && issue.Position.HasValue)
            {
                view.Frame(new Bounds(issue.Position.Value, Vector3.one * issue.FocusSize), false);
            }
        }

        private void CreateGUI()
        {
            rootVisualElement.Add(new ValidatorPanel());
        }
    }

    /// <summary>The validator's UI: run button, severity counts and the issue list. Hosted by <see cref="WorldValidator"/> and the World window.</summary>
    public sealed class ValidatorPanel : VisualElement
    {
        private readonly ScrollView _list = new ScrollView();
        private readonly Label _summary = new Label();
        private readonly Button _fixAll;
        private List<ValidationIssue> _issues = new List<ValidationIssue>();

        /// <summary>Creates the panel.</summary>
        public ValidatorPanel()
        {
            style.flexGrow = 1f;
            var bar = new VisualElement();
            bar.style.flexDirection = FlexDirection.Row;
            bar.style.alignItems = Align.Center;
            bar.style.marginBottom = 4;
            var run = new Button(RunChecks) { text = "Run checks", tooltip = "Checks the loaded world for missing prefabs, misplaced objects, hot spots, budgets, meshes, shaders and schema errors." };
            run.style.height = 24;
            bar.Add(run);
            _fixAll = new Button(FixAll) { text = "Fix all", tooltip = "Applies every available automatic fix (each one undoable)." };
            _fixAll.style.height = 24;
            bar.Add(_fixAll);
            _summary.style.marginLeft = 8;
            _summary.style.opacity = 0.8f;
            bar.Add(_summary);
            Add(bar);
            _list.style.flexGrow = 1f;
            Add(_list);
            Show();
        }

        /// <summary>The issues of the last run.</summary>
        public IReadOnlyList<ValidationIssue> Issues => _issues;

        /// <summary>Runs every check on the loaded world.</summary>
        public void RunChecks()
        {
            AuthoringContext world = WorldTool.FindContext();
            WorldAuthoring authoring = UnityEngine.Object.FindAnyObjectByType<WorldAuthoring>();
            if (world == null && (authoring == null || authoring.Asset == null))
            {
                _issues = new List<ValidationIssue> { new ValidationIssue { Severity = ValidationSeverity.Info, Message = "No world in the open scenes." } };
            }
            else
            {
                _issues = WorldValidator.Run(WorldValidator.CreateContext(world, authoring != null ? authoring.Asset : null));
            }

            Show();
        }

        private void FixAll()
        {
            int fixedCount = 0;
            foreach (ValidationIssue issue in _issues)
            {
                if (issue.CanFix && issue.Fix())
                {
                    fixedCount++;
                }
            }

            RunChecks();
            _summary.text = $"Fixed {fixedCount}. " + _summary.text;
        }

        private void Show()
        {
            _list.Clear();
            int errors = 0, warnings = 0, fixable = 0;
            foreach (ValidationIssue issue in _issues)
            {
                errors += issue.Severity == ValidationSeverity.Error ? 1 : 0;
                warnings += issue.Severity == ValidationSeverity.Warning ? 1 : 0;
                fixable += issue.CanFix ? 1 : 0;
                _list.Add(Row(issue));
            }

            _fixAll.SetEnabled(fixable > 0);
            _summary.text = _issues.Count == 0 ? "Press Run checks." : $"{errors} errors, {warnings} warnings, {fixable} fixable";
            if (_issues.Count > 0 && errors + warnings == 0)
            {
                _summary.text = "No problems found.";
            }
        }

        private VisualElement Row(ValidationIssue issue)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.paddingTop = 3;
            row.style.paddingBottom = 3;
            row.style.paddingLeft = 4;
            row.style.borderBottomWidth = 1;
            row.style.borderBottomColor = new Color(0f, 0f, 0f, 0.2f);
            string iconName = issue.Severity == ValidationSeverity.Error ? "console.erroricon.sml" : issue.Severity == ValidationSeverity.Warning ? "console.warnicon.sml" : "console.infoicon.sml";
            var icon = new Image { image = EditorGUIUtility.IconContent(iconName).image };
            icon.style.width = 16;
            icon.style.height = 16;
            icon.style.flexShrink = 0;
            row.Add(icon);

            var text = new VisualElement();
            text.style.flexGrow = 1f;
            text.style.flexShrink = 1f;
            text.style.marginLeft = 6;
            var message = new Label(issue.Message);
            message.style.whiteSpace = WhiteSpace.Normal;
            text.Add(message);
            if (!string.IsNullOrEmpty(issue.Check))
            {
                var check = new Label(issue.Check);
                check.style.fontSize = 10;
                check.style.opacity = 0.6f;
                text.Add(check);
            }

            row.Add(text);
            if (issue.Position.HasValue || issue.Target != null)
            {
                row.tooltip = "Click to show it in the Scene view.";
                row.RegisterCallback<ClickEvent>(_ => WorldValidator.Focus(issue));
            }

            if (issue.CanFix)
            {
                var fix = new Button(() =>
                {
                    if (issue.Fix())
                    {
                        RunChecks();
                    }
                }) { text = issue.FixLabel ?? "Fix" };
                fix.style.flexShrink = 0;
                row.Add(fix);
            }

            return row;
        }
    }
}

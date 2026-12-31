using System;
using Ceres.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Illusion.Cloth.Playground
{
    [UIToolkitView("play-")]
    sealed partial class PlaygroundPanel : IDisposable
    {
        [UIToolkitQuery] VisualElement panel;
        [UIToolkitQuery] VisualElement scenes;
        [UIToolkitQuery] VisualElement character;
        [UIToolkitQuery] VisualElement motions;
        [UIToolkitQuery] Toggle simulate;
        [UIToolkitQuery] VisualElement leg;
        [UIToolkitQuery] Toggle animateLeg;
        [UIToolkitQuery] Slider legAngle;
        [UIToolkitQuery] VisualElement ball;
        [UIToolkitQuery] Toggle moveSphere;
        [UIToolkitQuery] VisualElement fabric;
        [UIToolkitQuery] VisualElement fabrics;
        [UIToolkitQuery] Slider bend;
        [UIToolkitQuery] Slider wind;
        [UIToolkitQuery] Button paint;
        [UIToolkitQuery] Button release;
        [UIToolkitQuery] VisualElement schedules;
        [UIToolkitQuery] Toggle reduce;
        [UIToolkitQuery] Toggle separate;
        [UIToolkitQuery] Toggle reference;
        [UIToolkitQuery] Label stats;
        [UIToolkitQuery] Button pause;
        [UIToolkitQuery] Button step;
        [UIToolkitQuery] Button reset;
        [UIToolkitQuery] Label hint;

        static readonly string[] Scenes = { "Character", "Sphere", "Flag", "Fold", "Hang", "Leg lift" };
        static readonly string[] Schedules = { "Real-time", "Small steps", "Reference" };

        readonly UIToolkitBindingScope scope = new();
        readonly VisualElement root;
        readonly ClothPlaygroundController playground;
        readonly IVisualElementScheduledItem bendCommit;

        public PlaygroundPanel(VisualElement root, ClothPlaygroundController playground)
        {
            this.root = root;
            this.playground = playground;
            BindGeneratedElements(root);
            for (var wrapper = panel.parent; wrapper != null; wrapper = wrapper.parent) wrapper.pickingMode = PickingMode.Ignore;

            AddTabs(scenes, Scenes, i => playground.LoadPreset((PlaygroundPresetId)i));
            AddTabs(motions, Array.ConvertAll(playground.motions, clip => clip.name), i => playground.Motion = i);
            AddTabs(fabrics, Array.ConvertAll(ClothPlaygroundController.Fabrics, fabric => fabric.Name), playground.SetFabric);
            AddTabs(schedules, Schedules, i => playground.Schedule = i);
            // Every bend change fits the cloth again, so wait for the drag to settle.
            bendCommit = bend.schedule.Execute(() => playground.Bend = bend.value);
            bendCommit.Pause();
            scope.ValueChanged<float, Slider>(bend, _ => bendCommit.ExecuteLater(200));
            scope.ValueChanged<float, Slider>(wind, e => playground.Wind = e.newValue);
            scope.ValueChanged<float, Slider>(legAngle, e => playground.LegAngle = e.newValue);
            scope.ValueChanged<bool, Toggle>(animateLeg, e => playground.AnimateLeg = e.newValue);
            scope.ValueChanged<bool, Toggle>(moveSphere, e => playground.MoveSphere = e.newValue);
            scope.ValueChanged<bool, Toggle>(simulate, e => playground.ShowCloth = e.newValue);
            scope.ValueChanged<bool, Toggle>(reduce, e => playground.Reduce = e.newValue);
            scope.ValueChanged<bool, Toggle>(separate, e => playground.Separate = e.newValue);
            scope.ValueChanged<bool, Toggle>(reference, e => playground.ShowReference = e.newValue);
            scope.Click(paint, playground.OpenPainter);
            scope.Click(release, playground.ReleasePins);
            scope.Click(pause, () => playground.Paused = !playground.Paused);
            scope.Click(step, playground.Step);
            scope.Click(reset, playground.ResetScene);
        }

        void AddTabs(VisualElement row, string[] names, Action<int> select)
        {
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var tab = new Button { text = names[i] };
                foreach (var name in new[] { "ceres-button", "ceres-button--ghost", "play-tab" }) tab.AddToClassList(name);
                scope.Click(tab, () => select(index));
                row.Add(tab);
            }
        }

        static void Select(VisualElement row, int index)
        {
            for (int i = 0; i < row.childCount; i++) row[i].EnableInClassList("play-selected", i == index);
        }

        static void Show(VisualElement element, bool visible) =>
            element.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;

        public void Toggle()
        {
            bool visible = panel.style.display.value == DisplayStyle.None;
            Show(panel, visible);
            Show(hint, visible);
        }

        public bool Contains(Vector2 pointer) =>
            root.panel.Pick(RuntimePanelUtils.ScreenToPanel(root.panel, pointer)) != null;

        public void Refresh()
        {
            Select(scenes, (int)playground.Scene);
            Select(motions, playground.Motion);
            Select(fabrics, playground.Fabric);
            Select(schedules, playground.Schedule);
            Show(character, playground.Scene == PlaygroundPresetId.Character);
            Show(leg, playground.Scene == PlaygroundPresetId.LegLift);
            Show(ball, playground.Scene == PlaygroundPresetId.Sphere);
            Show(reference, playground.HasReference);
            bend.SetValueWithoutNotify(playground.Bend);
            wind.SetValueWithoutNotify(playground.Wind);
            animateLeg.SetValueWithoutNotify(playground.AnimateLeg);
            moveSphere.SetValueWithoutNotify(playground.MoveSphere);
            simulate.SetValueWithoutNotify(playground.ShowCloth);
            reference.SetValueWithoutNotify(playground.ShowReference);
            pause.text = playground.Paused ? "Resume" : "Pause";
            release.SetEnabled(playground.PinCount > 0);
            // The painter owns the profile until it closes.
            fabric.SetEnabled(!playground.Painting);
            paint.SetEnabled(!playground.Painting);
        }

        public void UpdateReadings()
        {
            legAngle.SetValueWithoutNotify(playground.LegAngle);
            stats.text = playground.Statistics;
        }

        public void Dispose()
        {
            bendCommit.Pause();
            scope.Dispose();
        }
    }
}

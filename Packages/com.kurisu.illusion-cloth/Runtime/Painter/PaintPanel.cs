using System;
using System.IO;
using Ceres.Localization;
using Ceres.UIElements;
using R3;
using UnityEngine;
using UnityEngine.UIElements;

namespace Illusion.Cloth.Painter
{
    [UIToolkitView("paint-")]
    internal sealed partial class PaintPanel : IDisposable
    {
        [UIToolkitQuery] VisualElement panel;
        [UIToolkitQuery] VisualElement handle;
        [UIToolkitQuery] VisualElement editor;
        [UIToolkitQuery] Label owner;
        [UIToolkitQuery] Button help;
        [UIToolkitQuery] VisualElement guide;
        [UIToolkitQuery] Label status;
        [UIToolkitQuery] Toggle preview;
        [UIToolkitQuery] Button close;
        [UIToolkitQuery] Button undo;
        [UIToolkitQuery] Button redo;
        [UIToolkitQuery] Button restore;
        [UIToolkitQuery] Slider stretch;
        [UIToolkitQuery] Slider bend;
        [UIToolkitQuery] Button cancel;
        [UIToolkitQuery] Button save;

        readonly UIToolkitBindingScope scope = new();
        readonly IClothPaintTarget target;
        readonly ClothPaintDocument document;
        readonly PaintCanvas canvas;
        readonly Action dismiss;
        readonly IVisualElementScheduledItem materialCommit;
        ClothProfile current;
        string error;
        bool confirming, saving, positioned, fixedInHost;
        Vector2 available, dragOffset;
        int drag = -1;
        int captured = -1;

        bool HasTextFocus { get; set; }

        public bool BlocksKeyboard => HasTextFocus || (canvas.Focused && Input.GetKeyDown(KeyCode.Z));

        public VisualElement Window => panel;

        public bool BlocksPointer(Vector2 pointer) => captured >= 0 || panel.panel != null &&
            panel.worldBound.Contains(RuntimePanelUtils.ScreenToPanel(panel.panel, pointer));

        public PaintPanel(VisualElement root, ClothPainterResources resources, IClothPaintTarget target, Action close)
        {
            this.target = target;
            dismiss = close;
            current = target.Original;
            document = new ClothPaintDocument(target.Mesh, target.Positions, current);
            BindGeneratedElements(root);
            panel.styleSheets.Insert(0, resources.theme);
            Localize();
            for (var wrapper = panel.parent; wrapper != null; wrapper = wrapper.parent)
            {
                wrapper.pickingMode = PickingMode.Ignore;
                if (wrapper == root) break;
            }

            try
            {
                materialCommit = panel.schedule.Execute(CommitMaterial);
                materialCommit.Pause();
                canvas = new PaintCanvas(root, resources.map, target, document, scope, CommitMaterial, Changed);
                BindWindow();
                BindEditing();
                scope.Register(LanguageClass.Bind(panel).Dispose);
                scope.Register(LocalizationSystem.Changed.Subscribe(_ => RefreshLanguage()).Dispose);
                RefreshLanguage();
                SyncControls();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Embed()
        {
            fixedInHost = true;
            panel.AddToClassList("paint-embedded");
            scope.Callback<GeometryChangedEvent>(panel, e =>
                panel.EnableInClassList("paint-narrow", e.newRect.width < 640));
        }

        // The layout holds localization keys, so it imports without Ceres.
        void Localize()
        {
            panel.Query<VisualElement>().ForEach(element =>
            {
                Bind(element, nameof(VisualElement.tooltip), element.tooltip);
                if (element is TextElement text) Bind(text, nameof(TextElement.text), text.text);
            });

            static void Bind(VisualElement element, string property, string key)
            {
                if (key != null && key.StartsWith("cloth.")) element.SetBinding(property, new LocalizedTextBinding { key = key });
            }
        }

        void BindWindow()
        {
            scope.Callback<PointerCaptureEvent>(panel, e => captured = e.pointerId, TrickleDown.TrickleDown);
            scope.Callback<PointerCaptureOutEvent>(panel, e =>
            {
                if (captured == e.pointerId) captured = -1;
                if (drag == e.pointerId) drag = -1;
            }, TrickleDown.TrickleDown);
            scope.Callback<PointerDownEvent>(handle, e =>
            {
                if (e.button != 0) return;
                drag = e.pointerId;
                dragOffset = (Vector2)e.position - panel.layout.position;
                handle.CapturePointer(drag);
            });
            scope.Callback<PointerMoveEvent>(handle, e =>
            {
                if (drag == e.pointerId && float.IsFinite(e.position.x) && float.IsFinite(e.position.y))
                    Place((Vector2)e.position - dragOffset);
            });
            scope.Callback<PointerUpEvent>(handle, e =>
            {
                if (e.pointerId != drag) return;
                handle.ReleasePointer(drag);
                drag = -1;
            });
            scope.Click(help, () =>
            {
                bool show = guide.style.display.value == DisplayStyle.None;
                guide.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
                RefreshLanguage();
            });
            guide.style.display = DisplayStyle.None;
            scope.Click(close, dismiss);
            scope.Click(cancel, () =>
            {
                if (confirming) Confirm(false);
                else dismiss();
            });
            scope.Click(save, Save);
        }

        void BindEditing()
        {
            // The focus controller exposes the composite slider, not its number field.
            scope.Callback<FocusInEvent>(panel, e => HasTextFocus = e.target is VisualElement field &&
                (field is TextField || field.GetFirstAncestorOfType<TextField>() != null), TrickleDown.TrickleDown);
            scope.Callback<FocusOutEvent>(panel, _ => HasTextFocus = false, TrickleDown.TrickleDown);
            scope.Callback<KeyDownEvent>(panel, e =>
            {
                if (e.keyCode != KeyCode.Z || !canvas.Focused || confirming || saving) return;
                if (document.InStroke) canvas.CancelGesture();
                else History(e.shiftKey ? document.Redo : document.Undo);
                e.StopPropagation();
            });
            scope.Click(undo, () => History(document.Undo));
            scope.Click(redo, () => History(document.Redo));
            scope.Click(restore, () => History(document.Restore));
            stretch.lowValue = Mathf.Min(stretch.lowValue, document.Stretch);
            scope.ValueChanged<float, Slider>(stretch, _ => MaterialChanged());
            scope.ValueChanged<float, Slider>(bend, _ => MaterialChanged());
            scope.ValueChanged<bool, Toggle>(preview, _ =>
            {
                if (!CommitPending()) ApplyPreview();
            });
        }

        public void Layout(Vector2 logicalSize, float scale)
        {
            CancelGesture();
            available = logicalSize;
            canvas.Resize(scale);
            if (fixedInHost) return;
            if (positioned) Place(panel.layout.position);
            else
            {
                panel.RegisterCallbackOnce<GeometryChangedEvent>(_ =>
                {
                    Place(new Vector2(available.x - panel.layout.width - 32, 72));
                    positioned = true;
                });
            }
        }

        void Place(Vector2 position)
        {
            panel.style.left = Mathf.Clamp(position.x, 0, Mathf.Max(0, available.x - panel.layout.width));
            panel.style.top = Mathf.Clamp(position.y, 0, Mathf.Max(0, available.y - panel.layout.height));
        }

        public void CancelGesture()
        {
            if (drag >= 0) handle.ReleasePointer(drag);
            drag = -1;
            canvas.CancelGesture();
        }

        void History(Func<bool> move)
        {
            CommitMaterial();
            if (move()) Changed();
        }

        void MaterialChanged()
        {
            // Coalesce slider drags before rebuilding the fitted simulation.
            materialCommit.ExecuteLater(200);
            save.SetEnabled(true);
            undo.SetEnabled(true);
            restore.SetEnabled(true);
        }

        void CommitMaterial()
        {
            if (saving || confirming) return;
            if (captured >= 0 && !document.InStroke)
            {
                materialCommit.ExecuteLater(100);
                return;
            }
            CommitPending();
        }

        bool CommitPending()
        {
            materialCommit.Pause();
            if (document.SetMaterial(stretch.value, bend.value))
            {
                Changed();
                return true;
            }
            SyncControls();
            return false;
        }

        void Changed()
        {
            current = document.Dirty ? document.Snapshot() : target.Original;
            SyncControls();
            canvas.Recolor();
            ApplyPreview();
        }

        void SyncControls()
        {
            stretch.SetValueWithoutNotify(document.Stretch);
            bend.SetValueWithoutNotify(document.Bend);
            undo.SetEnabled(document.CanUndo);
            redo.SetEnabled(document.CanRedo);
            restore.SetEnabled(document.Dirty);
            save.SetEnabled(!saving && document.Dirty);
        }

        void ApplyPreview()
        {
            error = null;
            try
            {
                target.Preview(preview.value ? current : target.Original);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                Failed(e);
                return;
            }
            RefreshStatus();
        }

        void Confirm(bool show)
        {
            confirming = show;
            bool editable = !confirming && !saving;
            help.SetEnabled(editable);
            preview.SetEnabled(editable);
            editor.SetEnabled(editable);
            save.SetEnabled(!saving && document.Dirty);
            RefreshStatus();
        }

        void Save()
        {
            if (saving || document.InStroke) return;
            CommitPending();
            if (!document.Dirty) return;
            if (target.HasSaved && !confirming)
            {
                Confirm(true);
                return;
            }

            bool replace = confirming;
            error = null;
            saving = true;
            Confirm(false);
            try
            {
                target.Save(current, replace);
            }
            catch (Exception e) when (IsEditError(e))
            {
                Failed(e);
                return;
            }
            Update();
        }

        public void Update()
        {
            try
            {
                if (target.TryComplete() && saving) dismiss();
            }
            catch (Exception e) when (IsEditError(e))
            {
                Failed(e);
            }
        }

        static bool IsEditError(Exception e) => e is InvalidOperationException or IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or OperationCanceledException;

        void Failed(Exception e)
        {
            error = e switch
            {
                ArgumentException => "cloth.error.invalid",
                InvalidOperationException when saving => "cloth.error.conflict",
                _ => saving ? "cloth.error.save" : "cloth.error.preview"
            };
            saving = false;
            Confirm(false);
        }

        void RefreshLanguage()
        {
            owner.text = $"{target.Wearer} · {target.Garment}";
            help.text = LocalizationSystem.Get(guide.style.display.value == DisplayStyle.None ? "cloth.help" : "cloth.canvas");
            canvas.RefreshLanguage();
            RefreshStatus();
        }

        void RefreshStatus()
        {
            string key = confirming ? "cloth.confirm" : error ?? (document.Dirty ? "cloth.status.edited" : null);
            status.text = key == null ? "" : LocalizationSystem.Get(key);
            status.EnableInClassList("paint-warning", confirming || error != null);
            cancel.text = LocalizationSystem.Get(confirming ? "cloth.back" : "cloth.cancel");
            save.text = LocalizationSystem.Get(saving ? "cloth.saving" : confirming ? "cloth.replace" : "cloth.save");
        }

        public void Dispose()
        {
            materialCommit?.Pause();
            scope.Dispose();
            canvas?.Dispose();
        }
    }
}

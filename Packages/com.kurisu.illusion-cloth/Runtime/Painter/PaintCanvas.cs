using System;
using Ceres.Localization;
using Ceres.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Illusion.Cloth.Painter
{
    [UIToolkitView("paint-")]
    internal sealed partial class PaintCanvas : IDisposable
    {
        [UIToolkitQuery] Button freedom;
        [UIToolkitQuery] Button friction;
        [UIToolkitQuery] Button decay;
        [UIToolkitQuery] Button gap;
        [UIToolkitQuery] Button home;
        [UIToolkitQuery] Toggle wire;
        [UIToolkitQuery] VisualElement view;
        [UIToolkitQuery] VisualElement ring;
        [UIToolkitQuery] Image image;
        [UIToolkitQuery] Image scale;
        [UIToolkitQuery] Label low;
        [UIToolkitQuery] Label high;
        [UIToolkitQuery] Label reading;
        [UIToolkitQuery] Label explain;
        [UIToolkitQuery] Slider value;
        [UIToolkitQuery] Slider strength;
        [UIToolkitQuery] Slider radius;

        static readonly Color32[] Palette =
        {
            new(49, 78, 168, 255), new(43, 166, 214, 255), new(77, 211, 181, 255),
            new(251, 217, 99, 255), new(242, 109, 64, 255)
        };

        readonly float[] targets = { .8f, .65f, 6, 6 };
        readonly float[] maxima = { 1, 2, 20, 34.9f };
        readonly ClothPaintDocument document;
        readonly ClothPaintViewport viewport;
        readonly Color32[] colors;
        readonly Texture2D ramp;
        readonly Action beforeStroke, afterStroke;
        readonly Button[] tabs;
        ClothPaintChannel channel;
        int pointer = -1;
        int button;
        Vector2 last;
        float pixelScale = 1;
        float Factor => channel == ClothPaintChannel.Gap ? 1000 : 1;

        public PaintCanvas(VisualElement root, Shader shader, IClothPaintTarget target, ClothPaintDocument document,
            UIToolkitBindingScope scope, Action beforeStroke, Action afterStroke)
        {
            BindGeneratedElements(root);
            this.document = document;
            this.beforeStroke = beforeStroke;
            this.afterStroke = afterStroke;
            tabs = new[] { freedom, friction, decay, gap };
            colors = new Color32[target.Mesh.vertexCount];
            for (int i = 0; i < colors.Length; ++i)
            {
                maxima[1] = Mathf.Max(maxima[1], target.Original[i].Friction);
                maxima[2] = Mathf.Max(maxima[2], target.Original[i].Decay);
            }

            viewport = new ClothPaintViewport(shader, target.Positions, target.Mesh.triangles);
            ramp = new Texture2D(256, 1, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp
            };
            for (int i = 0; i < ramp.width; i++) ramp.SetPixel(i, 0, Heat(i / 255f));
            ramp.Apply(false, true);
            scale.image = ramp;
            image.scaleMode = scale.scaleMode = ScaleMode.StretchToFill;
            ring.generateVisualContent += DrawRing;
            scope.Callback<GeometryChangedEvent>(view, _ => Resize(pixelScale));
            scope.Callback<PointerDownEvent>(view, Down);
            scope.Callback<PointerMoveEvent>(view, Move);
            scope.Callback<PointerUpEvent>(view, Up);
            scope.Callback<PointerCaptureOutEvent>(view, e => { if (pointer == e.pointerId) CancelGesture(); });
            scope.Callback<PointerLeaveEvent>(view, _ => HideCursor());
            scope.Callback<BlurEvent>(view, _ => CancelGesture());
            scope.Callback<WheelEvent>(view, Wheel);
            scope.Click(home, () => { viewport.ResetView(); Draw(); });
            scope.ValueChanged<bool, Toggle>(wire, _ => Draw());
            for (int i = 0; i < tabs.Length; i++)
            {
                var selected = (ClothPaintChannel)i;
                scope.Click(tabs[i], () => Select(selected));
            }
            Select(ClothPaintChannel.Freedom);
        }

        public bool Focused => view.panel?.focusController.focusedElement == view;

        public void Resize(float scaleFactor)
        {
            pixelScale = scaleFactor;
            viewport.Resize(view.contentRect.size, pixelScale);
            image.image = viewport.Texture;
            Draw();
        }

        void Select(ClothPaintChannel next)
        {
            if (pointer >= 0) return;
            targets[(int)channel] = value.value;
            channel = next;
            for (int i = 0; i < tabs.Length; i++)
                tabs[i].EnableInClassList("paint-selected", i == (int)channel);
            value.highValue = maxima[(int)channel];
            value.SetValueWithoutNotify(targets[(int)channel]);
            low.text = "0";
            high.text = Format(value.highValue);
            RefreshLanguage();
            HideCursor();
            Recolor();
        }

        public void RefreshLanguage()
        {
            value.label = LocalizationSystem.Get(channel == ClothPaintChannel.Gap ? "cloth.gap.value" : "cloth.value");
            explain.text = LocalizationSystem.Get(channel switch
            {
                ClothPaintChannel.Freedom => "cloth.explain.freedom",
                ClothPaintChannel.Friction => "cloth.explain.friction",
                ClothPaintChannel.Decay => "cloth.explain.decay",
                _ => "cloth.explain.gap"
            });
        }

        string Format(float n) => n.ToString("0.###") + (channel == ClothPaintChannel.Gap ? " mm" : "");

        static Color32 Heat(float t)
        {
            float x = Mathf.Clamp01(t) * (Palette.Length - 1);
            int i = Mathf.Min((int)x, Palette.Length - 2);
            return Color32.Lerp(Palette[i], Palette[i + 1], x - i);
        }

        public void Recolor()
        {
            for (int i = 0; i < colors.Length; ++i)
                colors[i] = Heat(document.Value(channel, i) * Factor / value.highValue);
            Draw();
        }

        void Draw()
        {
            viewport.Draw(colors, wire.value);
            image.MarkDirtyRepaint();
        }

        void Down(PointerDownEvent e)
        {
            if (pointer >= 0 || e.button < 0 || e.button > 2 || !view.contentRect.Contains(e.localPosition)) return;
            view.Focus();
            last = e.localPosition;
            button = e.button;
            if (button == 0)
            {
                if (!viewport.Pick(last, out int tri, out var point, out int vertex)) return;
                if (e.shiftKey)
                {
                    value.value = document.Value(channel, vertex) * Factor;
                    Cursor(last, vertex);
                    return;
                }
                beforeStroke();
                document.BeginStroke(channel, value.value / Factor, strength.value / 100);
                if (document.Dab(tri, point, radius.value * viewport.UnitsPerPixel)) Recolor();
                Cursor(last, vertex);
            }
            else HideCursor();
            pointer = e.pointerId;
            view.CapturePointer(pointer);
            e.StopPropagation();
        }

        void Move(PointerMoveEvent e)
        {
            Vector2 local = e.localPosition;
            if (pointer < 0)
            {
                if (viewport.Pick(local, out _, out _, out var vertex)) Cursor(local, vertex);
                else HideCursor();
                return;
            }
            if (pointer != e.pointerId) return;
            if ((e.pressedButtons & (1 << button)) == 0) Finish(local);
            else MoveTo(local);
        }

        void MoveTo(Vector2 local)
        {
            // Captured events can report outside coordinates, including NaN on an unmapped panel.
            if (!view.contentRect.Contains(local))
            {
                last = local;
                HideCursor();
                return;
            }
            if (!view.contentRect.Contains(last)) last = local;
            if (button == 0) PaintTo(local);
            else
            {
                if (button == 1) viewport.Orbit(local - last);
                else viewport.Pan(local - last);
                Draw();
            }
            last = local;
        }

        void PaintTo(Vector2 p)
        {
            int steps = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(last, p) / Mathf.Max(2, radius.value * .35f)));
            bool dirty = false;
            int vertex = -1;
            for (int i = 1; i <= steps; ++i)
            {
                var sample = Vector2.Lerp(last, p, (float)i / steps);
                if (viewport.Pick(sample, out int tri, out var point, out vertex))
                    dirty |= document.Dab(tri, point, radius.value * viewport.UnitsPerPixel);
            }
            if (dirty) Recolor();
            if (vertex >= 0) Cursor(p, vertex);
            else HideCursor();
        }

        void Up(PointerUpEvent e)
        {
            if (pointer == e.pointerId && (button == e.button || e.pressedButtons == 0)) Finish(e.localPosition);
        }

        void Finish(Vector2 local)
        {
            if (button == 0 && last != local) MoveTo(local);
            int id = pointer;
            pointer = -1;
            view.ReleasePointer(id);
            if (button == 0 && document.EndStroke()) afterStroke();
        }

        void Wheel(WheelEvent e)
        {
            if (pointer < 0 && view.contentRect.Contains(e.localMousePosition))
            {
                viewport.Zoom(e.localMousePosition, e.delta.y);
                Draw();
                if (viewport.Pick(e.localMousePosition, out _, out _, out int vertex))
                    Cursor(e.localMousePosition, vertex);
                else HideCursor();
            }
            e.StopPropagation();
        }

        public void CancelGesture()
        {
            int id = pointer;
            pointer = -1;
            if (id >= 0 && view.HasPointerCapture(id)) view.ReleasePointer(id);
            if (document.InStroke)
            {
                document.CancelStroke();
                Recolor();
            }
            HideCursor();
        }

        void Cursor(Vector2 p, int vertex)
        {
            reading.text = Format(document.Value(channel, vertex) * Factor);
            float outer = radius.value + 2;
            ring.style.display = DisplayStyle.Flex;
            ring.style.width = ring.style.height = outer * 2;
            ring.style.translate = new Translate(p.x - outer, p.y - outer);
        }

        void HideCursor()
        {
            ring.style.display = DisplayStyle.None;
            reading.text = "";
        }

        void DrawRing(MeshGenerationContext ctx)
        {
            var painter = ctx.painter2D;
            Vector2 center = ring.contentRect.center;
            painter.BeginPath();
            painter.Arc(center, radius.value, Angle.Degrees(0), Angle.Degrees(360));
            painter.strokeColor = new Color(0, 0, 0, .7f);
            painter.lineWidth = 3;
            painter.Stroke();
            painter.strokeColor = Color.white;
            painter.lineWidth = 1;
            painter.Stroke();
        }

        public void Dispose()
        {
            ring.generateVisualContent -= DrawRing;
            image.image = scale.image = null;
            viewport.Dispose();
            Object.Destroy(ramp);
        }
    }
}

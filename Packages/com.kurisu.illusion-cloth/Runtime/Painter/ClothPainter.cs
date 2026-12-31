using System;
using Ceres.Localization;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Illusion.Cloth.Painter
{
    /// <summary>A window that paints the cloth weights of one garment while it keeps moving.</summary>
    public sealed class ClothPainter : IDisposable
    {
        readonly IClothPaintTarget target;
        readonly GameObject host;
        readonly PanelSettings settings;
        readonly PaintPanel panel;
        Vector2 screen;
        float scale;
        bool closed;

        public bool Active => !closed && target.Active;

        /// <summary>The window element, for host styles such as fonts.</summary>
        public VisualElement Window => panel.Window;

        public bool BlocksKeyboard => panel.BlocksKeyboard;

        /// <param name="panelSettings">Copied, so the painter can scale and order its own panel.</param>
        public ClothPainter(ClothPainterResources resources, PanelSettings panelSettings, IClothPaintTarget target,
            float sortingOrder = 0)
        {
            this.target = target;
            try
            {
                foreach (var table in resources.texts) LocalizationSystem.AddTable(table);
                settings = Object.Instantiate(panelSettings);
                settings.sortingOrder = sortingOrder;
                host = new GameObject("Cloth Painter") { hideFlags = HideFlags.DontSave };
                host.SetActive(false);
                var document = host.AddComponent<UIDocument>();
                document.panelSettings = settings;
                document.visualTreeAsset = resources.layout;
                host.SetActive(true);
                panel = new PaintPanel(document.rootVisualElement, resources, target, Dismiss);
                Application.focusChanged += FocusChanged;
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void Dismiss()
        {
            closed = true;
            target.Dispose();
        }

        /// <param name="uiScale">Panel units to screen pixels.</param>
        public void Update(float uiScale = 1)
        {
            if (closed) return;
            panel.Update();
            var size = new Vector2(Screen.width, Screen.height);
            if (screen == size && scale == uiScale) return;
            screen = size;
            settings.scale = scale = uiScale;
            panel.Layout(screen / scale, scale);
        }

        /// <param name="pointer">Screen position in pixels from the top left.</param>
        public bool BlocksPointer(Vector2 pointer) => panel.BlocksPointer(pointer);

        void FocusChanged(bool focused)
        {
            if (!focused) panel.CancelGesture();
        }

        public void Dispose()
        {
            Application.focusChanged -= FocusChanged;
            panel?.Dispose();
            target.Dispose();
            if (host) Object.Destroy(host);
            if (settings) Object.Destroy(settings);
        }
    }
}

using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Illusion.Cloth.Editor
{
    public sealed class ClothTimingsWindow : EditorWindow
    {
        static readonly string[] SortChoices = { "GPU time", "CPU time", "Time to ready", "Name" };
        const float Line = 21;
        readonly List<ClothInstanceStats> rows = new();
        readonly HashSet<Object> owners = new();
        ClothPassTimings timings;
        ClothInstanceStats expanded;
        Vector2 scroll;
        double nextRepaint;
        float width, y;
        int sort;
        bool expandFirst = true;
        GUIStyle number, strong, metric, muted;
        Color cpuColor, gpuColor;

        [MenuItem("Window/Analysis/Illusion Cloth Timings")]
        public static void ShowWindow() => GetWindow<ClothTimingsWindow>("Cloth Timings");

        void OnEnable()
        {
            minSize = new Vector2(460, 340);
            timings = new ClothPassTimings();
            timings.Start(trackInstances: true);
            EditorApplication.update += OnUpdate;
        }

        void OnDisable()
        {
            EditorApplication.update -= OnUpdate;
            timings?.Dispose();
            timings = null;
            rows.Clear();
            owners.Clear();
            expanded = null;
        }

        void OnUpdate()
        {
            double now = EditorApplication.timeSinceStartup;
            if (now < nextRepaint) return;
            if (expanded != null && !timings.Instances.ContainsKey(expanded)) expanded = null;
            rows.Clear();
            owners.Clear();
            nextRepaint = now + .2;
            Repaint();
        }

        void InitStyles()
        {
            number = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight };
            strong = new GUIStyle(number) { fontStyle = FontStyle.Bold };
            metric = new GUIStyle(EditorStyles.boldLabel) { fontSize = 16, alignment = TextAnchor.MiddleLeft };
            muted = new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleLeft };
            cpuColor = EditorGUIUtility.isProSkin ? new Color(.35f, .78f, 1f) : new Color(.02f, .39f, .64f);
            gpuColor = EditorGUIUtility.isProSkin ? new Color(.4f, .88f, .66f) : new Color(.02f, .48f, .29f);
        }

        void OnGUI()
        {
            if (timings == null) return;
            if (number == null) InitStyles();
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                timings.AverageOverOneSecond = GUILayout.Toggle(timings.AverageOverOneSecond, "Average Over 1s", EditorStyles.toolbarButton);
                timings.HideInactivePasses = GUILayout.Toggle(timings.HideInactivePasses, "Hide Inactive", EditorStyles.toolbarButton);
                GUILayout.FlexibleSpace();
                if (EditorApplication.isPaused) GUILayout.Label("Paused", EditorStyles.miniLabel);
                else if (XpbdFitCache.Request.Pending > 0) GUILayout.Label($"Preparing {XpbdFitCache.Request.Pending}", EditorStyles.miniLabel);
                if (GUILayout.Button("Reset", EditorStyles.toolbarButton)) timings.ResetStats();
            }

            rows.Clear();
            owners.Clear();
            int vertices = 0, particles = 0;
            foreach (var item in ClothInstanceStats.Instances)
            {
                if (item.Retained) continue;
                rows.Add(item);
                if (item.Owner) owners.Add(item.Owner);
                vertices += item.Vertices;
                particles += item.Particles;
            }
            if (expanded != null && !rows.Contains(expanded)) expanded = null;
            if (expandFirst && rows.Count == 1) expanded = rows[0];
            expandFirst = rows.Count == 0;
            rows.Sort(Compare);

            float top = EditorStyles.toolbar.fixedHeight + 2;
            var viewport = new Rect(0, top, position.width, position.height - top);
            width = Mathf.Max(420, viewport.width - 36);
            float height = 211 + Line * (PassCount() + rows.Count) + (expanded == null ? 0 : 96);
            if (!timings.SupportsGpuRecorder) height += Line;
            scroll = GUI.BeginScrollView(viewport, scroll, new Rect(0, 0, width + 16, height));
            y = 6;
            Summary(vertices, particles);
            if (!timings.SupportsGpuRecorder)
                GUI.Label(Row(), "GPU timestamps are unavailable on this device.", muted);
            Passes();
            Instances();
            GUI.EndScrollView();
        }

        Rect Row(float height = Line)
        {
            var rect = new Rect(9, y, width, height);
            y += height;
            return rect;
        }

        void Summary(int vertices, int particles)
        {
            var rect = Row(49);
            float third = rect.width / 3;
            Metric(rect.x, "CPU passes", Milliseconds(timings.TotalCpuMs), cpuColor);
            Metric(rect.x + third, "GPU passes", Milliseconds(timings.TotalGpuMs), gpuColor);
            Metric(rect.x + third * 2, "GPU buffers", Memory(ClothInstanceStats.BufferBytes), Color.gray,
                "Cloth buffers only. Shared buffers count once. Includes retained previews, excludes engine-owned meshes.");
            var counts = Row();
            Detail(counts, 0, 4, "Characters", owners.Count);
            Detail(counts, 1, 4, "Garments", rows.Count);
            Detail(counts, 2, 4, "Vertices", vertices);
            Detail(counts, 3, 4, "Particles", particles);
            y += 6;

            void Metric(float x, string title, string value, Color color, string hint = "")
            {
                EditorGUI.DrawRect(new Rect(x, rect.y + 4, 3, 36), color);
                GUI.Label(new Rect(x + 8, rect.y, third - 12, 18), new GUIContent(title, hint), muted);
                GUI.Label(new Rect(x + 8, rect.y + 16, third - 12, 26), value, metric);
            }
        }

        bool Visible(ClothPassTimings.PassEntry entry) => !timings.HideInactivePasses ||
            !float.IsNaN(timings.GetCpuMs(entry)) || !float.IsNaN(timings.GetGpuMs(entry));

        int PassCount()
        {
            int count = 0;
            foreach (var group in timings.Groups)
                foreach (var entry in group.Entries)
                    if (Visible(entry)) count++;
            return count;
        }

        void Passes()
        {
            var header = Row(23);
            Shade(header);
            GUI.Label(header, "Frame passes  (ms)", EditorStyles.boldLabel);
            string peak = timings.AverageOverOneSecond ? "Highest frame in the one-second window." : "Highest frame since reset.";
            Column(header, 3, "CPU", strong);
            Column(header, 2, "CPU Max", strong, peak);
            Column(header, 1, "GPU", strong);
            Column(header, 0, "GPU Max", strong, peak);
            foreach (var group in timings.Groups)
            foreach (var entry in group.Entries)
            {
                if (!Visible(entry)) continue;
                var rect = Row();
                var label = rect;
                label.xMin += entry.IsGroupTotal ? 2 : 16;
                label.xMax -= 4 * Cell;
                GUI.Label(label, entry.DisplayName, entry.IsGroupTotal ? EditorStyles.boldLabel : EditorStyles.label);
                var style = entry.IsGroupTotal ? strong : number;
                Value(rect, 3, timings.GetCpuMs(entry), timings.TotalCpuMs, cpuColor, style);
                Column(rect, 2, Format(timings.GetCpuMaxMs(entry)), number);
                Value(rect, 1, timings.GetGpuMs(entry), timings.TotalGpuMs, gpuColor, style);
                Column(rect, 0, Format(timings.GetGpuMaxMs(entry)), number);
            }
            var total = Row(24);
            Shade(total);
            GUI.Label(total, new GUIContent("Total", "Sum of measured top-level passes, not whole-frame time. Fit and activation are separate."), EditorStyles.boldLabel);
            Column(total, 3, Format(timings.TotalCpuMs), strong);
            Column(total, 2, Format(timings.TotalCpuPeakMs), strong);
            Column(total, 1, Format(timings.TotalGpuMs), strong);
            Column(total, 0, Format(timings.TotalGpuPeakMs), strong);
            y += 10;
        }

        int Compare(ClothInstanceStats a, ClothInstanceStats b)
        {
            var left = timings.Instances[a];
            var right = timings.Instances[b];
            int result = sort switch
            {
                0 => timings.GetGpuMs(right).CompareTo(timings.GetGpuMs(left)),
                1 => timings.GetCpuMs(right).CompareTo(timings.GetCpuMs(left)),
                2 => b.ReadyMilliseconds.CompareTo(a.ReadyMilliseconds),
                _ => string.CompareOrdinal(a.Wearer, b.Wearer)
            };
            return result != 0 ? result : string.CompareOrdinal(a.Garment, b.Garment);
        }

        void Instances()
        {
            var title = Row(24);
            GUI.Label(title, "Instances", EditorStyles.boldLabel);
            if (rows.Count == 0)
            {
                GUI.Label(Row(), EditorApplication.isPlaying ? "Waiting for a live cloth instance." : "Enter Play Mode to inspect garments.", muted);
                return;
            }
            sort = EditorGUI.Popup(new Rect(title.xMax - 116, title.y + 2, 116, 18), sort, SortChoices);
            var header = Row();
            Shade(header);
            GUI.Label(header, "Character / Garment", EditorStyles.boldLabel);
            Column(header, 2, "Ready", strong, "Elapsed milliseconds from fit request through activation, including queue time.");
            Column(header, 1, "CPU", strong);
            Column(header, 0, "GPU", strong);
            foreach (var item in rows)
            {
                var entry = timings.Instances[item];
                var rect = Row();
                var label = rect;
                label.xMin += 12;
                label.xMax -= Cell * 3;
                string name = string.IsNullOrEmpty(item.Wearer) ? item.Garment : $"{item.Wearer} / {item.Garment}";
                if (item.Preview) name += " (preview)";
                var content = new GUIContent(name, item.Owner ? $"{item.Owner.name}\n{name}" : name);
                if (EditorGUI.Foldout(label, expanded == item, content, true)) expanded = item;
                else if (expanded == item) expanded = null;
                Column(rect, 2, double.IsNaN(item.ReadyMilliseconds) ? "—" : item.ReadyMilliseconds.ToString("F1"), number);
                Column(rect, 1, Format(timings.GetCpuMs(entry)), number);
                Column(rect, 0, Format(timings.GetGpuMs(entry)), number);
                if (expanded == item) Details(item);
            }
            GUI.Label(Row(), "Times in ms. Instance CPU and GPU include simulation and reconstruction only.", muted);
        }

        void Details(ClothInstanceStats item)
        {
            var r = Row(96);
            Shade(r);
            r.xMin += 12;
            r.height = 22;
            Detail(r, 0, 3, "Vertices", item.Vertices);
            Detail(r, 1, 3, "Particles", item.Particles);
            Detail(r, 2, 3, "Links", item.Links);
            r.y += 22;
            Detail(r, 0, 3, "Body triangles", item.BodyTriangles);
            Detail(r, 1, 3, "Meshes", item.Members);
            Detail(r, 2, 3, "Steps", item.Steps);
            r.y += 22;
            Detail(r, 0, 3, "Steps/frame", item.FrameSteps);
            Detail(r, 1, 3, "Substeps/frame", item.FrameSteps * item.Schedule.Substeps);
            Detail(r, 2, 3, "Iterations", item.Schedule.Iterations);
            r.y += 22;
            string fit = item.FitSource switch
            {
                ClothFitSource.Build => $"{item.FitMilliseconds:F1} ms",
                ClothFitSource.Shared => "Shared",
                ClothFitSource.Cached => "Cached",
                _ => "—"
            };
            Detail(r, 0, 3, "Fit", fit);
            Detail(r, 1, 3, "Private", Memory(item.PrivateBytes));
            Detail(r, 2, 3, "Shared", Memory(item.SharedBytes));
        }

        void Detail(Rect rect, int index, int count, string label, object value)
        {
            rect.width /= count;
            rect.x += index * rect.width;
            GUI.Label(rect, $"{label}  {value:n0}", muted);
        }

        float Cell => Mathf.Min(112, (width - 133) / 4);

        void Column(Rect rect, int index, string value, GUIStyle style, string hint = "")
        {
            rect.xMin = rect.xMax - (index + 1) * Cell;
            rect.width = Cell - 5;
            GUI.Label(rect, new GUIContent(value, hint), style);
        }

        void Value(Rect rect, int index, float ms, float total, Color color, GUIStyle style)
        {
            if (ms > 0 && total > 0)
            {
                color.a = .16f;
                float w = (Cell - 5) * Mathf.Clamp01(ms / total);
                EditorGUI.DrawRect(new Rect(rect.xMax - index * Cell - w - 4, rect.y + 2, w, rect.height - 4), color);
            }
            Column(rect, index, Format(ms), style);
        }

        static void Shade(Rect rect) => EditorGUI.DrawRect(rect, new Color(0, 0, 0, EditorGUIUtility.isProSkin ? .19f : .07f));
        static string Format(float ms) => float.IsNaN(ms) ? "—" : ms.ToString("F3");
        static string Milliseconds(float ms) => float.IsNaN(ms) ? "—" : $"{ms:F3} ms";
        static string Memory(long bytes) => $"{bytes / 1048576.0:F2} MiB";
    }
}

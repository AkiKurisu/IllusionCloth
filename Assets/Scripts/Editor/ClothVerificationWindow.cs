using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace Illusion.Cloth.Verification.Editor
{
    public sealed class ClothVerificationWindow : EditorWindow
    {
        private ComputeShader _clothShader;
        private bool _compareCached;
        private bool _useProxyReduction;
        private readonly List<ClothBenchmarkReport> _reports = new();
        private Vector2 _scroll;
        private string _status = "Ready";

        [MenuItem("Tools/Illusion Cloth/Verification & Reference")]
        public static void ShowWindow()
        {
            GetWindow<ClothVerificationWindow>("Illusion Cloth Verification");
        }

        private void OnEnable()
        {
            if (!_clothShader)
                _clothShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.kurisu.illusion-cloth/Shaders/Xpbd/ClothXpbd.compute");
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("XPBD Cloth Verification", EditorStyles.boldLabel);
            _clothShader = (ComputeShader)EditorGUILayout.ObjectField("Solver Shader", _clothShader, typeof(ComputeShader), false);
            _compareCached = EditorGUILayout.Toggle("Compare Cached Reference", _compareCached);
            _useProxyReduction = EditorGUILayout.Toggle("Enable Proxy Reduction", _useProxyReduction);
            EditorGUILayout.LabelField(_status);

            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Run All Standard Benchmarks", GUILayout.Height(28)))
                    RunSuite();
                if (GUILayout.Button("Clear Results", GUILayout.Height(28), GUILayout.Width(110)))
                    _reports.Clear();
            }

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (var r in _reports)
            {
                EditorGUILayout.BeginVertical(EditorStyles.helpBox);
                string badge = r.PassedRedLines ? "PASS" : "CHECK";
                EditorGUILayout.LabelField($"{r.CaseName} [{r.SolverMode}] — {badge}", EditorStyles.boldLabel);
                if (r.FrameCount == 0)
                {
                    EditorGUILayout.HelpBox(r.Notes, MessageType.Error);
                    EditorGUILayout.EndVertical();
                    continue;
                }
                EditorGUILayout.LabelField($"Deepest frame: {r.SimPenetration.WorstPenetrationMm:F2} mm ({r.SimPenetration.ClippedVertexCount} vertices over 2 mm)");
                EditorGUILayout.LabelField($"Final edge strain (P95 / mean): {r.SimStrain.P95StrainPct:F2}% / {r.SimStrain.MeanStrainPct:F2}%");
                EditorGUILayout.LabelField($"Settled stability (40f median / worst): {r.SimStability.MedianFrameMaxDeltaMm:F2} / {r.SimStability.WorstFrameMaxDeltaMm:F2} mm");
                if (r.ReferenceComparison.HasReference)
                {
                    EditorGUILayout.LabelField($"Reference at maximum penetration: {r.RefPenetration.ClippedVertexCount} clipped ({r.RefPenetration.WorstPenetrationMm:F2} mm), strain P95 {r.RefStrain.P95StrainPct:F2}%, stability {r.RefStability.MedianFrameMaxDeltaMm:F2} mm");
                    EditorGUILayout.LabelField($"Vs {r.ReferenceComparison.ReferenceSolver}: RMS {r.ReferenceComparison.FinalRmsErrorMm:F1} mm | Mean {r.ReferenceComparison.FinalMeanErrorMm:F1} mm | Sag Δ {r.ReferenceComparison.VerticalSagDeltaMm:F1} mm");
                }
                if (!string.IsNullOrEmpty(r.Notes))
                    EditorGUILayout.HelpBox(r.Notes, MessageType.Warning);
                EditorGUILayout.EndVertical();
            }
            EditorGUILayout.EndScrollView();
        }

        private void RunSuite()
        {
            if (!_clothShader)
            {
                _status = "Solver shader missing";
                return;
            }
            _reports.Clear();
            string workDir = Path.GetFullPath("References/standard-benchmarks");
            foreach (StandardBenchmarkId id in Enum.GetValues(typeof(StandardBenchmarkId)))
            {
                _status = $"Running {id}...";
                Repaint();
                try
                {
                    _reports.Add(StandardClothBenchmarks.RunBenchmark(id, _clothShader, workDir, _compareCached, _useProxyReduction));
                }
                catch (Exception ex)
                {
                    _reports.Add(new ClothBenchmarkReport { CaseName = id.ToString(), SolverMode = "XPBD", Notes = ex.Message });
                    Debug.LogException(ex);
                }
            }
            _status = $"Completed {_reports.Count} benchmarks";
        }
    }
}

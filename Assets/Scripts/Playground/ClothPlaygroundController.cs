using System.Collections.Generic;
using System.IO;
using Illusion.Cloth.Verification;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Cloth.Playground
{
    public sealed class ClothPlaygroundController : MonoBehaviour
    {
        public ComputeShader xpbdSolverShader;
        public ComputeShader xpbdPublishShader;
        public Material ghostMaterial;
        public PlaygroundPresetId initialPreset = PlaygroundPresetId.SkirtLegLift;

        XpbdSchedule Schedule => _calibrated ? XpbdSchedule.Calibrated : XpbdSchedule.SmallSteps;
        PlaygroundPresetRig _rig;
        PlaygroundSimulation _simulation;
        Camera _cam;
        Vector3 _camTarget;
        float _camDist, _camYaw, _camPitch;
        float _dragDepth;
        bool _dragSphere;
        int _drag = -1;
        readonly Dictionary<int, Transform> _pins = new();
        bool _reduced = true, _highResSkirt = true, _separate = true, _calibrated;
        bool _autoAnimateLeg = true, _oscillateSphere, _paused;
        float _legAngleDeg, _clock, _wind;
        float _friction = .46f, _decay = 4f, _bend = .125f;
        bool _showHud = true, _showTimings, _showGhost;
        ReferenceSequence _refSeq;
        GameObject _ghostGo;
        Mesh _ghostMesh;
        Material _ghostMat;
        ClothPassTimings _passTimings;
        Vector2 _scroll;
        static readonly string[] PresetNames = { "1 Hang", "2 Sphere", "3 Skirt", "4 Fold", "5 Wind", "6 Body" };
        static readonly string[] Fabrics = { "Silk", "Cotton", "Denim", "Plastic" };

        void Start()
        {
            _cam = Camera.main;
            _passTimings = new ClothPassTimings();
            _passTimings.Start();
            LoadPreset(initialPreset);
        }

        void OnEnable() => RenderPipelineManager.beginContextRendering += Publish;

        void OnDisable() => RenderPipelineManager.beginContextRendering -= Publish;

        void Publish(ScriptableRenderContext context, List<Camera> cameras) => _simulation?.Publish(context);

        void OnDestroy()
        {
            _passTimings?.Dispose();
            CleanupRig();
        }

        void CleanupRig()
        {
            _simulation?.Dispose();
            _simulation = null;
            DestroyGhost();
            _rig?.DestroyOwnedAssets();
            _pins.Clear();
            _drag = -1;
            _dragSphere = false;
        }

        public void LoadPreset(PlaygroundPresetId id)
        {
            CleanupRig();
            _rig = ClothPlaygroundPresets.Build(id, transform, _highResSkirt);
            _camTarget = _rig.CameraTarget;
            _camDist = _rig.CameraDistance;
            _camYaw = _rig.CameraAngles.x;
            _camPitch = _rig.CameraAngles.y;
            _autoAnimateLeg = true;
            _oscillateSphere = false;
            _wind = id == PlaygroundPresetId.WindFlag ? 12 : 0;
            _showGhost = false;
            _paused = false;
            Refit();
            LoadReference(_rig.ReferenceCaseName);
            UpdateCameraTransform();
        }

        void Refit()
        {
            ClearInteraction();
            _simulation?.Dispose();
            _simulation = null;
            var samples = new ClothProfile.Vertex[_rig.Freedom.Length];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = new ClothProfile.Vertex(_rig.Freedom[i], _friction, _decay);
            var profile = new ClothProfile(_rig.ClothMesh, samples, 1, _bend);
            _simulation = new PlaygroundSimulation(_rig, xpbdSolverShader, xpbdPublishShader, profile,
                _reduced, _separate, Schedule);
        }

        void ClearInteraction()
        {
            foreach (var marker in _pins.Values) DestroyMarker(marker);
            _pins.Clear();
            _drag = -1;
            _dragSphere = false;
            _clock = _legAngleDeg = 0;
            if (_rig.DraggableSphere) _rig.DraggableSphere.position = new Vector3(0, .32f, 0);
            if (_ghostGo) _ghostMesh.vertices = _refSeq.Frames[0];
        }

        void ResetCurrentPreset()
        {
            ClearInteraction();
            _simulation.Reset();
        }

        private void DestroyGhost()
        {
            _refSeq = null;
            ClothPlaygroundPresets.SafeDestroy(_ghostGo);
            ClothPlaygroundPresets.SafeDestroy(_ghostMesh);
            ClothPlaygroundPresets.DestroyMaterialWithTextures(_ghostMat);
            _ghostGo = null;
            _ghostMesh = null;
            _ghostMat = null;
        }

        private void LoadReference(string caseName)
        {
            if (string.IsNullOrEmpty(caseName)) return;
            string refDir = Path.GetFullPath(Path.Combine("References/standard-benchmarks", caseName, "reference"));
            _refSeq = ReferenceCaseIO.ReadReferenceSequence(refDir);
            if (_refSeq == null || _refSeq.Frames.Count == 0 ||
                _refSeq.Frames[0].Length != _rig.ClothMesh.vertexCount) return;

            _ghostMesh = new Mesh { name = $"Reference_{caseName}" };
            _ghostMesh.vertices = _refSeq.Frames[0];
            _ghostMesh.triangles = _rig.ClothMesh.triangles;
            _ghostMesh.uv = _rig.ClothMesh.uv;
            _ghostMesh.RecalculateNormals();

            _ghostGo = new GameObject($"Reference_{caseName}");
            _ghostGo.transform.SetParent(_rig.Root.transform, false);
            _ghostGo.AddComponent<MeshFilter>().sharedMesh = _ghostMesh;
            var mr = _ghostGo.AddComponent<MeshRenderer>();
            _ghostMat = ClothPlaygroundPresets.CreateGhostReferenceMaterial(ghostMaterial);
            mr.sharedMaterial = _ghostMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            _ghostGo.SetActive(_showGhost);
        }

        void ToggleGhost()
        {
            if (!_ghostGo) return;
            _showGhost = !_showGhost;
            _ghostGo.SetActive(_showGhost);
            if (_showGhost) ResetCurrentPreset();
        }

        void Update()
        {
            if (_simulation == null) return;
            _passTimings.SampleNow();
            for (int i = 0; i < PresetNames.Length; ++i)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) LoadPreset((PlaygroundPresetId)i);
            if (Input.GetKeyDown(KeyCode.H)) _showHud = !_showHud;
            if (Input.GetKeyDown(KeyCode.T)) _showTimings = !_showTimings;
            if (Input.GetKeyDown(KeyCode.Space)) _paused = !_paused;
            if (Input.GetKeyDown(KeyCode.C)) { _separate = !_separate; Refit(); }
            if (Input.GetKeyDown(KeyCode.G)) ToggleGhost();
            HandleCameraControls();
            HandleMouseInteraction();
            if (Input.GetKeyDown(KeyCode.R)) ResetCurrentPreset();
            else if (Input.GetKeyDown(KeyCode.N)) Step();
            else if (!_paused) Advance(Mathf.Min(Time.deltaTime, .05f));
        }

        void Step()
        {
            _paused = true;
            Advance(XpbdSolver.Interval);
        }

        void Advance(float dt)
        {
            _clock += dt;
            if (_autoAnimateLeg)
                _legAngleDeg = _showGhost ? Mathf.SmoothStep(0, 65, (_clock * 60 - 20) / 55)
                    : 34 * (1 - Mathf.Cos(_clock * 1.15f));
            if (_oscillateSphere && !_dragSphere)
                _rig.DraggableSphere.position = new Vector3(.18f * Mathf.Sin(_clock * 1.5f), .32f, 0);
            Vector3 wind = new Vector3(_wind, 0, .4f * _wind * Mathf.Sin(_clock * 4));
            _simulation.Advance(dt, _legAngleDeg, wind);
            if (_showGhost)
            {
                _ghostMesh.vertices = _refSeq.Frames[Mathf.Clamp(_simulation.Steps - 1, 0, _refSeq.Frames.Count - 1)];
                _ghostMesh.RecalculateNormals();
            }
        }

        bool IsPointerOverHud()
        {
            var m = Input.mousePosition;
            return _showHud && (m.x < 300 && Screen.height - m.y < 500 ||
                _showTimings && m.x > Screen.width - 310 && Screen.height - m.y < 340);
        }

        void HandleMouseInteraction()
        {
            if (Input.GetMouseButtonDown(0) && !IsPointerOverHud())
            {
                Ray ray = _cam.ScreenPointToRay(Input.mousePosition);
                Vector3 point;
                if (_rig.DraggableSphere && Physics.Raycast(ray, out var hit, 20) && hit.transform == _rig.DraggableSphere)
                {
                    _dragSphere = true;
                    _oscillateSphere = false;
                    point = _rig.DraggableSphere.position;
                }
                else
                {
                    int i = _simulation.Pick(ray, out point);
                    if (i < 0) return;
                    if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                    {
                        TogglePin(i, point);
                        return;
                    }
                    _drag = i;
                }
                _dragDepth = _cam.WorldToScreenPoint(point).z;
            }
            if (Input.GetMouseButton(0) && (_dragSphere || _drag >= 0))
            {
                Vector3 mouse = Input.mousePosition;
                mouse.z = _dragDepth;
                var target = _cam.ScreenToWorldPoint(mouse);
                if (_dragSphere)
                {
                    target.y = Mathf.Max(target.y, _rig.SphereRadius + .01f);
                    _rig.DraggableSphere.position = target;
                }
                else
                {
                    _simulation.Pin(_drag, target);
                    if (_pins.TryGetValue(_drag, out var marker)) marker.position = target;
                }
            }
            if (!Input.GetMouseButton(0))
            {
                if (_drag >= 0 && !_pins.ContainsKey(_drag)) _simulation.Release(_drag);
                _drag = -1;
                _dragSphere = false;
            }
        }

        void TogglePin(int i, Vector3 point)
        {
            if (_pins.Remove(i, out var marker))
            {
                DestroyMarker(marker);
                _simulation.Release(i);
                return;
            }
            _simulation.Pin(i, point);
            var pin = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            Destroy(pin.GetComponent<Collider>());
            pin.transform.SetParent(_rig.Root.transform, false);
            pin.transform.position = point;
            pin.transform.localScale = Vector3.one * .025f;
            pin.GetComponent<Renderer>().sharedMaterial = ClothPlaygroundPresets.CreateSolidMaterial(Color.cyan, .5f);
            _pins.Add(i, pin.transform);
        }

        static void DestroyMarker(Transform marker)
        {
            Destroy(marker.GetComponent<Renderer>().sharedMaterial);
            Destroy(marker.gameObject);
        }

        private void HandleCameraControls()
        {
            if (!_cam || IsPointerOverHud()) return;

            if (Input.GetMouseButton(1))
            {
                _camYaw += Input.GetAxis("Mouse X") * 4.5f;
                _camPitch = Mathf.Clamp(_camPitch - Input.GetAxis("Mouse Y") * 3.5f, -30f, 80f);
            }
            if (Input.GetMouseButton(2))
            {
                float panScale = _camDist * 0.03f;
                _camTarget -= _cam.transform.right * (Input.GetAxis("Mouse X") * panScale);
                _camTarget -= _cam.transform.up * (Input.GetAxis("Mouse Y") * panScale);
            }
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) > 0.01f)
                _camDist = Mathf.Clamp(_camDist * (1f - scroll * 0.1f), 0.55f, 6.0f);

            UpdateCameraTransform();
        }

        private void UpdateCameraTransform()
        {
            if (!_cam) return;
            Quaternion rot = Quaternion.Euler(_camPitch, _camYaw, 0f);
            _cam.transform.position = _camTarget + rot * new Vector3(0f, 0f, -_camDist);
            _cam.transform.LookAt(_camTarget);
        }

        void OnGUI()
        {
            if (_simulation == null) return;
            if (!_showHud)
            {
                GUI.Box(new Rect(10, 10, 170, 26), "GPU XPBD  |  HUD [H]");
                return;
            }
            float height = Mathf.Min(Screen.height - 20, 480);
            GUI.Box(new Rect(10, 10, 286, height), "");
            GUILayout.BeginArea(new Rect(18, 16, 270, height - 12));
            GUILayout.Label($"<b>GPU XPBD</b>   {Schedule}   |   60 Hz   |   Step {_simulation.Steps}");
            GUILayout.Label($"{_rig.Title}   ·   {_simulation.Count} nodes");
            int preset = GUILayout.SelectionGrid((int)_rig.Id, PresetNames, 3);
            if (preset != (int)_rig.Id)
            {
                LoadPreset((PlaygroundPresetId)preset);
                GUIUtility.ExitGUI();
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset [R]")) ResetCurrentPreset();
            if (GUILayout.Button(_paused ? "Resume [Spc]" : "Pause [Spc]")) _paused = !_paused;
            if (GUILayout.Button("Step [N]")) Step();
            GUILayout.EndHorizontal();
            _scroll = GUILayout.BeginScrollView(_scroll);
            bool skirt = _rig.Id is PlaygroundPresetId.SkirtLegLift or PlaygroundPresetId.MovingBody;
            if (skirt)
            {
                bool high = GUILayout.Toggle(_highResSkirt, " High-resolution skirt");
                if (high != _highResSkirt)
                {
                    _highResSkirt = high;
                    LoadPreset(_rig.Id);
                    GUIUtility.ExitGUI();
                }
                _autoAnimateLeg = GUILayout.Toggle(_autoAnimateLeg, " Animate leg");
                float angle = GUILayout.HorizontalSlider(_legAngleDeg, 0, 80);
                if (Mathf.Abs(angle - _legAngleDeg) > .01f) { _autoAnimateLeg = false; _legAngleDeg = angle; }
            }
            if (_rig.DraggableSphere) _oscillateSphere = GUILayout.Toggle(_oscillateSphere, " Oscillate sphere");
            if (_ghostGo && GUILayout.Toggle(_showGhost, " Recorded reference [G]") != _showGhost) ToggleGhost();

            bool proxy = GUILayout.Toggle(_reduced, " Reduce proxy");
            bool separation = GUILayout.Toggle(_separate, " Self-collision [C]");
            bool calibrated = GUILayout.Toggle(_calibrated, " Calibrated XPBD (2 × 2)");
            if (proxy != _reduced || separation != _separate || calibrated != _calibrated)
            {
                (_reduced, _separate, _calibrated) = (proxy, separation, calibrated);
                Refit();
            }
            GUILayout.Label($"Wind acceleration   {_wind:F1} m/s²");
            _wind = GUILayout.HorizontalSlider(_wind, -20, 20);
            int fabric = GUILayout.SelectionGrid(-1, Fabrics, 4);
            if (fabric >= 0)
            {
                (_friction, _decay, _bend) = fabric switch
                {
                    0 => (.2f, 2f, .04f),
                    1 => (.46f, 4f, .125f),
                    2 => (.64f, 6f, .45f),
                    _ => (.32f, 3f, .8f)
                };
                Refit();
            }
            GUILayout.Label($"Friction {_friction:F2}    Decay {_decay:F1}    Bend {_bend:F2}");
            GUILayout.Label("Drag: move   |   Shift + click: pin / release");
            GUILayout.Label("Right: orbit   |   Middle: pan   |   Wheel: zoom");
            GUILayout.Label("HUD [H]    Timings [T]");
            GUILayout.EndScrollView();
            GUILayout.EndArea();
            if (_showTimings) DrawTimingsOverlay();
        }

        private void DrawTimingsOverlay()
        {
            static string TimeMs(float ms) => float.IsNaN(ms) ? "—" : $"{ms:F3} ms";
            float panelW = 300f;
            float panelX = Screen.width - panelW - 10f;
            GUI.Box(new Rect(panelX, 10, panelW, 330), "");
            GUILayout.BeginArea(new Rect(panelX + 8, 16, panelW - 16, 318));
            GUILayout.Label("<b>Cloth Pass Timings (1s avg)</b>  [T]");
            if (!_passTimings.SupportsGpuRecorder)
                GUILayout.Label("<size=11>GPU timestamps unavailable on device</size>");

            for (int g = 0; g < _passTimings.Groups.Length; g++)
            {
                var grp = _passTimings.Groups[g];
                bool anyActive = false;
                for (int e = 0; e < grp.Entries.Length; e++)
                    if (grp.Entries[e].DisplayActive) { anyActive = true; break; }
                if (!anyActive) continue;

                GUILayout.Label($"<b>{grp.DisplayName}</b>");
                for (int e = 0; e < grp.Entries.Length; e++)
                {
                    var entry = grp.Entries[e];
                    if (!entry.DisplayActive) continue;
                    string prefix = entry.IsGroupTotal ? "" : "  ";
                    GUILayout.Label($"<size=11>{prefix}{entry.DisplayName}: GPU {TimeMs(_passTimings.GetGpuMs(entry))} | CPU {TimeMs(_passTimings.GetCpuMs(entry))}</size>");
                }
            }
            GUILayout.EndArea();
        }
    }
}

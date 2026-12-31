using System.Collections.Generic;
using System.IO;
using Illusion.Cloth.Painter;
using Illusion.Cloth.Verification;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace Illusion.Cloth.Playground
{
    public sealed class ClothPlaygroundController : MonoBehaviour
    {
        internal readonly struct FabricPreset
        {
            public readonly string Name;
            public readonly float Friction, Decay, Bend;

            public FabricPreset(string name, float friction, float decay, float bend)
            {
                Name = name;
                Friction = friction;
                Decay = decay;
                Bend = bend;
            }
        }

        internal static readonly FabricPreset[] Fabrics =
        {
            new("Silk", .2f, 2f, .05f), new("Cotton", .46f, 4f, .3f), new("Denim", .64f, 6f, .7f)
        };

        const float PinRadius = .0125f;

        public ComputeShader xpbdSolverShader;
        public ComputeShader xpbdPublishShader;
        public Material ghostMaterial;
        public GameObject mannequin;
        public AnimationClip[] motions;
        public PanelSettings panelSettings;
        public VisualTreeAsset layout;
        public ClothPainterResources painterResources;
        public PlaygroundPresetId initialPreset;

        readonly Dictionary<int, Transform> _pins = new();
        PlaygroundPresetRig _rig;
        PlaygroundSimulation _simulation;
        PlaygroundPanel _panel;
        PanelSettings _settings;
        ClothPainter _painter;
        ClothPassTimings _passTimings;
        ClothProfile _profile;
        Camera _cam;
        Material _pinMaterial;
        Vector3 _camTarget;
        float _camDist, _camYaw, _camPitch;
        float _clock, _dragDepth, _legAngle;
        int _drag = -1, _fabric = 1, _motion, _schedule;
        bool _dragSphere, _dragCamera, _reduced = true, _separate = true, _paused, _showReference;
        ReferenceSequence _refSeq;
        GameObject _ghostGo;
        Mesh _ghostMesh;
        Material _ghostMat;

        internal PlaygroundPresetId Scene => _rig.Id;
        internal int Fabric => _fabric;
        internal int PinCount => _pins.Count;
        internal bool Painting => _painter != null;
        internal bool HasReference => _ghostGo;
        internal bool ShowCloth { get; set; } = true;
        internal bool AnimateLeg { get; set; }
        internal bool MoveSphere { get; set; }
        internal float Wind { get; set; }

        internal string Statistics
        {
            get
            {
                float gpu = _passTimings.TotalGpuMs;
                return $"{_simulation.Count} particles, step {_simulation.Steps}"
                    + (float.IsNaN(gpu) ? "" : $"\nGPU {gpu:F2} ms");
            }
        }

        internal float LegAngle
        {
            get => _legAngle;
            set
            {
                _legAngle = value;
                AnimateLeg = false;
                _panel.Refresh();
            }
        }

        internal bool Paused
        {
            get => _paused;
            set
            {
                _paused = value;
                _panel.Refresh();
            }
        }

        internal int Motion
        {
            get => _motion;
            set
            {
                _motion = value;
                _rig.Character?.Play(value);
                _panel.Refresh();
            }
        }

        internal bool Reduce
        {
            set
            {
                _reduced = value;
                Refit();
            }
        }

        internal bool Separate
        {
            set
            {
                _separate = value;
                Refit();
            }
        }

        internal int Schedule
        {
            get => _schedule;
            set
            {
                _schedule = value;
                Refit();
                _panel.Refresh();
            }
        }

        internal float Bend
        {
            get => _profile.BendResponse;
            set
            {
                _fabric = -1;
                Profile = WithMaterial(value, null);
                _panel.Refresh();
            }
        }

        /// <summary>Weights of the current garment. A new profile takes over in the current pose.</summary>
        internal ClothProfile Profile
        {
            get => _profile;
            set
            {
                if (_profile == value) return;
                _profile = value;
                Refit();
            }
        }

        internal bool ShowReference
        {
            get => _showReference;
            set
            {
                _showReference = value;
                if (_ghostGo) _ghostGo.SetActive(value);
                if (value) ResetScene();
            }
        }

        void Start()
        {
            _cam = Camera.main;
            _passTimings = new ClothPassTimings();
            _passTimings.Start();
            _pinMaterial = ClothPlaygroundPresets.CreateSolidMaterial(new Color(.92f, .43f, .22f), .5f);

            _settings = Instantiate(panelSettings);
            var document = gameObject.AddComponent<UIDocument>();
            document.panelSettings = _settings;
            document.visualTreeAsset = layout;
            _panel = new PlaygroundPanel(document.rootVisualElement, this);
            LoadPreset(initialPreset);
        }

        void OnEnable() => RenderPipelineManager.beginContextRendering += Publish;

        void OnDisable() => RenderPipelineManager.beginContextRendering -= Publish;

        void Publish(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (ShowCloth) _simulation?.Publish(context);
        }

        void OnDestroy()
        {
            CloseScene();
            _panel?.Dispose();
            _passTimings?.Dispose();
            Destroy(_settings);
            Destroy(_pinMaterial);
        }

        void CloseScene()
        {
            _painter?.Dispose();
            _painter = null;
            ReleasePins();
            _simulation?.Dispose();
            _simulation = null;
            DestroyGhost();
            _rig?.DestroyOwnedAssets();
        }

        public void LoadPreset(PlaygroundPresetId id)
        {
            CloseScene();
            _rig = ClothPlaygroundPresets.Build(id, transform, mannequin, motions);
            _rig.Character?.Restart(_motion);
            _camTarget = _rig.CameraTarget;
            _camDist = _rig.CameraDistance;
            _camYaw = _rig.CameraAngles.x;
            _camPitch = _rig.CameraAngles.y;
            AnimateLeg = ShowCloth = true;
            MoveSphere = _paused = _showReference = false;
            Wind = id == PlaygroundPresetId.Flag ? 12 : 0;
            _clock = _legAngle = 0;
            if (_fabric < 0) _fabric = 1;
            _profile = null;
            _profile = WithMaterial(Fabrics[_fabric].Bend, Fabrics[_fabric]);
            Refit();
            LoadReference(_rig.ReferenceCaseName);
            UpdateCameraTransform();
            _panel.Refresh();
        }

        internal void SetFabric(int index)
        {
            _fabric = index;
            Profile = WithMaterial(Fabrics[index].Bend, Fabrics[index]);
            _panel.Refresh();
        }

        ClothProfile WithMaterial(float bend, FabricPreset? fabric)
        {
            var samples = new ClothProfile.Vertex[_rig.Freedom.Length];
            for (int i = 0; i < samples.Length; i++)
            {
                float freedom = _profile != null ? _profile[i].Freedom : _rig.Freedom[i];
                samples[i] = fabric is { } f ? new ClothProfile.Vertex(freedom, f.Friction, f.Decay)
                    : new ClothProfile.Vertex(freedom, _profile[i].Friction, _profile[i].Decay, _profile[i].Gap);
            }
            return new ClothProfile(_rig.ClothMesh, samples, _profile?.StretchResponse ?? 1, bend);
        }

        void Refit()
        {
            // The leg-lift skirt starts on a lowered leg.
            if (_rig.LeftThighVisual) _clock = _legAngle = 0;
            _simulation?.Dispose();
            _simulation = null;
            _simulation = new PlaygroundSimulation(_rig, xpbdSolverShader, xpbdPublishShader, _profile, _reduced, _separate,
                _schedule switch { 0 => XpbdSchedule.Realtime, 1 => XpbdSchedule.SmallSteps, _ => XpbdSchedule.Calibrated },
                _legAngle);
            // A pin can name a particle that the new fit no longer has.
            foreach (int vertex in new List<int>(_pins.Keys))
                if (!_simulation.CanPin(vertex)) RemovePin(vertex);
        }

        internal void ResetScene()
        {
            ReleasePins();
            _clock = _legAngle = 0;
            if (_rig.DraggableSphere) _rig.DraggableSphere.position = new Vector3(0, .32f, 0);
            if (_ghostGo) _ghostMesh.vertices = _refSeq.Frames[0];
            _simulation.Reset();
            _panel.Refresh();
        }

        void DestroyGhost()
        {
            _refSeq = null;
            ClothPlaygroundPresets.SafeDestroy(_ghostGo);
            ClothPlaygroundPresets.SafeDestroy(_ghostMesh);
            ClothPlaygroundPresets.DestroyMaterialWithTextures(_ghostMat);
            _ghostGo = null;
            _ghostMesh = null;
            _ghostMat = null;
        }

        void LoadReference(string caseName)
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
            _ghostGo.SetActive(false);
        }

        void Update()
        {
            _passTimings.SampleNow();
            _settings.scale = Mathf.Clamp(Screen.height / 1080f, 1, 2);
            if (_painter != null)
            {
                _painter.Update(_settings.scale);
                if (!_painter.Active)
                {
                    _painter.Dispose();
                    _painter = null;
                    _panel.Refresh();
                }
            }
            if (_painter is not { BlocksKeyboard: true }) HandleKeys();
            HandleCamera();
            HandleCloth();
            if (!_paused) Advance(Mathf.Min(Time.deltaTime, .05f));
            _panel.UpdateReadings();
        }

        void HandleKeys()
        {
            for (int i = 0; i <= (int)PlaygroundPresetId.LegLift; i++)
                if (Input.GetKeyDown(KeyCode.Alpha1 + i)) LoadPreset((PlaygroundPresetId)i);
            if (Input.GetKeyDown(KeyCode.H)) _panel.Toggle();
            if (Input.GetKeyDown(KeyCode.Space)) Paused = !Paused;
            if (Input.GetKeyDown(KeyCode.R)) ResetScene();
            if (Input.GetKeyDown(KeyCode.N)) Step();
        }

        internal void Step()
        {
            Paused = true;
            Advance(XpbdSolver.Interval);
        }

        void Advance(float dt)
        {
            _clock += dt;
            if (AnimateLeg)
                _legAngle = _showReference ? Mathf.SmoothStep(0, 65, (_clock * 60 - 20) / 55)
                    : 34 * (1 - Mathf.Cos(_clock * 1.15f));
            if (MoveSphere && !_dragSphere)
                _rig.DraggableSphere.position = new Vector3(.18f * Mathf.Sin(_clock * 1.5f), .32f, 0);
            _simulation.SetPins(_pins);
            _simulation.Advance(dt, _legAngle, new Vector3(Wind, 0, .4f * Wind * Mathf.Sin(_clock * 4)));
            if (_showReference && _ghostGo)
            {
                _ghostMesh.vertices = _refSeq.Frames[Mathf.Clamp(_simulation.Steps - 1, 0, _refSeq.Frames.Count - 1)];
                _ghostMesh.RecalculateNormals();
            }
        }

        internal void OpenPainter()
        {
            if (_painter != null) return;
            var target = new PlaygroundPaintTarget(this, _rig.Title, _rig.ClothMesh,
                _rig.Character?.Rest ?? _rig.ClothMesh.vertices);
            _painter = new ClothPainter(painterResources, panelSettings, target, 1);
            _painter.Update(_settings.scale);
            _panel.Refresh();
        }

        bool PointerOverUI()
        {
            var pointer = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return _panel.Contains(pointer) || _painter != null && _painter.BlocksPointer(pointer);
        }

        void HandleCloth()
        {
            bool shift = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            if (Input.GetMouseButtonDown(0) && !PointerOverUI()) Grab(_cam.ScreenPointToRay(Input.mousePosition));
            if (_drag < 0 && !_dragSphere) return;

            if (Input.GetMouseButton(0))
            {
                Vector3 mouse = Input.mousePosition;
                mouse.z = _dragDepth;
                var target = _cam.ScreenToWorldPoint(mouse);
                if (_dragSphere)
                {
                    target.y = Mathf.Max(target.y, _rig.SphereRadius + .01f);
                    _rig.DraggableSphere.position = target;
                }
                else _pins[_drag].position = target;
                return;
            }
            if (_drag >= 0 && !shift) RemovePin(_drag);
            _drag = -1;
            _dragSphere = false;
            _panel.Refresh();
        }

        void Grab(Ray ray)
        {
            Vector3 point;
            if (_rig.DraggableSphere && Physics.Raycast(ray, out var hit, 20) && hit.transform == _rig.DraggableSphere)
            {
                _dragSphere = true;
                MoveSphere = false;
                point = _rig.DraggableSphere.position;
            }
            else
            {
                _drag = PickPin(ray);
                if (_drag >= 0) point = _pins[_drag].position;
                else if ((_drag = _simulation.Pick(ray, out point)) >= 0) AddPin(_drag, point);
                else return;
            }
            _dragDepth = _cam.WorldToScreenPoint(point).z;
        }

        int PickPin(Ray ray)
        {
            foreach (var (vertex, marker) in _pins)
                if (Vector3.Cross(ray.direction, marker.position - ray.origin).magnitude < 2 * PinRadius) return vertex;
            return -1;
        }

        void AddPin(int vertex, Vector3 point)
        {
            var marker = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
            Destroy(marker.GetComponent<Collider>());
            // Markers ride on the root bone, so a pinned fold moves with the character.
            marker.SetParent(_rig.ClothRenderer.rootBone, false);
            marker.position = point;
            marker.localScale = Vector3.one * (2 * PinRadius);
            marker.GetComponent<Renderer>().sharedMaterial = _pinMaterial;
            _pins.Add(vertex, marker);
        }

        void RemovePin(int vertex)
        {
            _pins.Remove(vertex, out var marker);
            Destroy(marker.gameObject);
            if (_drag == vertex) _drag = -1;
        }

        internal void ReleasePins()
        {
            foreach (int vertex in new List<int>(_pins.Keys)) RemovePin(vertex);
            _dragSphere = false;
            if (_rig != null) _panel.Refresh();
        }

        void HandleCamera()
        {
            bool orbit = Input.GetMouseButton(1), pan = Input.GetMouseButton(2);
            if (Input.GetMouseButtonDown(1) || Input.GetMouseButtonDown(2)) _dragCamera = !PointerOverUI();
            if (_dragCamera && orbit)
            {
                _camYaw += Input.GetAxis("Mouse X") * 4.5f;
                _camPitch = Mathf.Clamp(_camPitch - Input.GetAxis("Mouse Y") * 3.5f, -10f, 80f);
            }
            else if (_dragCamera && pan)
            {
                float scale = _camDist * .03f;
                _camTarget -= _cam.transform.right * (Input.GetAxis("Mouse X") * scale);
                _camTarget -= _cam.transform.up * (Input.GetAxis("Mouse Y") * scale);
            }
            float scroll = Input.mouseScrollDelta.y;
            if (scroll != 0 && !PointerOverUI()) _camDist = Mathf.Clamp(_camDist * (1 - scroll * .1f), .55f, 6);
            UpdateCameraTransform();
        }

        void UpdateCameraTransform()
        {
            var rotation = Quaternion.Euler(_camPitch, _camYaw, 0);
            _cam.transform.SetPositionAndRotation(_camTarget - rotation * Vector3.forward * _camDist, rotation);
        }
    }
}

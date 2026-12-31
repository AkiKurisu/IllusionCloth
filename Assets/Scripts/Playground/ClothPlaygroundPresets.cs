using System;
using Illusion.Cloth.Verification;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Cloth.Playground
{
    public enum PlaygroundPresetId
    {
        Character,
        Sphere,
        Flag,
        Fold,
        Hang,
        LegLift
    }

    sealed class PlaygroundPresetRig
    {
        public PlaygroundPresetId Id;
        public string Title;
        public string ReferenceCaseName = "";
        public GameObject Root;
        public SkinnedMeshRenderer ClothRenderer;
        public Mesh ClothMesh;
        public float[] Freedom;
        public Vector3 CameraTarget;
        public float CameraDistance;
        public Vector2 CameraAngles;

        public Transform DraggableSphere;
        public float SphereRadius;
        public Transform LeftThighVisual;
        public Vector3 LeftHipPivot;
        public float ThighLength;
        public float LegRadius;
        public CoreCapsuleData[] StaticCapsules = Array.Empty<CoreCapsuleData>();
        public PlaygroundCharacter Character;
        public Material[] Materials;

        public void DestroyOwnedAssets()
        {
            Character?.Dispose();
            foreach (var material in Materials) ClothPlaygroundPresets.DestroyMaterialWithTextures(material);
            ClothPlaygroundPresets.SafeDestroy(ClothMesh);
            ClothPlaygroundPresets.SafeDestroy(Root);
            ClothMesh = null;
            Root = null;
        }
    }

    static class ClothPlaygroundPresets
    {
        public static PlaygroundPresetRig Build(PlaygroundPresetId id, Transform parent, GameObject mannequin,
            AnimationClip[] motions)
        {
            var rig = id switch
            {
                PlaygroundPresetId.Character => BuildCharacter(parent, mannequin, motions),
                PlaygroundPresetId.Sphere => BuildSphereDrape(parent),
                PlaygroundPresetId.Flag => BuildWindFlag(parent),
                PlaygroundPresetId.Fold => BuildSelfCollisionFold(parent),
                PlaygroundPresetId.Hang => BuildSquareHang(parent),
                PlaygroundPresetId.LegLift => BuildSkirtLegLift(parent),
                _ => throw new ArgumentOutOfRangeException(nameof(id))
            };
            // The mannequin's own materials are project assets.
            rig.Materials = rig.Character != null ? new[] { rig.ClothRenderer.sharedMaterial }
                : Array.ConvertAll(rig.Root.GetComponentsInChildren<Renderer>(true), r => r.sharedMaterial);
            return rig;
        }

        private static PlaygroundPresetRig BuildCharacter(Transform parent, GameObject mannequin, AnimationClip[] motions)
        {
            var root = new GameObject("Preset_Character");
            root.transform.SetParent(parent, false);

            var figure = UnityEngine.Object.Instantiate(mannequin, root.transform);
            var bodyRenderer = figure.GetComponentInChildren<SkinnedMeshRenderer>();
            var pelvis = Array.Find(bodyRenderer.bones, b => b.name == "pelvis");
            var body = bodyRenderer.sharedMesh.vertices;
            XpbdPlayback.TransformSamples(body, bodyRenderer.transform.localToWorldMatrix);

            var mesh = PlaygroundMeshes.PleatedSkirt(body, out var freedom);
            var rest = mesh.vertices;
            mesh.bindposes = new[] { pelvis.worldToLocalMatrix };
            var skirt = CreateSkinnedClothObject("Cloth_Skirt", root.transform, mesh, CreateSkirtMaterial(), pelvis);

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.Character,
                Title = "Pleated skirt",
                Root = root,
                ClothRenderer = skirt,
                ClothMesh = mesh,
                Freedom = freedom,
                Character = new PlaygroundCharacter(figure.GetComponent<Animator>(), bodyRenderer, pelvis, motions, rest),
                CameraTarget = new Vector3(0f, .92f, 0f),
                CameraDistance = 2.9f,
                CameraAngles = new Vector2(-28f, 4f)
            };
        }

        private static Material CreateSkirtMaterial()
        {
            const int size = 256;
            var tex = new Texture2D(4, size, TextureFormat.RGBA32, true) { wrapModeU = TextureWrapMode.Repeat, wrapModeV = TextureWrapMode.Clamp };
            var px = new Color[4 * size];
            for (int y = 0; y < size; y++)
            {
                float v = (y + .5f) / size;
                bool stripe = v is > .075f and < .105f or > .135f and < .15f;
                for (int x = 0; x < 4; x++) px[y * 4 + x] = stripe ? new Color(.87f, .85f, .80f) : new Color(.25f, .33f, .44f);
            }
            tex.SetPixels(px);
            tex.Apply(true);
            var mat = CreateSolidMaterial(Color.white, .2f);
            mat.SetTexture("_BaseMap", tex);
            mat.SetFloat("_Cull", (float)CullMode.Off);
            return mat;
        }

        private static Material CreateFabricMaterial(Color tint)
        {
            var mat = CreateSolidMaterial(Color.white, 0.18f);
            mat.name = "Cloth_FabricMat";
            mat.SetTexture("_BaseMap", CreateWovenGridTexture(256, tint));
            mat.SetFloat("_Cull", (float)CullMode.Off);
            return mat;
        }

        public static Material CreateGhostReferenceMaterial(Material template)
        {
            var mat = new Material(template);
            mat.SetTexture("_BaseMap", CreateGhostGridTexture(128));
            return mat;
        }

        public static Material CreateSolidMaterial(Color color, float smoothness)
        {
            var mat = new Material(GraphicsSettings.currentRenderPipeline.defaultMaterial);
            mat.SetColor("_BaseColor", color);
            mat.SetFloat("_Smoothness", smoothness);
            return mat;
        }

        private static PlaygroundPresetRig BuildSquareHang(Transform parent)
        {
            var root = new GameObject("Preset_SquareHang");
            root.transform.SetParent(parent, false);

            const int n = 20;
            Mesh mesh = PlaygroundMeshes.Grid("SquareHang_20x20", n, vertical: true, yOffset: 1.5f);
            var freedom = new float[mesh.vertexCount];
            Array.Fill(freedom, 1f);
            freedom[0] = 0f;
            freedom[n] = 0f;

            var smr = CreateSkinnedClothObject("Cloth_SquareHang", root.transform, mesh, CreateFabricMaterial(new Color(0.92f, 0.86f, 0.78f)));

            CreateVisualCylinder("TopBar", root.transform, new Vector3(-0.55f, 1.52f, 0f), new Vector3(0.55f, 1.52f, 0f), 0.012f, new Color(0.32f, 0.35f, 0.40f));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.Hang,
                Title = "Hanging cloth",
                ReferenceCaseName = "square_hang_20x20",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                CameraTarget = new Vector3(0f, 0.95f, 0f),
                CameraDistance = 2.2f,
                CameraAngles = new Vector2(18f, 10f)
            };
        }

        private static PlaygroundPresetRig BuildSphereDrape(Transform parent)
        {
            var root = new GameObject("Preset_SphereDrape");
            root.transform.SetParent(parent, false);

            const int n = 24;
            Mesh mesh = PlaygroundMeshes.Grid("SphereDrape_24x24", n, vertical: false, yOffset: 0.62f);
            var freedom = new float[mesh.vertexCount];
            Array.Fill(freedom, 1f);

            var smr = CreateSkinnedClothObject("Cloth_SphereDrape", root.transform, mesh, CreateFabricMaterial(new Color(0.66f, 0.43f, 0.38f)));

            var sphereGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphereGo.name = "InteractiveSphere";
            sphereGo.transform.SetParent(root.transform, false);
            sphereGo.transform.position = new Vector3(0f, 0.32f, 0f);
            sphereGo.transform.localScale = Vector3.one * (0.22f * 2f);
            sphereGo.GetComponent<Renderer>().sharedMaterial = CreateSolidMaterial(new Color(0.28f, 0.34f, 0.44f), 0.55f);

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.Sphere,
                Title = "Sphere drape",
                ReferenceCaseName = "sphere_drape_24x24",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                DraggableSphere = sphereGo.transform,
                SphereRadius = 0.22f,
                CameraTarget = new Vector3(0f, 0.34f, 0f),
                CameraDistance = 1.75f,
                CameraAngles = new Vector2(32f, 22f)
            };
        }

        private static PlaygroundPresetRig BuildSkirtLegLift(Transform parent)
        {
            var root = new GameObject("Preset_SkirtLegLift");
            root.transform.SetParent(parent, false);

            Mesh mesh = PlaygroundMeshes.LegLiftSkirt(out var freedom);
            var smr = CreateSkinnedClothObject("Cloth_PleatedSkirt", root.transform, mesh, CreateFabricMaterial(new Color(0.50f, 0.58f, 0.70f)));

            Vector3 pelvisA = new Vector3(0f, 0.88f, 0f);
            Vector3 pelvisB = new Vector3(0f, 1.15f, 0f);
            float pelvisR = 0.095f;
            Vector3 rHip = new Vector3(-0.075f, 0.82f, 0f);
            Vector3 rKnee = new Vector3(-0.075f, 0.38f, 0f);
            Vector3 lHip = new Vector3(0.075f, 0.82f, 0f);
            float thighLen = 0.44f;
            float legR = 0.062f;

            Color bodyColor = new Color(0.66f, 0.65f, 0.62f);
            CreateVisualCapsule("TorsoVisual", root.transform, pelvisA, pelvisB, pelvisR, bodyColor);
            CreateVisualCapsule("RightLegVisual", root.transform, rHip, rKnee, legR, bodyColor);
            var leftLegVis = CreateVisualCapsule("LeftLegVisual", root.transform, lHip, lHip + Vector3.down * thighLen, legR, bodyColor);

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.LegLift,
                Title = "Leg lift",
                ReferenceCaseName = "skirt_leglift_highres",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                LeftThighVisual = leftLegVis.transform,
                LeftHipPivot = lHip,
                ThighLength = thighLen,
                LegRadius = legR,
                StaticCapsules = new[]
                {
                    new CoreCapsuleData { A = pelvisA, RadiusA = pelvisR, B = pelvisB, RadiusB = pelvisR },
                    new CoreCapsuleData { A = rHip, RadiusA = legR, B = rKnee, RadiusB = legR }
                },
                CameraTarget = new Vector3(0f, 0.68f, 0.08f),
                CameraDistance = 1.55f,
                CameraAngles = new Vector2(112f, 12f)
            };
        }

        private static PlaygroundPresetRig BuildSelfCollisionFold(Transform parent)
        {
            var root = new GameObject("Preset_SelfCollisionFold");
            root.transform.SetParent(parent, false);

            Mesh mesh = PlaygroundMeshes.Fold(out var freedom);
            var smr = CreateSkinnedClothObject("Cloth_SelfFold", root.transform, mesh, CreateFabricMaterial(new Color(0.52f, 0.62f, 0.55f)));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.Fold,
                Title = "Falling cloth",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                CameraTarget = new Vector3(0f, 0.25f, 0.12f),
                CameraDistance = 1.6f,
                CameraAngles = new Vector2(45f, 24f)
            };
        }

        private static PlaygroundPresetRig BuildWindFlag(Transform parent)
        {
            var root = new GameObject("Preset_WindFlag");
            root.transform.SetParent(parent, false);

            Mesh mesh = PlaygroundMeshes.Flag(out var freedom);
            var smr = CreateSkinnedClothObject("Cloth_WindFlag", root.transform, mesh, CreateFabricMaterial(new Color(0.38f, 0.52f, 0.68f)));
            CreateVisualCylinder("FlagPole", root.transform, new Vector3(-0.61f, 0.0f, 0f), new Vector3(-0.61f, 1.72f, 0f), 0.018f, new Color(0.45f, 0.47f, 0.52f));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.Flag,
                Title = "Flag in the wind",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                CameraTarget = new Vector3(0.05f, 1.10f, 0f),
                CameraDistance = 2.3f,
                CameraAngles = new Vector2(18f, 10f)
            };
        }

        private static SkinnedMeshRenderer CreateSkinnedClothObject(string name, Transform parent, Mesh mesh, Material mat,
            Transform rootBone = null)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            if (!rootBone)
            {
                rootBone = new GameObject("ClothRootBone").transform;
                rootBone.SetParent(go.transform, false);
            }

            var smr = go.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = new[] { rootBone };
            smr.rootBone = rootBone;
            smr.updateWhenOffscreen = true;
            smr.skinnedMotionVectors = true;
            smr.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            smr.sharedMaterial = mat;
            return smr;
        }

        public static void SafeDestroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        public static void DestroyMaterialWithTextures(Material mat)
        {
            if (mat == null) return;
            SafeDestroy(mat.GetTexture("_BaseMap"));
            SafeDestroy(mat);
        }

        private static GameObject CreateVisualCapsule(string name, Transform parent, Vector3 a, Vector3 b, float radius, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            go.name = name;
            go.transform.SetParent(parent, false);
            SafeDestroy(go.GetComponent<Collider>());
            PositionCapsuleVisual(go.transform, a, b, radius);
            go.GetComponent<Renderer>().sharedMaterial = CreateSolidMaterial(color, 0.35f);
            return go;
        }

        public static void PositionCapsuleVisual(Transform t, Vector3 a, Vector3 b, float radius)
        {
            Vector3 diff = b - a;
            float len = diff.magnitude;
            t.position = 0.5f * (a + b);
            if (len > 1e-5f) t.rotation = Quaternion.FromToRotation(Vector3.up, diff / len);
            t.localScale = new Vector3(radius * 2f, (len + radius * 2f) * 0.5f, radius * 2f);
        }

        private static void CreateVisualCylinder(string name, Transform parent, Vector3 a, Vector3 b, float radius, Color color)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            go.name = name;
            go.transform.SetParent(parent, false);
            SafeDestroy(go.GetComponent<Collider>());
            Vector3 diff = b - a;
            go.transform.position = 0.5f * (a + b);
            if (diff.sqrMagnitude > 1e-6f) go.transform.rotation = Quaternion.FromToRotation(Vector3.up, diff.normalized);
            go.transform.localScale = new Vector3(radius * 2f, diff.magnitude * 0.5f, radius * 2f);
            go.GetComponent<Renderer>().sharedMaterial = CreateSolidMaterial(color, 0.6f);
        }

        private static Texture2D CreateWovenGridTexture(int size, Color tint)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Repeat };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool checker = ((x / 32) + (y / 32)) % 2 == 0;
                bool major = (x % 32) < 2 || (y % 32) < 2;
                bool minor = (x % 8) == 0 || (y % 8) == 0;
                float shade = checker ? 1.0f : 0.90f;
                if (minor) shade *= 0.94f;
                if (major) shade *= 0.72f;
                px[y * size + x] = new Color(tint.r * shade, tint.g * shade, tint.b * shade, 1f);
            }
            tex.SetPixels(px);
            tex.Apply(true);
            return tex;
        }

        private static Texture2D CreateGhostGridTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Repeat };
            var px = new Color[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool line = (x % 16) < 2 || (y % 16) < 2;
                px[y * size + x] = line ? new Color(1f, 1f, 1f, 0.95f) : new Color(0.75f, 0.95f, 1f, 0.30f);
            }
            tex.SetPixels(px);
            tex.Apply(false);
            return tex;
        }
    }
}

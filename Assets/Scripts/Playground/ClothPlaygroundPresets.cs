using System;
using System.Collections.Generic;
using Illusion.Cloth.Verification;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Cloth.Playground
{
    public enum PlaygroundPresetId
    {
        SquareHang = 0,
        SphereDrape = 1,
        SkirtLegLift = 2,
        SelfCollisionFold = 3,
        WindFlag = 4,
        MovingBody = 5
    }

    public sealed class PlaygroundPresetRig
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
        public Transform LeftThighBone;
        public Vector3 LeftHipPivot;
        public float ThighLength;
        public float LegRadius;
        public CoreCapsuleData[] StaticCapsules = Array.Empty<CoreCapsuleData>();
        public SkinnedMeshRenderer LiveBodyRenderer;
        public Mesh BodyMesh;

        public void DestroyOwnedAssets()
        {
            if (Root != null)
            {
                var mats = new HashSet<Material>();
                foreach (var r in Root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r != null && r.sharedMaterial != null)
                        mats.Add(r.sharedMaterial);
                }
                foreach (var m in mats)
                    ClothPlaygroundPresets.DestroyMaterialWithTextures(m);
            }

            ClothPlaygroundPresets.SafeDestroy(ClothMesh);
            ClothPlaygroundPresets.SafeDestroy(BodyMesh);
            ClothPlaygroundPresets.SafeDestroy(Root);
            ClothMesh = null;
            BodyMesh = null;
            Root = null;
        }
    }

    public static class ClothPlaygroundPresets
    {
        public static PlaygroundPresetRig Build(PlaygroundPresetId id, Transform parent, bool highResSkirt = false)
        {
            return id switch
            {
                PlaygroundPresetId.SquareHang => BuildSquareHang(parent),
                PlaygroundPresetId.SphereDrape => BuildSphereDrape(parent),
                PlaygroundPresetId.SkirtLegLift => BuildSkirtLegLift(parent, highResSkirt),
                PlaygroundPresetId.SelfCollisionFold => BuildSelfCollisionFold(parent),
                PlaygroundPresetId.WindFlag => BuildWindFlag(parent),
                PlaygroundPresetId.MovingBody => BuildMovingBody(parent, highResSkirt),
                _ => BuildSquareHang(parent)
            };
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
                Id = PlaygroundPresetId.SquareHang,
                Title = "1. Square Hang (20x20)",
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

            var smr = CreateSkinnedClothObject("Cloth_SphereDrape", root.transform, mesh, CreateFabricMaterial(new Color(0.84f, 0.42f, 0.36f)));

            var sphereGo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            sphereGo.name = "InteractiveSphere";
            sphereGo.transform.SetParent(root.transform, false);
            sphereGo.transform.position = new Vector3(0f, 0.32f, 0f);
            sphereGo.transform.localScale = Vector3.one * (0.22f * 2f);
            sphereGo.GetComponent<Renderer>().sharedMaterial = CreateSolidMaterial(new Color(0.28f, 0.34f, 0.44f), 0.55f);

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.SphereDrape,
                Title = "2. Sphere Drape (24x24)",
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

        private static PlaygroundPresetRig BuildSkirtLegLift(Transform parent, bool highRes)
        {
            var root = new GameObject("Preset_SkirtLegLift");
            root.transform.SetParent(parent, false);

            Mesh mesh = PlaygroundMeshes.PleatedSkirt(highRes ? "SkirtLegLift_64x28" : "SkirtLegLift_32x14", highRes, out var freedom);
            var smr = CreateSkinnedClothObject("Cloth_PleatedSkirt", root.transform, mesh, CreateFabricMaterial(new Color(0.95f, 0.94f, 0.98f)));

            Vector3 pelvisA = new Vector3(0f, 0.88f, 0f);
            Vector3 pelvisB = new Vector3(0f, 1.15f, 0f);
            float pelvisR = 0.095f;
            Vector3 rHip = new Vector3(-0.075f, 0.82f, 0f);
            Vector3 rKnee = new Vector3(-0.075f, 0.38f, 0f);
            Vector3 lHip = new Vector3(0.075f, 0.82f, 0f);
            float thighLen = 0.44f;
            float legR = 0.062f;

            Color bodyColor = new Color(0.82f, 0.68f, 0.62f);
            CreateVisualCapsule("TorsoVisual", root.transform, pelvisA, pelvisB, pelvisR, bodyColor);
            CreateVisualCapsule("RightLegVisual", root.transform, rHip, rKnee, legR, bodyColor);
            var leftLegVis = CreateVisualCapsule("LeftLegVisual", root.transform, lHip, lHip + Vector3.down * thighLen, legR, new Color(0.88f, 0.66f, 0.58f));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.SkirtLegLift,
                Title = highRes ? "3. Pleated Skirt High-Res (1856v)" : "3. Pleated Skirt + Leg Lift (480v)",
                ReferenceCaseName = highRes ? "skirt_leglift_highres" : "skirt_leglift_cylinder",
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
                CameraAngles = new Vector2(48f, 14f)
            };
        }

        private static PlaygroundPresetRig BuildSelfCollisionFold(Transform parent)
        {
            var root = new GameObject("Preset_SelfCollisionFold");
            root.transform.SetParent(parent, false);

            Mesh mesh = PlaygroundMeshes.Fold(out var freedom);
            var smr = CreateSkinnedClothObject("Cloth_SelfFold", root.transform, mesh, CreateFabricMaterial(new Color(0.55f, 0.78f, 0.65f)));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.SelfCollisionFold,
                Title = "4. Self-Collision Floor Fold",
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
            var smr = CreateSkinnedClothObject("Cloth_WindFlag", root.transform, mesh, CreateFabricMaterial(new Color(0.28f, 0.56f, 0.90f)));
            CreateVisualCylinder("FlagPole", root.transform, new Vector3(-0.61f, 0.0f, 0f), new Vector3(-0.61f, 1.72f, 0f), 0.018f, new Color(0.45f, 0.47f, 0.52f));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.WindFlag,
                Title = "5. Wind Flag",
                Root = root,
                ClothRenderer = smr,
                ClothMesh = mesh,
                Freedom = freedom,
                CameraTarget = new Vector3(0.05f, 1.10f, 0f),
                CameraDistance = 2.3f,
                CameraAngles = new Vector2(18f, 10f)
            };
        }

        private static PlaygroundPresetRig BuildMovingBody(Transform parent, bool highRes)
        {
            var root = new GameObject("Preset_MovingBody");
            root.transform.SetParent(parent, false);

            var hips = new GameObject("Hips").transform;
            hips.SetParent(root.transform, false);
            hips.localPosition = new Vector3(0f, 0.88f, 0f);

            var rLeg = new GameObject("RightUpLeg").transform;
            rLeg.SetParent(hips, false);
            rLeg.localPosition = new Vector3(-0.075f, -0.06f, 0f);
            var rKnee = new GameObject("RightKnee").transform;
            rKnee.SetParent(rLeg, false);
            rKnee.localPosition = new Vector3(0f, -0.44f, 0f);

            var lLeg = new GameObject("LeftUpLeg").transform;
            lLeg.SetParent(hips, false);
            lLeg.localPosition = new Vector3(0.075f, -0.06f, 0f);
            var lKnee = new GameObject("LeftKnee").transform;
            lKnee.SetParent(lLeg, false);
            lKnee.localPosition = new Vector3(0f, -0.44f, 0f);

            var spine = new GameObject("Chest").transform;
            spine.SetParent(hips, false);
            spine.localPosition = new Vector3(0f, 0.30f, 0f);

            Transform[] bodyBones = { hips, spine, rLeg, rKnee, lLeg, lKnee };
            Mesh bodyMesh = PlaygroundMeshes.Mannequin(bodyBones);
            var bodyGo = new GameObject("ProceduralSkinnedBody");
            bodyGo.transform.SetParent(root.transform, false);
            var bodySmr = bodyGo.AddComponent<SkinnedMeshRenderer>();
            bodySmr.sharedMesh = bodyMesh;
            bodySmr.bones = bodyBones;
            bodySmr.rootBone = hips;
            bodySmr.updateWhenOffscreen = true;
            bodySmr.sharedMaterial = CreateSolidMaterial(new Color(0.84f, 0.70f, 0.63f), 0.35f);

            Mesh skirtMesh = PlaygroundMeshes.PleatedSkirt(highRes ? "Skirt_MovingBody_64x28" : "Skirt_MovingBody_32x14", highRes, out var freedom);
            var clothSmr = CreateSkinnedClothObject("Cloth_MovingBodySkirt", root.transform, skirtMesh, CreateFabricMaterial(new Color(0.96f, 0.90f, 0.96f)));

            return new PlaygroundPresetRig
            {
                Id = PlaygroundPresetId.MovingBody,
                Title = "6. Moving Skinned Body",
                Root = root,
                ClothRenderer = clothSmr,
                ClothMesh = skirtMesh,
                Freedom = freedom,
                LeftThighBone = lLeg,
                LiveBodyRenderer = bodySmr,
                BodyMesh = bodyMesh,
                CameraTarget = new Vector3(0f, 0.72f, 0.08f),
                CameraDistance = 1.65f,
                CameraAngles = new Vector2(46f, 14f)
            };
        }

        private static SkinnedMeshRenderer CreateSkinnedClothObject(string name, Transform parent, Mesh mesh, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rootBone = new GameObject("ClothRootBone").transform;
            rootBone.SetParent(go.transform, false);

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

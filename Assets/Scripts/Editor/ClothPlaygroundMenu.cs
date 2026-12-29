using System.IO;
using Illusion.Cloth.Playground;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Illusion.Cloth.Verification.Editor
{
    public static class ClothPlaygroundMenu
    {
        public const string PlaygroundScenePath = "Assets/Scenes/ClothPlayground.unity";

        [MenuItem("Tools/Illusion Cloth/Open Interactive Playground", priority = 1)]
        public static void OpenOrCreatePlayground()
        {
            if (EditorApplication.isPlaying)
            {
                EditorUtility.DisplayDialog("Illusion Cloth", "Exit Play Mode before switching to the Playground scene.", "OK");
                return;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            if (File.Exists(PlaygroundScenePath))
            {
                EditorSceneManager.OpenScene(PlaygroundScenePath);
                return;
            }

            CreatePlaygroundSceneAsset();
        }

        [MenuItem("Tools/Illusion Cloth/Rebuild Interactive Playground Scene", priority = 2)]
        public static void RebuildPlaygroundScene()
        {
            if (EditorApplication.isPlaying) return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
            CreatePlaygroundSceneAsset();
        }

        static void CreatePlaygroundSceneAsset()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera") { tag = "MainCamera" };
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.11f, 0.12f, 0.15f, 1f);
            cam.nearClipPlane = 0.05f;
            cam.farClipPlane = 100f;
            cam.fieldOfView = 42f;
            camGo.transform.position = new Vector3(1.1f, 1.15f, 1.35f);
            camGo.transform.LookAt(new Vector3(0f, 0.7f, 0f));

            var keyGo = new GameObject("Key Light");
            var key = keyGo.AddComponent<Light>();
            key.type = LightType.Directional;
            key.intensity = 1.6f;
            key.color = new Color(1.0f, 0.97f, 0.93f);
            key.shadows = LightShadows.Soft;
            keyGo.transform.rotation = Quaternion.Euler(46f, -35f, 0f);

            var fillGo = new GameObject("Fill Light");
            var fill = fillGo.AddComponent<Light>();
            fill.type = LightType.Directional;
            fill.intensity = 0.55f;
            fill.color = new Color(0.72f, 0.84f, 1.0f);
            fill.shadows = LightShadows.None;
            fillGo.transform.rotation = Quaternion.Euler(22f, 145f, 0f);

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "PlaygroundFloor";
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(1.2f, 1f, 1.2f);
            floor.GetComponent<Renderer>().sharedMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Floor.mat");

            var ctrlGo = new GameObject("ClothPlayground");
            var ctrl = ctrlGo.AddComponent<ClothPlaygroundController>();
            ctrl.xpbdSolverShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.kurisu.illusion-cloth/Shaders/Xpbd/ClothXpbd.compute");
            ctrl.xpbdPublishShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.kurisu.illusion-cloth/Shaders/Xpbd/XpbdPublish.compute");
            ctrl.ghostMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/Reference.mat");
            ctrl.initialPreset = PlaygroundPresetId.SkirtLegLift;

            Directory.CreateDirectory(Path.GetDirectoryName(PlaygroundScenePath));
            EditorSceneManager.SaveScene(scene, PlaygroundScenePath);
        }
    }
}

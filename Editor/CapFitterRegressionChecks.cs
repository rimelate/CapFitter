using System;
using System.Collections.Generic;
using System.Linq;
using nadena.dev.modular_avatar.core;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    /// <summary>Isolated fixtures; never edits or saves the user's avatar or scene.</summary>
    public static class CapFitterRegressionChecks
    {
        private static int checks;

        [MenuItem("Tools/rimerime/CapFitter/Run regression checks")]
        public static void Run() => RunBatch();

        public static void RunBatch()
        {
            checks = 0;
            GameObject root = null;
            var meshes = new List<Mesh>();
            try
            {
                root = new GameObject("CapFitterRegressionRoot") { hideFlags = HideFlags.HideAndDontSave };
                root.AddComponent<Animator>();
                TestPose(root);
                var hairA = MakeHair(root, "HairA", meshes);
                var hairB = MakeHair(root, "HairB", meshes);
                TestScaledGeometry(root, hairA);
                TestDiagnostics(root, hairA);
                TestPreview(root, hairA, hairB);
                TestNamesAndDefaults(root);
                TestMenuModes(root);
                TestPhysBoneSplit(root, meshes);
                Debug.Log($"CapFitter regression checks passed ({checks} checks).");
            }
            finally
            {
                if (root != null)
                {
                    RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
                    UnityEngine.Object.DestroyImmediate(root);
                }
                foreach (Mesh mesh in meshes.Where(m => m != null)) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        // Used only in the disposable batch project. Never available as a menu action in a user's project.
        public static void RunSaveCycleBatch()
        {
            if (!Application.isBatchMode || !Application.dataPath.Replace('\\', '/').EndsWith("/CapFitter-Unity-regression/Assets"))
                throw new InvalidOperationException("Save-cycle checks require the disposable regression project.");
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            var meshes = new List<Mesh>();
            var root = new GameObject("SavedRegressionRoot");
            root.AddComponent<Animator>();
            var renderer = MakeHair(root, "SavedHair", meshes);
            var builder = MakeBuilder(root, "SavedCap");
            foreach (Transform child in root.GetComponentsInChildren<Transform>()) child.gameObject.hideFlags = HideFlags.None;
            string suffix = Guid.NewGuid().ToString("N");
            string meshPath = "Assets/RegressionMesh_" + suffix + ".asset";
            string scenePath = "Assets/RegressionScene_" + suffix + ".unity";
            meshes[0].hideFlags = HideFlags.None;
            AssetDatabase.CreateAsset(meshes[0], meshPath);
            builder.targetRenderers.Add(renderer);
            builder.editPreviewEnabled = true;
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            renderer.SetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(builder.blendShapeName), 65);
            if (!EditorSceneManager.SaveScene(root.scene, scenePath)) throw new InvalidOperationException("Fixture save failed");
            EditorApplication.delayCall += () =>
            {
                try
                {
                    Check(renderer.sharedMesh != meshes[0], "sceneSaved restores preview automatically");
                    Check(Mathf.Abs(renderer.GetBlendShapeWeight(renderer.sharedMesh.GetBlendShapeIndex(builder.blendShapeName)) - 65) < .01f,
                        "sceneSaved restores authored weight");
                    RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
                    EditorSceneManager.OpenScene(scenePath);
                    EditorApplication.delayCall += () =>
                    {
                        try
                        {
                            var loaded = UnityEngine.Object.FindObjectOfType<RimeRimeCapFitter>();
                            var hair = loaded.targetRenderers[0];
                            Check(loaded.editPreviewEnabled && hair.sharedMesh != AssetDatabase.LoadAssetAtPath<Mesh>(meshPath),
                                "sceneOpened restores preview automatically");
                            int index = hair.sharedMesh.GetBlendShapeIndex(loaded.blendShapeName);
                            Check(index >= 0 && Mathf.Abs(hair.GetBlendShapeWeight(index) - 65) < .01f,
                                "sceneOpened restores serialized preview weight");
                            Debug.Log("CapFitter scene save/reopen checks passed (4 checks).");
                            EditorApplication.Exit(0);
                        }
                        catch (Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
                    };
                }
                catch (Exception e) { Debug.LogException(e); EditorApplication.Exit(1); }
            };
        }

        private static GameObject Child(GameObject root, string name)
        {
            var child = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            child.transform.SetParent(root.transform, false);
            return child;
        }

        private static SkinnedMeshRenderer MakeHair(GameObject root, string name, List<Mesh> meshes)
        {
            GameObject bone = Child(root, name + "Bone");
            GameObject hair = Child(root, name);
            var renderer = hair.AddComponent<SkinnedMeshRenderer>();
            var mesh = new Mesh { name = name + "Original", hideFlags = HideFlags.HideAndDontSave };
            meshes.Add(mesh);
            mesh.vertices = new[] { new Vector3(-.1f, 0, 0), new Vector3(.1f, 0, 0), new Vector3(0, .02f, .1f) };
            mesh.triangles = new[] { 0, 1, 2 };
            mesh.bindposes = new[] { bone.transform.worldToLocalMatrix * hair.transform.localToWorldMatrix };
            mesh.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
            mesh.AddBlendShapeFrame("Existing", 100, new Vector3[3], new Vector3[3], new Vector3[3]);
            renderer.bones = new[] { bone.transform };
            renderer.rootBone = bone.transform;
            renderer.sharedMesh = mesh;
            return renderer;
        }

        private static RimeRimeCapFitter MakeBuilder(GameObject root, string name)
        {
            var builder = Child(root, name).AddComponent<RimeRimeCapFitter>();
            builder.targetRenderers = new List<SkinnedMeshRenderer>();
            builder.blendShapeName = name;
            builder.SetCylinderWorldPose(root.transform.position, root.transform.rotation);
            builder.height = .4f;
            builder.radius = .08f;
            return builder;
        }

        private static void TestPose(GameObject root)
        {
            var builder = MakeBuilder(root, "Pose");
            builder.transform.localPosition = new Vector3(1, 2, 3);
            builder.transform.localRotation = Quaternion.Euler(10, 20, 30);
            Vector3 originalPosition = new Vector3(2, 3, 4);
            Quaternion originalRotation = Quaternion.Euler(20, 40, 50);
            builder.cylinderPosition = originalPosition;
            builder.cylinderEuler = originalRotation.eulerAngles;
            builder.cylinderPositionSet = true;
            builder.cylinderCoordinatesVersion = 0;
            builder.EnsureCylinderCoordinates();
            Check(Vector3.Distance(builder.CylinderWorldPosition, originalPosition) < .0001f, "legacy position preserved");
            Check(Quaternion.Angle(Quaternion.Euler(builder.CylinderWorldEuler), originalRotation) < .05f, "legacy rotation preserved");
            Vector3 localPosition = builder.cylinderLocalPosition;
            Quaternion localRotation = Quaternion.Euler(builder.cylinderLocalEuler);
            float radius = builder.radius, height = builder.height;
            root.transform.position = new Vector3(4, 1, -2);
            root.transform.rotation = Quaternion.Euler(5, 30, 8);
            Check(Vector3.Distance(builder.CylinderWorldPosition, builder.transform.TransformPoint(localPosition)) < .0001f,
                "cylinder follows parent translation and rotation");
            Check(Vector3.Distance(builder.CylinderWorldPosition, originalPosition) > .1f, "world cylinder actually moved");
            Check(Quaternion.Angle(Quaternion.Euler(builder.CylinderWorldEuler), builder.transform.rotation * localRotation) < .05f,
                "cylinder rotation follows parent");
            Check(builder.radius == radius && builder.height == height, "dimensions preserve world units");
            builder.SetCylinderWorldPose(Vector3.one, Quaternion.Euler(1, 2, 3));
            Check(Vector3.Distance(builder.CylinderWorldPosition, Vector3.one) < .0001f, "world pose setter");
            UnityEngine.Object.DestroyImmediate(builder.gameObject);
            root.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        }

        private static void TestPreview(GameObject root, SkinnedMeshRenderer hairA, SkinnedMeshRenderer hairB)
        {
            Mesh originalA = hairA.sharedMesh, originalB = hairB.sharedMesh;
            var builder = MakeBuilder(root, "Cap_A");
            builder.targetRenderers.Add(hairA);
            builder.editPreviewEnabled = true;
            hairA.SetBlendShapeWeight(0, 23);
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            int index = hairA.sharedMesh.GetBlendShapeIndex("Cap_A");
            Check(index >= 0 && hairA.sharedMesh != originalA, "preview generates requested shape");
            Check(RimeRimeCapFitterBuildHelpers.CountChangedVertices(hairA.sharedMesh, "Cap_A") > 0, "fixture really deforms");
            hairA.SetBlendShapeWeight(index, 65);
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
            Check(hairA.sharedMesh == originalA, "clear restores original");
            Check(Mathf.Abs(hairA.GetBlendShapeWeight(0) - 23) < .01f, "unrelated blendshape weight preserved");
            // Same clear/rebuild boundary used for scene saving and assembly reload.
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            Check(Mathf.Abs(hairA.GetBlendShapeWeight(hairA.sharedMesh.GetBlendShapeIndex("Cap_A")) - 65) < .01f,
                "authored preview weight survives restore");
            builder.targetRenderers.Add(hairB);
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            Check(hairA.sharedMesh != null && hairB.sharedMesh != null, "adding second target preserves both meshes");
            builder.targetRenderers.Reverse();
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
            Check(hairA.sharedMesh == originalA && hairB.sharedMesh == originalB, "reordered targets restore corresponding originals");
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            builder.targetRenderers.Remove(hairA);
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            Check(hairA.sharedMesh == originalA && hairB.sharedMesh != originalB, "removed target restored while retained target previews");
            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(builder, "Regression target list undo");
            builder.targetRenderers.Add(hairA);
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            Undo.PerformUndo();
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
            Check(!builder.targetRenderers.Contains(hairA) && hairA.sharedMesh == originalA && hairB.sharedMesh == originalB,
                "undo target changes restores correct originals");
            Undo.ClearUndo(builder);
            var second = MakeBuilder(root, "Cap_B");
            second.targetRenderers.Add(hairB);
            second.editPreviewEnabled = true;
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            Check(hairB.sharedMesh.GetBlendShapeIndex("Cap_A") >= 0 && hairB.sharedMesh.GetBlendShapeIndex("Cap_B") >= 0,
                "multiple hats retain both preview shapes");
            int secondIndex = hairB.sharedMesh.GetBlendShapeIndex("Cap_B");
            var expectedDeltas = new Vector3[hairB.sharedMesh.vertexCount];
            hairB.sharedMesh.GetBlendShapeFrameVertices(secondIndex, 0, expectedDeltas, null, null);
            hairB.SetBlendShapeWeight(hairB.sharedMesh.GetBlendShapeIndex("Cap_A"), 100);
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(root, false);
            var actualDeltas = new Vector3[hairB.sharedMesh.vertexCount];
            hairB.sharedMesh.GetBlendShapeFrameVertices(hairB.sharedMesh.GetBlendShapeIndex("Cap_B"), 0, actualDeltas, null, null);
            Check(expectedDeltas.Zip(actualDeltas, (expected, actual) => Vector3.Distance(expected, actual)).All(distance => distance < 1e-5f),
                "second hat deformation is independent of first hat weight");
            GameObject buildClone = UnityEngine.Object.Instantiate(root);
            Mesh liveMesh = hairB.sharedMesh;
            try
            {
                RimeRimeCapFitterBuildHelpers.ClearEditPreview(buildClone, false);
                Check(liveMesh != null && hairB.sharedMesh == liveMesh,
                    "clearing a build clone leaves the editor preview intact");
            }
            finally { UnityEngine.Object.DestroyImmediate(buildClone); }
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(root, false);
            Check(hairB.sharedMesh == originalB, "multiple hats unwind to original");
            builder.editPreviewEnabled = second.editPreviewEnabled = false;
        }

        private static void TestDiagnostics(GameObject root, SkinnedMeshRenderer renderer)
        {
            Mesh original = renderer.sharedMesh;
            float originalWeight = renderer.GetBlendShapeWeight(0);
            // Make the synthetic fixture exercise the material-slot mask path.
            original.uv = Enumerable.Repeat(Vector2.zero, original.vertexCount).ToArray();
            Vector3 cylinder = renderer.transform.position - Vector3.up * 10f;
            var diagnostics = new CapFitterMeshDiagnostics();
            Mesh above = null;
            Texture2D black = null;
            try
            {
                above = RimeRimeCapFitterBuildHelpers.BuildMesh(
                    renderer, original, "DiagnosticsAbove", cylinder, Vector3.zero,
                    .2f, .4f, .5f, BlendShapeMode.Shrink, null, null, null, diagnostics);
                Check(diagnostics.Visited == original.vertexCount, "diagnostics visits every vertex");
                Check(diagnostics.Rejections[(int)CapCylinderRejection.AboveTop] == original.vertexCount,
                    "above-cylinder vertices have explicit rejection reason");
                Check(diagnostics.Changed == 0 && RimeRimeCapFitterBuildHelpers.CountChangedVertices(above, "DiagnosticsAbove") == 0,
                    "above-cylinder case reports zero changed vertices");
                Check(diagnostics.Accounted == diagnostics.Visited, "above-cylinder diagnostics account for every vertex");

                black = new Texture2D(1, 1, TextureFormat.RGBA32, false) { name = "DiagnosticsBlackMask" };
                black.SetPixel(0, 0, Color.black);
                black.Apply();
                var maskedDiagnostics = new CapFitterMeshDiagnostics();
                Mesh masked = null;
                try
                {
                    masked = RimeRimeCapFitterBuildHelpers.BuildMesh(
                        renderer, original, "DiagnosticsMask", renderer.transform.position + Vector3.up * .05f,
                        Vector3.zero, .2f, .4f, .5f, BlendShapeMode.Shrink, null, new[] { black }, null, maskedDiagnostics);
                    Check(maskedDiagnostics.MaskExcluded == original.vertexCount && maskedDiagnostics.Changed == 0,
                        "black mask is distinguished from geometric zero result");
                    Check(RimeRimeCapFitterBuildHelpers.CountChangedVertices(masked, "DiagnosticsMask") == 0,
                        "black mask produces zero changed vertices");
                    Check(maskedDiagnostics.Accounted == maskedDiagnostics.Visited, "mask diagnostics account for every vertex");
                }
                finally { if (masked != null) UnityEngine.Object.DestroyImmediate(masked); }

                var positiveDiagnostics = new CapFitterMeshDiagnostics();
                Mesh baseline = null;
                Mesh positive = null;
                try
                {
                    baseline = RimeRimeCapFitterBuildHelpers.BuildMesh(
                        renderer, original, "DiagnosticsBaseline", renderer.transform.position + Vector3.up * .05f,
                        Vector3.zero, .2f, .4f, .5f, BlendShapeMode.Shrink, null, null, null);
                    positive = RimeRimeCapFitterBuildHelpers.BuildMesh(
                        renderer, original, "DiagnosticsPositive", renderer.transform.position + Vector3.up * .05f,
                        Vector3.zero, .2f, .4f, .5f, BlendShapeMode.Shrink, null, null, null, positiveDiagnostics);
                    int changed = RimeRimeCapFitterBuildHelpers.CountChangedVertices(positive, "DiagnosticsPositive");
                    Check(changed > 0 && positiveDiagnostics.Changed == changed,
                        "positive diagnostics changed count matches blendshape deltas");
                    Check(positiveDiagnostics.Accounted == positiveDiagnostics.Visited,
                        "positive diagnostics account for every vertex");
                    var expected = new Vector3[baseline.vertexCount];
                    var actual = new Vector3[positive.vertexCount];
                    baseline.GetBlendShapeFrameVertices(baseline.GetBlendShapeIndex("DiagnosticsBaseline"), 0, expected, null, null);
                    positive.GetBlendShapeFrameVertices(positive.GetBlendShapeIndex("DiagnosticsPositive"), 0, actual, null, null);
                    Check(expected.Zip(actual, (a, b) => Vector3.Distance(a, b)).All(d => d < 1e-6f),
                        "diagnostics do not change positive blendshape deltas");
                }
                finally
                {
                    if (baseline != null) UnityEngine.Object.DestroyImmediate(baseline);
                    if (positive != null) UnityEngine.Object.DestroyImmediate(positive);
                }
            }
            finally
            {
                if (above != null) UnityEngine.Object.DestroyImmediate(above);
                if (black != null) UnityEngine.Object.DestroyImmediate(black);
                Check(renderer.sharedMesh == original, "diagnostics preserve original shared mesh");
                Check(Mathf.Abs(renderer.GetBlendShapeWeight(0) - originalWeight) < .01f,
                    "diagnostics preserve blendshape weights");
            }
        }

        private static void TestScaledGeometry(GameObject root, SkinnedMeshRenderer unused)
        {
            foreach (Vector3 scale in new[] { Vector3.one, Vector3.one * .01f, Vector3.one * 100f, new Vector3(1f, .01f, 100f) })
            {
                GameObject fixture = Child(root, "ScaleFixture");
                Mesh source = null, generated = null;
                try
                {
                    fixture.transform.SetPositionAndRotation(new Vector3(1.2f, -.7f, 2.4f), Quaternion.Euler(17, -28, 11));
                    fixture.transform.localScale = new Vector3(1.7f, .63f, 1.25f);
                    var hair = Child(fixture, "ScaledHair");
                    var bone = Child(fixture, "ScaledBone").transform;
                    hair.transform.localPosition = new Vector3(.3f, .4f, -.2f);
                    hair.transform.localRotation = Quaternion.Euler(-90, 23, -13);
                    hair.transform.localScale = scale;
                    bone.localPosition = hair.transform.localPosition;
                    bone.localRotation = hair.transform.localRotation;
                    bone.localScale = scale;
                    var renderer = hair.AddComponent<SkinnedMeshRenderer>();
                    Vector3 center = hair.transform.position;
                    Vector3[] points = { center + new Vector3(-.04f, 0, 0), center + new Vector3(.04f, 0, 0), center + new Vector3(0, .03f, .02f) };
                    source = new Mesh { name = "ScaledFixtureMesh" };
                    source.vertices = points.Select(hair.transform.InverseTransformPoint).ToArray();
                    source.triangles = new[] { 0, 1, 2 };
                    source.bindposes = new[] { bone.worldToLocalMatrix * hair.transform.localToWorldMatrix };
                    source.boneWeights = Enumerable.Repeat(new BoneWeight { boneIndex0 = 0, weight0 = 1 }, 3).ToArray();
                    Vector3[] shape = Enumerable.Repeat(hair.transform.InverseTransformVector(new Vector3(.002f, .001f, 0)), 3).ToArray();
                    source.AddBlendShapeFrame("Authored", 100, shape, new Vector3[3], new Vector3[3]);
                    renderer.sharedMesh = source;
                    renderer.bones = new[] { bone };
                    renderer.rootBone = bone;
                    renderer.SetBlendShapeWeight(0, 37);
                    bone.position += new Vector3(.01f, .02f, -.01f);
                    Matrix4x4 meshToWorld = bone.localToWorldMatrix * source.bindposes[0];
                    Vector3[] expected = source.vertices.Select((v, i) => meshToWorld.MultiplyPoint3x4(v + shape[i] * .37f)).ToArray();
                    Vector3[] actual = RimeRimeFitterGeometry.GetCurrentDeformedVertices(renderer, source)
                        .Select(hair.transform.TransformPoint).ToArray();
                    Check(expected.Zip(actual, Vector3.Distance).All(d => d < .0002f), "scaled bake matches bone skinning: " + scale);
                    var diagnostic = new CapFitterMeshDiagnostics();
                    generated = RimeRimeCapFitterBuildHelpers.BuildMesh(renderer, source, "ScaleFit", center, Vector3.zero,
                        .1f, .4f, 1, diagnostics: diagnostic);
                    var deltas = new Vector3[3];
                    generated.GetBlendShapeFrameVertices(generated.GetBlendShapeIndex("ScaleFit"), 0, deltas, null, null);
                    for (int i = 0; i < 3; i++)
                    {
                        Vector3 actualShift = meshToWorld.MultiplyVector(deltas[i]);
                        Vector3 desiredShift = (center - expected[i]) * .98f;
                        Check(Vector3.Distance(actualShift, desiredShift) < .0002f, "world deformation magnitude preserved: " + scale);
                    }
                    Check(diagnostic.Changed == 3, "all scaled fixture vertices deform: " + scale);
                    Check(renderer.sharedMesh == source && Mathf.Abs(renderer.GetBlendShapeWeight(0) - 37) < .001f,
                        "scaled bake preserves source mesh and authored shape weight");
                }
                finally
                {
                    UnityEngine.Object.DestroyImmediate(fixture);
                    if (generated != null) UnityEngine.Object.DestroyImmediate(generated);
                    if (source != null) UnityEngine.Object.DestroyImmediate(source);
                }
            }
        }
        private static void TestNamesAndDefaults(GameObject root)
        {
            var first = MakeBuilder(root, "NameA");
            var second = MakeBuilder(root, "NameB");
            CapFitterConfiguration.EnsureNames(first);
            CapFitterConfiguration.EnsureNames(second);
            Check(first.parameterName != second.parameterName, "new hats use distinct parameters");
            string shape = first.blendShapeName, parameter = first.parameterName;
            first.menuLabel = "Renamed menu";
            CapFitterConfiguration.EnsureNames(first);
            Check(first.blendShapeName == shape && first.parameterName == parameter, "display rename preserves bindings");
            first.namingVersion = 0;
            first.parameterName = "Hat_Fit";
            CapFitterConfiguration.EnsureNames(first);
            Check(first.parameterName != "Hat_Fit" && first.blendShapeName == shape, "legacy migration preserves external shape name");
            second.generatedIdentity = first.generatedIdentity;
            CapFitterConfiguration.EnsureNames(second);
            Check(first.generatedIdentity != second.generatedIdentity && first.parameterName != second.parameterName,
                "copied identity gets a separate parameter");
            GameObject toggle = Child(root, "SyntheticToggle");
            first.generatedToggleObject = toggle;
            var item = toggle.AddComponent<ModularAvatarMenuItem>();
            item.Control = new VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control
            {
                parameter = new VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionsMenu.Control.Parameter { name = first.parameterName }
            };
            var parameters = toggle.AddComponent<ModularAvatarParameters>();
            parameters.parameters = new List<ParameterConfig>
            {
                new ParameterConfig { nameOrPrefix = first.parameterName, defaultValue = 0 },
                new ParameterConfig { nameOrPrefix = "Unrelated", defaultValue = .5f }
            };
            first.toggleDefaultOn = true;
            CapFitterConfiguration.SyncGeneratedToggleSettings(first, false);
            Check(item.isDefault && item.Control.name == first.menuLabel, "generated menu mirrors label and default");
            Check(parameters.parameters[0].defaultValue == 1 && parameters.parameters[0].hasExplicitDefaultValue,
                "MA parameter default updated");
            Check(parameters.parameters[1].defaultValue == .5f, "unrelated MA parameter preserved");
        }

        private static void TestMenuModes(GameObject root)
        {
            var builder = MakeBuilder(root, "MenuModes");
            Check(builder.EffectiveMenuMode == CapFitterMenuMode.AlwaysOn && builder.InitialFitWeight == 100f,
                "legacy setup without a menu keeps fitting enabled");
            builder.editPreviewEnabled = true;
            Check(builder.EffectiveMenuMode == CapFitterMenuMode.Custom && builder.InitialFitWeight == 100f,
                "legacy external authoring preserves its initial weight");
            CapFitterConfiguration.EnsureNames(builder);
            builder.editPreviewEnabled = false;
            Check(builder.EffectiveMenuMode == CapFitterMenuMode.Custom && builder.InitialFitWeight == 100f,
                "migrated custom method stays selected when authoring preview is disabled");
            builder.menuMode = CapFitterMenuMode.Custom;
            builder.toggleDefaultOn = false;
            Check(builder.InitialFitWeight == 0f, "custom menu can start with fitting off");
            builder.toggleDefaultOn = true;
            Check(builder.InitialFitWeight == 100f, "custom menu can start with fitting on");
            builder.menuMode = CapFitterMenuMode.AlwaysOn;
            builder.toggleDefaultOn = false;
            Check(builder.InitialFitWeight == 100f, "always visible ignores an old menu default");
            builder.generatedToggleObject = Child(root, "ExistingMenu");
            Check(builder.EffectiveMenuMode == CapFitterMenuMode.ModularAvatar && builder.InitialFitWeight == 0f,
                "an existing MA menu keeps the method locked to MA and honors its default");
            UnityEngine.Object.DestroyImmediate(builder.generatedToggleObject);
            builder.menuMode = CapFitterMenuMode.ModularAvatar;
            Check(builder.InitialFitWeight == 100f, "an ungenerated MA menu keeps fitting enabled");
        }

        private static GameObject Bone(GameObject parent, string name, Vector3 worldPosition)
        {
            GameObject bone = Child(parent, name);
            bone.transform.position = worldPosition;
            return bone;
        }

        private static void TestPhysBoneSplit(GameObject root, List<Mesh> meshes)
        {
            // 円柱は原点中心・高さ0.4（底面 y=-0.2）・半径0.08。
            GameObject avatar = Child(root, "PhysBoneAvatar");
            var builder = MakeBuilder(avatar, "PhysBoneCap");

            GameObject hairRoot = Bone(avatar, "HairRoot", new Vector3(0, .1f, 0));
            GameObject l1 = Bone(hairRoot, "L1", new Vector3(-.03f, 0, 0));
            GameObject l2 = Bone(l1, "L2", new Vector3(-.04f, -.15f, 0));
            GameObject l3 = Bone(l2, "L3", new Vector3(-.05f, -.3f, 0));
            GameObject l4 = Bone(l3, "L4", new Vector3(-.05f, -.45f, 0));
            GameObject r1 = Bone(hairRoot, "R1", new Vector3(.03f, 0, 0));
            GameObject r2 = Bone(r1, "R2", new Vector3(.04f, -.25f, 0));
            GameObject m1 = Bone(hairRoot, "M1", new Vector3(0, -.1f, .02f));
            GameObject ma = Bone(m1, "Ma", new Vector3(-.01f, -.3f, 0));
            GameObject mb = Bone(m1, "Mb", new Vector3(.01f, -.3f, 0));
            GameObject mc = Bone(m1, "Mc", new Vector3(0, -.12f, .03f));
            GameObject hairRoot2 = Bone(avatar, "HairRoot2", new Vector3(.02f, .1f, .02f));
            GameObject s1 = Bone(hairRoot2, "S1", new Vector3(.02f, -.3f, 0));
            GameObject ear = Bone(avatar, "Ear", new Vector3(.05f, 0, 0));
            Bone(ear, "EarTip", new Vector3(.05f, -.3f, 0));
            GameObject lower = Bone(avatar, "Lower", new Vector3(0, -.5f, 0));
            Bone(lower, "LowerTip", new Vector3(0, -.6f, 0));

            Transform[] weighted = { l2.transform, l3.transform, l4.transform, r2.transform, ma.transform, mb.transform, s1.transform, lower.transform };
            GameObject hair = Child(avatar, "SplitHair");
            var renderer = hair.AddComponent<SkinnedMeshRenderer>();
            var mesh = new Mesh { name = "SplitHair", hideFlags = HideFlags.HideAndDontSave };
            meshes.Add(mesh);
            mesh.vertices = weighted.Select(t => t.position).ToArray();
            mesh.bindposes = weighted.Select(t => t.worldToLocalMatrix * hair.transform.localToWorldMatrix).ToArray();
            mesh.boneWeights = weighted.Select((_, i) => new BoneWeight { boneIndex0 = i, weight0 = 1 }).ToArray();
            renderer.bones = weighted;
            renderer.sharedMesh = mesh;
            builder.targetRenderers.Add(renderer);

            var pbA = hairRoot.AddComponent<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();
            pbA.pullCurve = AnimationCurve.Linear(0, 0, 1, 1);
            GameObject shared = Child(avatar, "SharedPhysBones");
            var pbB = shared.AddComponent<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();
            pbB.rootTransform = hairRoot2.transform;
            var pbEar = shared.AddComponent<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();
            pbEar.rootTransform = ear.transform;
            var pbLower = lower.AddComponent<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();

            List<PhysBoneSplitPlan> plans = CapFitterPhysBoneSplitter.Analyze(builder, new[] { renderer }, avatar.transform);
            Check(plans.Count == 2, "only weighted physbones starting inside the hat are split");
            PhysBoneSplitPlan planA = plans.Single(p => p.Source == pbA);
            Check(planA.Groups.Count == 3, "each branch leaving the hat gets a hat-on physbone");
            Check(new HashSet<Transform>(planA.Groups.SelectMany(g => g.Starts)).SetEquals(new[] { l3.transform, r2.transform, ma.transform, mb.transform }),
                "split starts at the first joint below the hat");
            PhysBoneSplitGroup grouped = planA.Groups.Single(g => g.Starts.Count == 2);
            Check(grouped.Root == m1.transform && grouped.ForceIgnoreRoot && grouped.Ignore.Contains(mc.transform),
                "sibling branches share one physbone with a fixed root");
            Check(planA.Groups.Single(g => g.Root == l3.transform).NormalizedStart > .3f, "curve start follows the chain length");

            var claimed = new HashSet<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();
            List<FitterToggleBinding> bindings = CapFitterPhysBoneSplitter.Apply(builder, avatar.transform, plans, false, claimed);
            Transform holder = avatar.transform.Find("CapFitter_PhysBone_PhysBoneCap");
            Check(holder != null && !holder.gameObject.activeSelf, "hat-on physbones start disabled while the hat is off");
            var copies = holder.GetComponentsInChildren<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>(true);
            Check(copies.Length == 4, "hat-on physbones are created");
            var groupedCopy = copies.Single(c => c.rootTransform == m1.transform);
            Check(groupedCopy.multiChildType == VRC.Dynamics.VRCPhysBoneBase.MultiChildType.Ignore, "grouped root is not simulated");
            var l3Copy = copies.Single(c => c.rootTransform == l3.transform);
            Check(Mathf.Abs(l3Copy.pullCurve.Evaluate(0f) - planA.Groups.Single(g => g.Root == l3.transform).NormalizedStart) < .01f,
                "curves continue from the split position");
            Check(pbA != null && pbA.enabled && pbA.rootTransform == null, "original physbone is unchanged while the hat is off");
            Check(new SerializedObject(pbA).FindProperty("resetWhenDisabled").boolValue, "hat-on resets bones inside the hat");
            Check(pbB == null && pbEar != null && pbEar.rootTransform == ear.transform, "shared physbone is moved, others stay");
            Check(bindings.Count == 3 &&
                  bindings.Any(b => b.Target == hairRoot.transform && b.Type == typeof(VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone) && b.OnValue == 0f && b.OffValue == 1f) &&
                  bindings.Count(b => b.Type == typeof(GameObject)) == 2,
                "toggle animation switches original and hat-on physbones");
            Check(CapFitterPhysBoneSplitter.Analyze(builder, new[] { renderer }, avatar.transform, claimed).Count == 0,
                "another hat does not split the same physbone again");

            AnimationCurve remapped = CapFitterPhysBoneSplitter.RemapCurve(AnimationCurve.Linear(0, 0, 1, 1), .5f);
            Check(Mathf.Abs(remapped.Evaluate(0f) - .5f) < .01f && Mathf.Abs(remapped.Evaluate(.5f) - .75f) < .02f &&
                  Mathf.Abs(remapped.Evaluate(1f) - 1f) < .01f, "curve remap stretches the lower part");
            UnityEngine.Object.DestroyImmediate(avatar);
        }

        private static void Check(bool passed, string name)
        {
            checks++;
            if (!passed) throw new InvalidOperationException("CapFitter regression failed: " + name);
        }
    }
}


using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;
using VRC.SDKBase;

namespace RimeRime.CapFitter
{
    public enum CapFitterMenuMode
    {
        Legacy = 0,
        AlwaysOn = 1,
        ModularAvatar = 2,
        Custom = 3
    }

    [DisallowMultipleComponent]
    [AddComponentMenu("rimerime/CapFitter")]
    public class RimeRimeCapFitter : MonoBehaviour, IEditorOnly
    {
        public List<SkinnedMeshRenderer> targetRenderers = new List<SkinnedMeshRenderer>();
        public string menuLabel = string.Empty;
        public float radius = 0.093f;
        public float height = 0.116f;
        [HideInInspector] public Texture2D exclusionMask;
        public List<ExclusionMaskEntry> exclusionMasks = new List<ExclusionMaskEntry>();

        [HideInInspector] public List<Mesh> originalMeshes = new List<Mesh>();
        [HideInInspector] public BlendShapeMode blendShapeMode = BlendShapeMode.Shrink;
        [HideInInspector] public bool createToggle = false;
        [HideInInspector] public bool useExternalToggleObject = false;
        [HideInInspector] public GameObject externalToggleObject;
        [HideInInspector] public bool externalToggleInverted;
        [HideInInspector] public bool toggleDefaultOn;
        [HideInInspector] public CapFitterMenuMode menuMode;

        // Old scenes keep their existing behavior until a method is explicitly selected.
        public CapFitterMenuMode EffectiveMenuMode => generatedToggleObject != null
            ? CapFitterMenuMode.ModularAvatar
            : menuMode != CapFitterMenuMode.Legacy ? menuMode
            : editPreviewEnabled ? CapFitterMenuMode.Custom : CapFitterMenuMode.AlwaysOn;

        public float InitialFitWeight => EffectiveMenuMode == CapFitterMenuMode.AlwaysOn ||
            (EffectiveMenuMode == CapFitterMenuMode.ModularAvatar && generatedToggleObject == null) ||
            (menuMode == CapFitterMenuMode.Legacy && generatedToggleObject == null) || toggleDefaultOn ? 100f : 0f;
        [HideInInspector] public string blendShapeName = "Hat_Fit";
        [HideInInspector] public string parameterName = "Hat_Fit";
        [HideInInspector] [Range(0f, 1f)] public float shrinkAmount = 1f;
        [HideInInspector] public AnimationCurve falloffCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
        [HideInInspector] public int curveVersion;
        [HideInInspector] public int maskVersion;
        [HideInInspector] public GameObject menuParent;
        [HideInInspector] public bool editSizeInScene;
        [HideInInspector] public bool editPreviewEnabled;
        [HideInInspector] public Vector3 cylinderPosition;
        [HideInInspector] public bool cylinderPositionSet;
        [HideInInspector] public Vector3 cylinderEuler;
        [HideInInspector] public int cylinderCoordinatesVersion;
        [HideInInspector] public Vector3 cylinderLocalPosition;
        [HideInInspector] public Vector3 cylinderLocalEuler;
        [HideInInspector] public List<FitterEditPreviewMesh> editPreviewMeshes = new List<FitterEditPreviewMesh>();
        [HideInInspector] public int namingVersion;
        [HideInInspector] public string generatedIdentity;

        [HideInInspector] public List<Mesh> generatedMeshes = new List<Mesh>();
        [HideInInspector] public AnimationClip offAnimation;
        [HideInInspector] public AnimationClip onAnimation;
        [HideInInspector] public RuntimeAnimatorController generatedController;
        [HideInInspector] public GameObject generatedToggleObject;
        [HideInInspector] public string outputDirectory;
        // 帽子オン時だけ、帽子の中のPhysBoneを固定し底面より下から揺らす（帽子オフ時は元のまま）
        [HideInInspector] public bool splitPhysBones;

        public void EnsureCurveData()
        {
            if (falloffCurve == null || falloffCurve.length == 0)
            {
                falloffCurve = AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
            }
        }

        public void NotifyCurveChanged()
        {
            EnsureCurveData();
            curveVersion++;
        }

        public void NotifyMaskChanged()
        {
            maskVersion++;
        }

        public void InitializeFromHierarchy()
        {
            EnsureCylinderCoordinates();
            if (string.IsNullOrWhiteSpace(menuLabel))
            {
                menuLabel = ResolveDefaultMenuLabel();
            }

            if (!cylinderPositionSet)
            {
                ApplyAutoCylinderPlacement();
            }

            if (targetRenderers == null || targetRenderers.Count == 0 || targetRenderers.All(r => r == null))
            {
                AutoFindTargetRenderers();
            }

            SyncMaskEntries();

            originalMeshes = targetRenderers
                .Select(r => r != null ? r.sharedMesh : null)
                .ToList();
        }

        private string ResolveDefaultMenuLabel()


            => string.IsNullOrWhiteSpace(gameObject.name) ? "rimerime capfitter" : gameObject.name;



        public void AutoFindTargetRenderers()
        {
            // Automatic setup only accepts recognizable hair. Ambiguous candidates are offered in the Inspector.
            targetRenderers = FindTargetRendererCandidates()
                .Where(r => ScoreHairMetadata(r) >= 1.5f && r.enabled && r.gameObject.activeInHierarchy)
                .ToList();
            SyncMaskEntries();
            originalMeshes = targetRenderers.Select(r => r.sharedMesh).ToList();
        }

        public List<SkinnedMeshRenderer> FindTargetRendererCandidates()
        {
            EnsureCylinderCoordinates();
            if (!cylinderPositionSet) ApplyAutoCylinderPlacement();
            Transform avatarRoot = GetAvatarRoot();
            Transform headBone = ResolveHeadBone(avatarRoot);
            // Include inactive hairstyles in the selectable results; never silently replace the user's targets.
            return avatarRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => r != null && r.sharedMesh != null)
                .Distinct()
                .Where(r => !r.transform.IsChildOf(transform) && !IsManagedByAnotherCapFitter(r))
                .Select(r => ScoreHairRenderer(r, headBone))
                .Where(candidate => candidate.HasOverlap)
                .OrderByDescending(candidate => candidate.RankingScore)
                .ThenBy(candidate => candidate.Renderer.name)
                .Select(candidate => candidate.Renderer).ToList();
        }
        public void ApplyAutoCylinderPlacement()
        {
            Bounds localHatBounds = BuildHatLocalBounds();
            Vector3 resolvedAxis = ResolveCylinderLocalAxis();
            Vector3 worldPosition = transform.TransformPoint(localHatBounds.center);
            float avatarScale = ResolveAvatarScale();
            float minimumRadius = avatarScale > 0f ? 0.093f * avatarScale : 0.0005f;
            float minimumHeight = avatarScale > 0f ? 0.116f * avatarScale : 0.0005f;
            radius = Mathf.Max(minimumRadius, ResolveCylinderRadius(localHatBounds, resolvedAxis));
            height = Mathf.Max(minimumHeight, ResolveCylinderHeight(localHatBounds, resolvedAxis));

            SetCylinderWorldPose(worldPosition, BuildCylinderRotation(resolvedAxis));
        }

        public void EnsureCylinderCoordinates()
        {
            if (cylinderCoordinatesVersion >= 1)
            {
                return;
            }

            if (cylinderPositionSet)
            {
                cylinderLocalPosition = transform.InverseTransformPoint(cylinderPosition);
                cylinderLocalEuler = (Quaternion.Inverse(transform.rotation) * Quaternion.Euler(cylinderEuler)).eulerAngles;
            }

            cylinderCoordinatesVersion = 1;
        }

        public Vector3 CylinderWorldPosition
        {
            get
            {
                return cylinderCoordinatesVersion == 0 ? cylinderPosition : transform.TransformPoint(cylinderLocalPosition);
            }
        }

        public Vector3 CylinderWorldEuler
        {
            get
            {
                if (cylinderCoordinatesVersion == 0) return cylinderEuler;
                return (transform.rotation * Quaternion.Euler(cylinderLocalEuler)).eulerAngles;
            }
        }

        public void SetCylinderWorldPose(Vector3 position, Quaternion rotation)
        {
            cylinderLocalPosition = transform.InverseTransformPoint(position);
            cylinderLocalEuler = (Quaternion.Inverse(transform.rotation) * rotation).eulerAngles;
            cylinderPosition = position;
            cylinderEuler = rotation.eulerAngles;
            cylinderPositionSet = true;
            cylinderCoordinatesVersion = 1;
        }

        private Quaternion BuildCylinderRotation(Vector3 localAxis)
            => transform.rotation * Quaternion.FromToRotation(Vector3.up, localAxis);

        private Vector3 ResolveCylinderLocalAxis()
            => ResolveAxisMostAlignedWithReferenceUp();

        private Vector3 ResolveAxisMostAlignedWithReferenceUp()
        {
            Vector3 bestAxis = ResolveSignedAxis(Vector3.up, out float bestAlignment);
            Vector3 zAxis = ResolveSignedAxis(Vector3.forward, out float zAlignment);
            if (zAlignment > bestAlignment)
            {
                bestAxis = zAxis;
                bestAlignment = zAlignment;
            }

            Vector3 xAxis = ResolveSignedAxis(Vector3.right, out float xAlignment);
            if (xAlignment > bestAlignment)
            {
                bestAxis = xAxis;
            }

            return bestAxis;
        }

        private Vector3 ResolveSignedAxis(Vector3 positiveLocalAxis, out float alignment)
        {
            Vector3 worldAxis = transform.rotation * positiveLocalAxis;
            float signedAlignment = Vector3.Dot(worldAxis.normalized, ResolveReferenceUp());
            alignment = Mathf.Abs(signedAlignment);
            return signedAlignment >= 0f ? positiveLocalAxis : -positiveLocalAxis;
        }

        private Vector3 ResolveReferenceUp()
        {
            Transform avatarRoot = GetAvatarRoot();
            if (avatarRoot == null)
            {
                return Vector3.up;
            }

            Vector3 up = avatarRoot.up;
            return up.sqrMagnitude > 0.0001f ? up.normalized : Vector3.up;
        }

        private static float ResolveCylinderHeight(Bounds localHatBounds, Vector3 localAxis)
            => ResolveAxisSize(localHatBounds.size, localAxis) * 0.55f;

        private static float ResolveCylinderRadius(Bounds localHatBounds, Vector3 localAxis)
        {
            Vector3 extents = localHatBounds.extents;
            Vector3 axis = Abs(localAxis);
            if (axis.x > axis.y && axis.x > axis.z)
            {
                return Mathf.Max(extents.y, extents.z) * 0.6f;
            }

            if (axis.z > axis.y && axis.z > axis.x)
            {
                return Mathf.Max(extents.x, extents.y) * 0.6f;
            }

            return Mathf.Max(extents.x, extents.z) * 0.6f;
        }

        private static float ResolveAxisSize(Vector3 size, Vector3 localAxis)
        {
            Vector3 axis = Abs(localAxis);
            if (axis.x > axis.y && axis.x > axis.z)
            {
                return size.x;
            }

            if (axis.z > axis.y && axis.z > axis.x)
            {
                return size.z;
            }

            return size.y;
        }

        private void Reset()
        {
            generatedIdentity = Guid.NewGuid().ToString("N");
            namingVersion = 1;
            parameterName = "CapFitter_" + generatedIdentity;
            blendShapeName = parameterName + "_Fit";
            EnsureCurveData();
            InitializeFromHierarchy();
        }

        private void OnEnable()
        {
        }

        private void OnDisable()
        {
        }

        private void OnValidate()
        {
            EnsureCurveData();
            SyncMaskEntries();
        }

        public void SyncMaskEntries()
        {
            if (targetRenderers == null)
            {
                targetRenderers = new List<SkinnedMeshRenderer>();
            }

            if (exclusionMasks == null)
            {
                exclusionMasks = new List<ExclusionMaskEntry>();
            }

            UpgradeLegacyMaskIfNeeded();

            Dictionary<string, ExclusionMaskEntry> existing = exclusionMasks
                .Where(entry => entry != null && entry.renderer != null)
                .GroupBy(entry => BuildMaskKey(entry.renderer, entry.materialSlot))
                .ToDictionary(group => group.Key, group => group.First());

            var synced = new List<ExclusionMaskEntry>();
            foreach (SkinnedMeshRenderer renderer in targetRenderers.Where(r => r != null).Distinct())
            {
                Material[] sharedMaterials = renderer.sharedMaterials;
                int slotCount = sharedMaterials != null ? sharedMaterials.Length : 0;
                if (slotCount <= 0)
                {
                    slotCount = renderer.sharedMesh != null ? renderer.sharedMesh.subMeshCount : 0;
                }

                for (int slot = 0; slot < slotCount; slot++)
                {
                    string key = BuildMaskKey(renderer, slot);
                    if (!existing.TryGetValue(key, out ExclusionMaskEntry entry))
                    {
                        entry = new ExclusionMaskEntry();
                    }

                    entry.renderer = renderer;
                    entry.materialSlot = slot;
                    entry.materialName = ResolveMaterialName(sharedMaterials, slot);
                    synced.Add(entry);
                }
            }

            exclusionMasks = synced;
        }

        public Texture2D[] GetMasksForRenderer(SkinnedMeshRenderer renderer)
        {
            if (renderer == null)
            {
                return new Texture2D[0];
            }

            int slotCount = renderer.sharedMaterials != null ? renderer.sharedMaterials.Length : 0;
            if (slotCount <= 0)
            {
                slotCount = renderer.sharedMesh != null ? renderer.sharedMesh.subMeshCount : 0;
            }

            var masks = new Texture2D[Mathf.Max(slotCount, 0)];
            if (exclusionMasks == null)
            {
                return masks;
            }

            foreach (ExclusionMaskEntry entry in exclusionMasks)
            {
                if (entry == null || entry.renderer != renderer)
                {
                    continue;
                }

                if (entry.materialSlot < 0 || entry.materialSlot >= masks.Length)
                {
                    continue;
                }

                masks[entry.materialSlot] = entry.mask;
            }

            return masks;
        }

        private HairCandidateScore ScoreHairRenderer(
            SkinnedMeshRenderer renderer,
            Transform headBone)
        {
            if (renderer == null ||
                !RimeRimeFitterGeometry.TryGetCurrentGeometry(
                    renderer,
                    out Mesh mesh,
                    out Vector3[] vertices,
                    out Matrix4x4 localToWorld) ||
                mesh == null ||
                vertices == null ||
                vertices.Length == 0)
            {
                return HairCandidateScore.Invalid(renderer);
            }

            float[] vertexEffects = BuildCylinderVertexEffects(
                renderer,
                mesh,
                vertices,
                localToWorld,
                headBone,
                out float affectedVertexWeight,
                out float headVertexWeight);
            MeasureAffectedTriangleArea(
                mesh,
                vertices,
                vertexEffects,
                localToWorld,
                out float totalArea,
                out float affectedArea);

            float affectedAreaRatio = totalArea > Mathf.Epsilon
                ? Mathf.Clamp01(affectedArea / totalArea)
                : 0f;
            float headWeightRatio = affectedVertexWeight > Mathf.Epsilon
                ? Mathf.Clamp01(headVertexWeight / affectedVertexWeight)
                : 0f;
            float referenceArea = Mathf.Max(
                Mathf.PI * radius * radius + 2f * Mathf.PI * radius * height,
                0.0000001f);
            float normalizedAffectedArea = affectedArea / referenceArea;
            float rankingScore =
                Mathf.Log10(1f + normalizedAffectedArea * 100f) * 6f +
                Mathf.Sqrt(affectedAreaRatio) * 6f +
                headWeightRatio * 4f +
                ScoreHairMetadata(renderer);

            return new HairCandidateScore(
                renderer,
                affectedArea,
                affectedAreaRatio,
                headWeightRatio,
                rankingScore,
                renderer.enabled && renderer.gameObject.activeInHierarchy);
        }

        private float[] BuildCylinderVertexEffects(
            SkinnedMeshRenderer renderer,
            Mesh mesh,
            Vector3[] vertices,
            Matrix4x4 localToWorld,
            Transform headBone,
            out float affectedVertexWeight,
            out float headVertexWeight)
        {
            Quaternion worldRotation = Quaternion.Euler(CylinderWorldEuler);
            Vector3 worldUp = worldRotation * Vector3.up;
            Vector3 worldRight = worldRotation * Vector3.right;
            Vector3 worldForward = worldRotation * Vector3.forward;
            var vertexEffects = new float[vertices.Length];
            BoneWeight[] boneWeights = mesh.boneWeights;
            Transform[] bones = renderer.bones;
            affectedVertexWeight = 0f;
            headVertexWeight = 0f;

            for (int vertexIndex = 0; vertexIndex < vertices.Length; vertexIndex++)
            {
                Vector3 vertex = vertices[vertexIndex];
                Vector3 worldVertex = localToWorld.MultiplyPoint3x4(vertex);
                if (!RimeRimeCapCylinderInfluence.TryEvaluate(
                        worldVertex,
                        CylinderWorldPosition,
                        worldUp,
                        worldRight,
                        worldForward,
                        radius,
                        height,
                        shrinkAmount,
                        blendShapeMode,
                        falloffCurve,
                        out Vector3 targetPoint,
                        out float influenceWeight))
                {
                    continue;
                }

                Vector3 worldDelta = (targetPoint - worldVertex) * influenceWeight;
                if (worldDelta.sqrMagnitude <= Mathf.Epsilon)
                {
                    continue;
                }

                float effect = Mathf.Clamp01(influenceWeight);
                vertexEffects[vertexIndex] = effect;
                affectedVertexWeight += effect;
                if (headBone != null && boneWeights != null && vertexIndex < boneWeights.Length)
                {
                    headVertexWeight +=
                        effect * ResolveHeadBoneWeight(boneWeights[vertexIndex], bones, headBone);
                }
            }

            return vertexEffects;
        }

        private static void MeasureAffectedTriangleArea(
            Mesh mesh,
            Vector3[] vertices,
            float[] vertexEffects,
            Matrix4x4 localToWorld,
            out float totalArea,
            out float affectedArea)
        {
            totalArea = 0f;
            affectedArea = 0f;
            for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
            {
                if (mesh.GetTopology(subMeshIndex) != MeshTopology.Triangles)
                {
                    continue;
                }

                int[] indices = mesh.GetIndices(subMeshIndex);
                for (int index = 0; index + 2 < indices.Length; index += 3)
                {
                    int i0 = indices[index];
                    int i1 = indices[index + 1];
                    int i2 = indices[index + 2];
                    if (i0 < 0 || i0 >= vertices.Length ||
                        i1 < 0 || i1 >= vertices.Length ||
                        i2 < 0 || i2 >= vertices.Length)
                    {
                        continue;
                    }

                    Vector3 a = localToWorld.MultiplyPoint3x4(vertices[i0]);
                    Vector3 b = localToWorld.MultiplyPoint3x4(vertices[i1]);
                    Vector3 c = localToWorld.MultiplyPoint3x4(vertices[i2]);
                    float triangleArea = Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                    if (triangleArea <= Mathf.Epsilon)
                    {
                        continue;
                    }

                    totalArea += triangleArea;
                    float triangleEffect =
                        (vertexEffects[i0] + vertexEffects[i1] + vertexEffects[i2]) / 3f;
                    affectedArea += triangleArea * triangleEffect;
                }
            }
        }

        private static float ResolveHeadBoneWeight(
            BoneWeight boneWeight,
            Transform[] bones,
            Transform headBone)
        {
            if (bones == null || headBone == null)
            {
                return 0f;
            }

            float weight = 0f;
            weight += ResolveHeadBoneWeight(boneWeight.boneIndex0, boneWeight.weight0, bones, headBone);
            weight += ResolveHeadBoneWeight(boneWeight.boneIndex1, boneWeight.weight1, bones, headBone);
            weight += ResolveHeadBoneWeight(boneWeight.boneIndex2, boneWeight.weight2, bones, headBone);
            weight += ResolveHeadBoneWeight(boneWeight.boneIndex3, boneWeight.weight3, bones, headBone);
            return Mathf.Clamp01(weight);
        }

        private static float ResolveHeadBoneWeight(
            int boneIndex,
            float boneWeight,
            Transform[] bones,
            Transform headBone)
        {
            if (boneWeight <= 0f || boneIndex < 0 || boneIndex >= bones.Length)
            {
                return 0f;
            }

            Transform bone = bones[boneIndex];
            return bone != null && (bone == headBone || bone.IsChildOf(headBone))
                ? boneWeight
                : 0f;
        }

        private static float ScoreHairMetadata(SkinnedMeshRenderer renderer)
        {
            string metadata = BuildRendererMetadata(renderer);
            HashSet<string> tokens = TokenizeMetadata(metadata);
            float score = 0f;

            score += CountTokens(
                tokens,
                "hair", "bang", "bangs", "fringe", "forelock",
                "ahoge", "curl", "ponytail", "pigtail") * 1.5f;
            score += CountTokens(
                tokens,
                "side", "back", "front", "rear", "long", "short") * 0.25f;
            score -= CountTokens(tokens, "hat", "cap", "helmet") * 3f;
            score -= CountTokens(
                tokens,
                "face", "eye", "eyes", "brow", "lash", "teeth", "tongue") * 2f;
            score -= CountTokens(tokens, "body") * 0.5f;

            if (ContainsAny(
                    metadata,
                    "\u9aea", "\u30d8\u30a2", "\u524d\u9aea", "\u5f8c\u9aea",
                    "\u6a2a\u9aea", "\u3082\u307f\u3042\u3052", "\u304a\u3055\u3052",
                    "\u30a2\u30db\u6bdb", "\u30c4\u30a4\u30f3", "\u30dd\u30cb\u30fc"))
            {
                score += 2f;
            }

            if (ContainsAny(
                    metadata,
                    "\u5e3d\u5b50", "\u30cf\u30c3\u30c8",
                    "\u30ad\u30e3\u30c3\u30d7", "\u30d8\u30eb\u30e1\u30c3\u30c8"))
            {
                score -= 3f;
            }

            if (ContainsAny(
                    metadata,
                    "\u307e\u3064\u3052", "\u776b\u6bdb",
                    "\u7709\u6bdb", "\u9854\u30e1\u30c3\u30b7\u30e5"))
            {
                score -= 2f;
            }

            return score;
        }


        private static string BuildRendererMetadata(SkinnedMeshRenderer renderer)
        {
            var metadata = new StringBuilder();
            AppendMetadata(metadata, renderer != null ? renderer.name : null);
            AppendMetadata(
                metadata,
                renderer != null && renderer.sharedMesh != null ? renderer.sharedMesh.name : null);

            if (renderer != null)
            {
                Material[] materials = renderer.sharedMaterials;
                if (materials != null)
                {
                    foreach (Material material in materials)
                    {
                        if (material == null)
                        {
                            continue;
                        }

                        AppendMetadata(metadata, material.name);
                        AppendMetadata(
                            metadata,
                            material.mainTexture != null ? material.mainTexture.name : null);
                    }
                }
            }

            return metadata.ToString();
        }

        private static void AppendMetadata(StringBuilder metadata, string value)
        {
            if (metadata == null || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            if (metadata.Length > 0)
            {
                metadata.Append(' ');
            }

            metadata.Append(value);
        }

        private static HashSet<string> TokenizeMetadata(string source)
        {
            var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var token = new StringBuilder();
            char previous = default;

            foreach (char current in source ?? string.Empty)
            {
                bool isAsciiLetterOrDigit =
                    current <= 127 && char.IsLetterOrDigit(current);
                bool startsCamelWord =
                    token.Length > 0 &&
                    char.IsUpper(current) &&
                    char.IsLower(previous);
                bool startsNumberBoundary =
                    token.Length > 0 &&
                    current <= 127 &&
                    previous <= 127 &&
                    char.IsDigit(current) != char.IsDigit(previous);
                if (!isAsciiLetterOrDigit || startsCamelWord || startsNumberBoundary)
                {
                    FlushToken(tokens, token);
                }

                if (isAsciiLetterOrDigit)
                {
                    token.Append(char.ToLowerInvariant(current));
                }

                previous = current;
            }

            FlushToken(tokens, token);
            return tokens;
        }

        private static void FlushToken(HashSet<string> tokens, StringBuilder token)
        {
            if (token.Length == 0)
            {
                return;
            }

            tokens.Add(token.ToString());
            token.Length = 0;
        }

        private static int CountTokens(HashSet<string> tokens, params string[] candidates)
        {
            if (tokens == null || candidates == null)
            {
                return 0;
            }

            int count = 0;
            foreach (string candidate in candidates)
            {
                if (tokens.Contains(candidate))
                {
                    count++;
                }
            }

            return count;
        }

        private readonly struct HairCandidateScore
        {
            public readonly SkinnedMeshRenderer Renderer;
            public readonly float AffectedArea;
            public readonly float AffectedAreaRatio;
            public readonly float HeadWeightRatio;
            public readonly float RankingScore;
            public readonly bool IsActive;

            public bool HasOverlap => Renderer != null && AffectedArea > 0f;

            public HairCandidateScore(
                SkinnedMeshRenderer renderer,
                float affectedArea,
                float affectedAreaRatio,
                float headWeightRatio,
                float rankingScore,
                bool isActive)
            {
                Renderer = renderer;
                AffectedArea = affectedArea;
                AffectedAreaRatio = affectedAreaRatio;
                HeadWeightRatio = headWeightRatio;
                RankingScore = rankingScore;
                IsActive = isActive;
            }

            public static HairCandidateScore Invalid(SkinnedMeshRenderer renderer)
                => new HairCandidateScore(
                    renderer,
                    0f,
                    0f,
                    0f,
                    float.MinValue,
                    false);
        }


        private Bounds BuildHatLocalBounds()
        {
            bool initialized = false;
            Bounds combinedBounds = default;
            List<Renderer> meshRenderers = GetComponentsInChildren<Renderer>(true)
                .Where(renderer =>
                    renderer is SkinnedMeshRenderer ||
                    renderer is MeshRenderer)
                .Distinct()
                .ToList();
            List<Renderer> activeRenderers = meshRenderers
                .Where(renderer =>
                    renderer.enabled &&
                    renderer.gameObject.activeInHierarchy)
                .ToList();
            List<Renderer> selectedRenderers =
                activeRenderers.Count > 0 ? activeRenderers : meshRenderers;
            Matrix4x4 worldToBuilder = transform.worldToLocalMatrix;

            foreach (Renderer renderer in selectedRenderers)
            {
                if (!RimeRimeFitterGeometry.TryGetCurrentGeometry(
                        renderer,
                        out _,
                        out Vector3[] vertices,
                        out Matrix4x4 localToWorld) ||
                    vertices == null)
                {
                    continue;
                }

                Matrix4x4 rendererToBuilder = worldToBuilder * localToWorld;
                foreach (Vector3 vertex in vertices)
                {
                    Vector3 localPoint = rendererToBuilder.MultiplyPoint3x4(vertex);
                    if (!initialized)
                    {
                        combinedBounds = new Bounds(localPoint, Vector3.zero);
                        initialized = true;
                    }
                    else
                    {
                        combinedBounds.Encapsulate(localPoint);
                    }
                }
            }

            if (!initialized)
            {
                combinedBounds = new Bounds(Vector3.zero, Vector3.one * 0.05f);
            }

            return combinedBounds;
        }


        private static Transform ResolveHeadBone(Transform avatarRoot)
        {
            Animator animator = avatarRoot != null ? avatarRoot.GetComponent<Animator>() : null;
            return animator != null && animator.isHuman
                ? animator.GetBoneTransform(HumanBodyBones.Head)
                : null;
        }

        private float ResolveAvatarScale()
        {
            Transform avatarRoot = GetAvatarRoot();
            Animator animator = avatarRoot != null ? avatarRoot.GetComponent<Animator>() : null;
            if (animator == null || !animator.isHuman)
            {
                return 0f;
            }

            float worldScale = (
                avatarRoot.TransformVector(Vector3.right).magnitude +
                avatarRoot.TransformVector(Vector3.up).magnitude +
                avatarRoot.TransformVector(Vector3.forward).magnitude) / 3f;
            float resolvedScale = animator.humanScale * worldScale;
            return float.IsNaN(resolvedScale) ||
                   float.IsInfinity(resolvedScale) ||
                   resolvedScale <= 0.0001f
                ? 0f
                : resolvedScale;
        }

        private Transform GetAvatarRoot()
        {
            Transform current = transform;
            Transform animatorRoot = null;

            while (current != null)
            {
                if (current.GetComponent<Animator>() != null)
                {
                    animatorRoot = current;
                }

                current = current.parent;
            }

            if (animatorRoot != null)
            {
                return animatorRoot;
            }

            current = transform;
            while (current.parent != null)
            {
                current = current.parent;
            }

            return current;
        }


        private static bool ContainsAny(string source, params string[] tokens)
        {
            for (int i = 0; i < tokens.Length; i++)
            {
                if (source.Contains(tokens[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private bool IsManagedByAnotherCapFitter(SkinnedMeshRenderer renderer)
        {
            if (renderer == null)
            {
                return false;
            }

            RimeRimeCapFitter owner = renderer.GetComponentInParent<RimeRimeCapFitter>(true);
            return owner != null && owner != this;
        }


        private static Vector3 Abs(Vector3 value)
        {
            return new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));
        }

        private void UpgradeLegacyMaskIfNeeded()
        {
            if (exclusionMask == null || exclusionMasks.Any(entry => entry != null && entry.mask != null))
            {
                return;
            }

            SkinnedMeshRenderer firstRenderer = targetRenderers.FirstOrDefault(r => r != null);
            if (firstRenderer == null)
            {
                return;
            }

            exclusionMasks.Add(new ExclusionMaskEntry
            {
                renderer = firstRenderer,
                materialSlot = 0,
                materialName = ResolveMaterialName(firstRenderer.sharedMaterials, 0),
                mask = exclusionMask
            });

            exclusionMask = null;
        }

        private static string ResolveMaterialName(Material[] sharedMaterials, int slot)
        {
            if (sharedMaterials == null || slot < 0 || slot >= sharedMaterials.Length)
            {
                return "Element " + slot;
            }

            Material material = sharedMaterials[slot];
            return material != null ? material.name : "Element " + slot;
        }

        private static string BuildMaskKey(SkinnedMeshRenderer renderer, int materialSlot)
        {
            return renderer.GetInstanceID() + ":" + materialSlot;
        }
    }
}


using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.SDKBase;

namespace RimeRime.CapFitter
{
    [DisallowMultipleComponent]
    [AddComponentMenu("rimerime/HoodieFitter")]
    public class RimeRimeHoodieFitter : MonoBehaviour, IEditorOnly
    {
        public List<SkinnedMeshRenderer> targetRenderers = new List<SkinnedMeshRenderer>();
        public List<Renderer> fitProxyRenderers = new List<Renderer>();
        public List<Renderer> stopRenderers = new List<Renderer>();
        public string menuLabel = "Hoodie";
        [HideInInspector] public float fitOffset = 0.02f;
        [HideInInspector] public float falloffDistance = 0.08f;
        public float innerTolerance = 0.01f;
        [Range(0f, 1f)] public float hairNormalDirectionBlend = 0.35f;
        [HideInInspector] public float stopSurfaceOffset = 0.003f;
        [HideInInspector] [Range(0f, 1f)] public float strength = 1f;
        [HideInInspector] public bool preferInnerProxySurface = true;
        [HideInInspector] public bool invertProxyNormals;
        public List<ExclusionMaskEntry> exclusionMasks = new List<ExclusionMaskEntry>();

        [HideInInspector] public List<Mesh> originalMeshes = new List<Mesh>();
        [HideInInspector] public bool createToggle = false;
        [HideInInspector] public bool useExternalToggleObject = false;
        [HideInInspector] public GameObject externalToggleObject;
        [HideInInspector] public bool externalToggleInverted;
        [HideInInspector] public bool toggleDefaultOn;
        [HideInInspector] public string blendShapeName = "Hoodie_Fit";
        [HideInInspector] public string parameterName = "Hoodie_Fit";
        [HideInInspector] public int maskVersion;
        [HideInInspector] public GameObject menuParent;
        [HideInInspector] public bool editPreviewEnabled;

        [HideInInspector] public List<Mesh> generatedMeshes = new List<Mesh>();
        [HideInInspector] public List<FitterEditPreviewMesh> editPreviewMeshes = new List<FitterEditPreviewMesh>();
        [HideInInspector] public AnimationClip offAnimation;
        [HideInInspector] public AnimationClip onAnimation;
        [HideInInspector] public RuntimeAnimatorController generatedController;
        [HideInInspector] public GameObject generatedToggleObject;
        [HideInInspector] public string outputDirectory;

        public void InitializeFromHierarchy()
        {
            if (string.IsNullOrWhiteSpace(menuLabel))
            {
                menuLabel = string.IsNullOrWhiteSpace(gameObject.name) ? "Hoodie" : gameObject.name;
            }

            if (fitProxyRenderers == null || fitProxyRenderers.Count == 0 || fitProxyRenderers.All(r => r == null))
            {
                AutoFindProxyRenderers();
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

        public void AutoFindProxyRenderers()
        {
            fitProxyRenderers = GetComponentsInChildren<Renderer>(true)
                .Where(r => r != null)
                .Distinct()
                .ToList();
        }

        public void AutoFindTargetRenderers()
        {
            Bounds hoodieBounds = BuildProxyBounds();
            Transform avatarRoot = GetAvatarRoot();

            List<SkinnedMeshRenderer> candidates = avatarRoot
                .GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(r => r != null && r.sharedMesh != null)
                .Where(r => !r.transform.IsChildOf(transform))
                .Distinct()
                .Select(renderer => new
                {
                    Renderer = renderer,
                    Score = ScoreHairRenderer(renderer, hoodieBounds)
                })
                .Where(x => x.Score > 0f)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Renderer.name)
                .Take(8)
                .Select(x => x.Renderer)
                .ToList();

            targetRenderers = candidates;
            SyncMaskEntries();
            originalMeshes = targetRenderers
                .Select(r => r != null ? r.sharedMesh : null)
                .ToList();
        }

        private float ScoreHairRenderer(SkinnedMeshRenderer renderer, Bounds hoodieBounds)
        {
            string rendererName = renderer.name.ToLowerInvariant();
            string meshName = renderer.sharedMesh.name != null ? renderer.sharedMesh.name.ToLowerInvariant() : string.Empty;
            string combinedName = rendererName + " " + meshName;
            float score = 0f;

            if (ContainsAny(combinedName, "hair", "bang", "fringe", "forelock", "side", "back", "long", "tail", "ahoge", "curl"))
            {
                score += 6f;
            }

            if (ContainsAny(combinedName, "hood", "hoodie", "cloth", "body", "face", "eye", "brow", "lash", "teeth", "tongue"))
            {
                score -= 5f;
            }

            Transform rootBone = renderer.rootBone;
            if (rootBone != null)
            {
                string bonePath = BuildLowerPath(rootBone);
                if (bonePath.Contains("head")) score += 3f;
                if (bonePath.Contains("hair")) score += 2f;
                if (bonePath.Contains("chest") || bonePath.Contains("hips")) score -= 2f;
            }

            Bounds rendererBounds = renderer.bounds;
            float distance = Vector3.Distance(rendererBounds.center, hoodieBounds.center);
            score += Mathf.Clamp01(1f - distance / Mathf.Max(hoodieBounds.extents.magnitude * 2.5f, 0.001f)) * 4f;

            if (rendererBounds.Intersects(hoodieBounds))
            {
                score += 2f;
            }

            return score;
        }

        private Bounds BuildProxyBounds()
        {
            List<Renderer> renderers = fitProxyRenderers != null
                ? fitProxyRenderers.Where(r => r != null).Distinct().ToList()
                : new List<Renderer>();

            if (renderers.Count == 0)
            {
                renderers = GetComponentsInChildren<Renderer>(true)
                    .Where(r => r != null)
                    .Distinct()
                    .ToList();
            }

            if (renderers.Count == 0)
            {
                return new Bounds(transform.position, Vector3.one * 0.15f);
            }

            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Count; i++)
            {
                bounds.Encapsulate(renderers[i].bounds);
            }

            return bounds;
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

        private void Reset()
        {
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
            fitOffset = Mathf.Max(0f, fitOffset);
            falloffDistance = Mathf.Max(0.001f, falloffDistance);
            innerTolerance = Mathf.Max(0f, innerTolerance);
            hairNormalDirectionBlend = Mathf.Clamp01(hairNormalDirectionBlend);
            stopSurfaceOffset = Mathf.Max(0f, stopSurfaceOffset);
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

        public void NotifyMaskChanged()
        {
            maskVersion++;
        }

        private static string ResolveMaterialName(Material[] materials, int slot)
        {
            if (materials == null || slot < 0 || slot >= materials.Length || materials[slot] == null)
            {
                return "Material " + slot;
            }

            return materials[slot].name;
        }

        private static string BuildMaskKey(SkinnedMeshRenderer renderer, int materialSlot)
            => renderer.GetInstanceID() + ":" + materialSlot;

        private static bool ContainsAny(string text, params string[] tokens)
            => tokens.Any(text.Contains);

        private static string BuildLowerPath(Transform transform)
        {
            var names = new Stack<string>();
            Transform current = transform;
            while (current != null)
            {
                names.Push(current.name.ToLowerInvariant());
                current = current.parent;
            }

            return string.Join("/", names);
        }
    }
}

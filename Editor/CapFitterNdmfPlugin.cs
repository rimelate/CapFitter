using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using UnityEditor.Animations;
using UnityEngine;

[assembly: ExportsPlugin(typeof(RimeRime.CapFitter.Editor.RimeRimeCapFitterPlugin))]

namespace RimeRime.CapFitter.Editor
{
    public class RimeRimeCapFitterPlugin : Plugin<RimeRimeCapFitterPlugin>
    {
        public override string QualifiedName => "com.rimerime.rimerimecapfitter";
        public override string DisplayName => "rimerime capfitter";

        protected override void Configure()
        {
            InPhase(BuildPhase.Generating)
                .Run(new RimeRimeCapFitterPass())
                .PreviewingWith(new RimeRimeCapFitterRenderFilter());
        }
    }

    public class RimeRimeCapFitterPass : Pass<RimeRimeCapFitterPass>
    {
        protected override void Execute(BuildContext context)
        {
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(context.AvatarRootObject, false);

            var builders = RimeRimeCapFitterPriority
                .GetActiveBuildersInPriorityOrder(context.AvatarRootObject)
                .ToList();
            var claimedRenderers = new HashSet<SkinnedMeshRenderer>();
            var claimedPhysBones = new HashSet<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone>();

            foreach (RimeRimeCapFitter builder in builders)
            {
                CapFitterConfiguration.EnsureNames(builder);
                CapFitterConfiguration.SyncGeneratedToggleSettings(builder, false);
            }
            string[] fitterShapes = builders.Select(b => b.blendShapeName).ToArray();

            foreach (RimeRimeCapFitter builder in builders)
            {
                try
                {
                    ProcessOne(builder, context, claimedRenderers, claimedPhysBones, fitterShapes);
                }
                catch (System.Exception ex)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime capfitter] {builder.gameObject.name}: build processing failed.",
                        ex);
                }
            }
        }

        private static void ProcessOne(
            RimeRimeCapFitter builder,
            BuildContext context,
            HashSet<SkinnedMeshRenderer> claimedRenderers,
            HashSet<VRC.SDK3.Dynamics.PhysBone.Components.VRCPhysBone> claimedPhysBones,
            string[] fitterShapes)
        {
            builder.EnsureCurveData();
            builder.EnsureCylinderCoordinates();

            List<SkinnedMeshRenderer> validRenderers = RimeRimeCapFitterPriority
                .ClaimAvailableRenderers(builder, claimedRenderers)
                .Where(r => r != null)
                .ToList();

            if (validRenderers.Count == 0)
            {
                Debug.LogWarning($"[rimerime capfitter] {builder.gameObject.name}: targetRenderers が未設定のためスキップします。", builder);
                Object.DestroyImmediate(builder);
                return;
            }


            foreach (SkinnedMeshRenderer renderer in validRenderers)
            {
                Mesh sourceMesh = ResolveSourceMesh(builder, renderer);
                if (sourceMesh == null)
                {
                    Debug.LogWarning($"[rimerime capfitter] {builder.gameObject.name}: {renderer.name} のメッシュが null のためスキップ。", builder);
                    continue;
                }

                Mesh generated = RimeRimeCapFitterBuildHelpers.BuildMesh(
                    renderer,
                    sourceMesh,
                    builder.blendShapeName,
                    builder.CylinderWorldPosition,
                    builder.CylinderWorldEuler,
                    builder.radius,
                    builder.height,
                    builder.shrinkAmount,
                    builder.blendShapeMode,
                    builder.falloffCurve,
                    builder.GetMasksForRenderer(renderer), fitterShapes);
                context.AssetSaver.SaveAsset(generated);
                if (RimeRimeCapFitterBuildHelpers.CountChangedVertices(generated, builder.blendShapeName) == 0)
                    Debug.LogWarning($"[rimerime capfitter] {builder.gameObject.name} / {renderer.name}: 変形する頂点がありません。円柱の位置・高さ・除外マスクを確認してください。", builder);
                renderer.sharedMesh = generated;

                int blendShapeIndex = generated.GetBlendShapeIndex(builder.blendShapeName);
                if (blendShapeIndex < 0)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime capfitter] {builder.gameObject.name}: failed to generate blendshape {builder.blendShapeName} on {renderer.name}.");
                }

                renderer.SetBlendShapeWeight(blendShapeIndex, builder.InitialFitWeight);
            }
            foreach (SkinnedMeshRenderer renderer in validRenderers)
            {
                if (renderer == null || renderer.sharedMesh == null ||
                    renderer.sharedMesh.GetBlendShapeIndex(builder.blendShapeName) < 0)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime capfitter] {builder.gameObject.name}: the build result is missing blendshape {builder.blendShapeName}.");
                }
            }

            List<FitterToggleBinding> physBoneBindings = null;
            if (builder.splitPhysBones)
            {
                if (builder.EffectiveMenuMode == CapFitterMenuMode.Custom)
                {
                    Debug.LogWarning($"[rimerime capfitter] {builder.gameObject.name}: 「自分でメニューを組む」ではPhysBoneの分割を行いません。", builder);
                }
                else
                {
                    List<PhysBoneSplitPlan> plans = CapFitterPhysBoneSplitter.Analyze(
                        builder, validRenderers, context.AvatarRootTransform, claimedPhysBones);
                    physBoneBindings = CapFitterPhysBoneSplitter.Apply(
                        builder, context.AvatarRootTransform, plans, builder.InitialFitWeight > 0f, claimedPhysBones);
                }
            }

            if (builder.EffectiveMenuMode == CapFitterMenuMode.ModularAvatar)
                RimeRimeCapFitterBuildHelpers.RebuildToggleAnimatorForBuild(
                builder,
                builder.blendShapeName,
                builder.parameterName,
                builder.toggleDefaultOn,
                validRenderers,
                context,
                physBoneBindings);


            Object.DestroyImmediate(builder);
        }

        private static Mesh ResolveSourceMesh(RimeRimeCapFitter builder, SkinnedMeshRenderer renderer)
        {
            if (renderer != null && renderer.sharedMesh != null)
            {
                return renderer.sharedMesh;
            }

            int rendererIndex = builder.targetRenderers.IndexOf(renderer);
            if (rendererIndex >= 0 && rendererIndex < builder.originalMeshes.Count)
            {
                return builder.originalMeshes[rendererIndex];
            }

            return null;
        }
    }

    internal sealed class RimeRimeCapFitterRenderFilter : IRenderFilter
    {
        public ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var builders = context.GetComponentsByType<RimeRimeCapFitter>();
            var configs = ImmutableList.CreateBuilder<RimeRimeCapFitterPreviewConfig>();
            var renderers = new HashSet<Renderer>();
            var claimedRenderers = new HashSet<SkinnedMeshRenderer>();

            foreach (RimeRimeCapFitter builder in RimeRimeCapFitterPriority.GetBuildersInPriorityOrder(builders))
            {
                context.Observe(builder, b => b.targetRenderers);
                context.Observe(builder, b => b.originalMeshes);
                context.Observe(builder, b => b.exclusionMasks);
                context.Observe(builder, b => b.editPreviewEnabled);
                context.Observe(builder.transform, t => t.localToWorldMatrix);
                context.Observe(builder, b => b.cylinderCoordinatesVersion);
                context.Observe(builder, b => b.cylinderLocalPosition);
                context.Observe(builder, b => b.cylinderLocalEuler);

                if (builder == null || builder.editPreviewEnabled) continue;

                List<SkinnedMeshRenderer> validRenderers = RimeRimeCapFitterPriority
                    .ClaimAvailableRenderers(builder, claimedRenderers)
                    .Where(r => r != null)
                    .ToList();
                if (validRenderers.Count == 0) continue;

                foreach (Renderer renderer in validRenderers)
                {
                    context.Observe(renderer);
                    renderers.Add(renderer);
                }

                foreach (ExclusionMaskEntry entry in builder.exclusionMasks)
                {
                    if (entry != null && entry.mask != null)
                    {
                        context.Observe(entry.mask);
                    }
                }

                configs.Add(new RimeRimeCapFitterPreviewConfig(
                    builder,
                    context.Observe(builder, b => b.radius),
                    context.Observe(builder, b => b.height),
                    context.Observe(builder, b => b.shrinkAmount),
                    context.Observe(builder, b => b.falloffCurve),
                    context.Observe(builder, b => b.curveVersion),
                    context.Observe(builder, b => b.maskVersion),
                    builder.CylinderWorldPosition,
                    builder.CylinderWorldEuler,
                    context.Observe(builder, b => b.blendShapeMode)));
            }

            if (configs.Count == 0 || renderers.Count == 0)
            {
                return ImmutableList<RenderGroup>.Empty;
            }

            return ImmutableList.Create(
                RenderGroup.For(renderers).WithData(new RimeRimeCapFitterPreviewConfigSet(configs.ToImmutable())));
        }

        public Task<IRenderFilterNode> Instantiate(
            RenderGroup group,
            IEnumerable<(Renderer, Renderer)> proxyPairs,
            ComputeContext context)
        {
            var configSet = group.GetData<RimeRimeCapFitterPreviewConfigSet>();
            var meshByOriginal = new Dictionary<Renderer, RimeRimePreviewMesh>();

            foreach (var (original, _) in proxyPairs)
            {
                if (!(original is SkinnedMeshRenderer smr)) continue;

                Mesh current = smr.sharedMesh;
                var previewShapes = new List<RimeRimePreviewShape>();

                foreach (RimeRimeCapFitterPreviewConfig config in configSet.Configs)
                {
                    if (config.Builder == null || config.Builder.targetRenderers == null || !config.Builder.targetRenderers.Contains(smr)) continue;

                    Mesh source = current ?? ResolveSourceMesh(config.Builder, smr);
                    if (source == null) continue;

                    string previewShapeName = "__RimeRimeCapFitterPreview_" + config.Builder.GetInstanceID();
                    current = RimeRimeCapFitterBuildHelpers.BuildMesh(
                        smr,
                        source,
                        previewShapeName,
                        config.CylinderPosition,
                        config.CylinderEuler,
                        config.Radius,
                        config.Height,
                        config.ShrinkAmount,
                        config.Mode,
                        config.FalloffCurve,
                        config.Builder.GetMasksForRenderer(smr));
                    previewShapes.Add(new RimeRimePreviewShape(current.GetBlendShapeIndex(previewShapeName), config.Builder));
                }

                if (current != null && previewShapes.Count > 0)
                {
                    meshByOriginal[original] = new RimeRimePreviewMesh(current, previewShapes.ToArray());
                }
            }

            return Task.FromResult<IRenderFilterNode>(new RimeRimeCapFitterPreviewNode(meshByOriginal));
        }
        private static Mesh ResolveSourceMesh(RimeRimeCapFitter builder, SkinnedMeshRenderer renderer)
        {
            if (renderer != null && renderer.sharedMesh != null)
            {
                return renderer.sharedMesh;
            }

            int rendererIndex = builder.targetRenderers.IndexOf(renderer);
            if (rendererIndex >= 0 && rendererIndex < builder.originalMeshes.Count)
            {
                return builder.originalMeshes[rendererIndex];
            }

            return null;
        }
    }



    internal readonly struct RimeRimePreviewMesh
    {
        public readonly Mesh Mesh;
        public readonly RimeRimePreviewShape[] Shapes;

        public RimeRimePreviewMesh(Mesh mesh, RimeRimePreviewShape[] shapes)
        {
            Mesh = mesh;
            Shapes = shapes;
        }
    }

    internal readonly struct RimeRimePreviewShape
    {
        public readonly int BlendShapeIndex;
        public readonly Behaviour Builder;

        public RimeRimePreviewShape(int blendShapeIndex, Behaviour builder)
        {
            BlendShapeIndex = blendShapeIndex;
            Builder = builder;
        }

        public float PreviewWeight => Builder != null && Builder.isActiveAndEnabled ? 100f : 0f;
    }
    internal readonly struct RimeRimeCapFitterPreviewConfigSet
    {
        public readonly ImmutableList<RimeRimeCapFitterPreviewConfig> Configs;

        public RimeRimeCapFitterPreviewConfigSet(ImmutableList<RimeRimeCapFitterPreviewConfig> configs)
        {
            Configs = configs;
        }
    }
    internal readonly struct RimeRimeCapFitterPreviewConfig
    {
        public readonly RimeRimeCapFitter Builder;
        public readonly float Radius;
        public readonly float Height;
        public readonly float ShrinkAmount;
        public readonly int CurveVersion;
        public readonly int MaskVersion;
        public readonly Vector3 CylinderPosition;
        public readonly Vector3 CylinderEuler;
        public readonly BlendShapeMode Mode;
        public readonly AnimationCurve FalloffCurve;

        public RimeRimeCapFitterPreviewConfig(
            RimeRimeCapFitter builder,
            float radius,
            float height,
            float shrinkAmount,
            AnimationCurve falloffCurve,
            int curveVersion,
            int maskVersion,
            Vector3 cylinderPosition,
            Vector3 cylinderEuler,
            BlendShapeMode mode)
        {
            Builder = builder;
            Radius = radius;
            Height = height;
            ShrinkAmount = shrinkAmount;
            FalloffCurve = falloffCurve;
            CurveVersion = curveVersion;
            MaskVersion = maskVersion;
            CylinderPosition = cylinderPosition;
            CylinderEuler = cylinderEuler;
            Mode = mode;
        }
    }

    internal sealed class RimeRimeCapFitterPreviewNode : IRenderFilterNode
    {
        private readonly Dictionary<Renderer, RimeRimePreviewMesh> _meshByOriginal;

        public RimeRimeCapFitterPreviewNode(Dictionary<Renderer, RimeRimePreviewMesh> meshByOriginal)
        {
            _meshByOriginal = meshByOriginal;
        }

        public RenderAspects WhatChanged => RenderAspects.Mesh | RenderAspects.Shapes;

        public void OnFrame(Renderer original, Renderer proxy)
        {
            if (!_meshByOriginal.TryGetValue(original, out RimeRimePreviewMesh previewMesh)) return;
            if (!(proxy is SkinnedMeshRenderer smr)) return;

            smr.sharedMesh = previewMesh.Mesh;
            foreach (RimeRimePreviewShape shape in previewMesh.Shapes)
            {
                if (shape.BlendShapeIndex >= 0 && shape.BlendShapeIndex < previewMesh.Mesh.blendShapeCount)
                {
                    smr.SetBlendShapeWeight(shape.BlendShapeIndex, shape.PreviewWeight);
                }
            }
        }
        public Task<IRenderFilterNode> Refresh(
            IEnumerable<(Renderer, Renderer)> proxyPairs,
            ComputeContext context,
            RenderAspects updatedAspects)
            => Task.FromResult<IRenderFilterNode>(null);

        public void Dispose()
        {
            foreach (RimeRimePreviewMesh previewMesh in _meshByOriginal.Values)
            {
                if (previewMesh.Mesh != null) Object.DestroyImmediate(previewMesh.Mesh);
            }
        }
    }

    internal static class RimeRimeCapFitterPriority
    {
        internal static IEnumerable<RimeRimeCapFitter> GetActiveBuildersInPriorityOrder(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return Enumerable.Empty<RimeRimeCapFitter>();
            }

            return GetActiveBuildersInPriorityOrder(
                avatarRoot.GetComponentsInChildren<RimeRimeCapFitter>(true));
        }

        internal static IEnumerable<RimeRimeCapFitter> GetActiveBuildersInPriorityOrder(
            IEnumerable<RimeRimeCapFitter> builders)
            => GetBuildersInPriorityOrder(builders)
                .Where(builder => builder.enabled);

        internal static IEnumerable<RimeRimeCapFitter> GetBuildersInPriorityOrder(
            IEnumerable<RimeRimeCapFitter> builders)
            => builders
                .Where(builder => builder != null)
                .OrderBy(BuildHierarchyPriorityKey)
                .ThenBy(builder => builder.GetInstanceID());

        internal static List<SkinnedMeshRenderer> ClaimAvailableRenderers(
            RimeRimeCapFitter builder,
            HashSet<SkinnedMeshRenderer> claimedRenderers)
        {
            if (builder == null || builder.targetRenderers == null)
            {
                return new List<SkinnedMeshRenderer>();
            }

            return builder.targetRenderers
                .Where(renderer => renderer != null)
                .Distinct()
                .ToList();
        }

        private static string BuildHierarchyPriorityKey(RimeRimeCapFitter builder)
        {
            var indices = new Stack<int>();
            Transform current = builder.transform;
            while (current != null)
            {
                indices.Push(current.GetSiblingIndex());
                current = current.parent;
            }

            return string.Join("/", indices.Select(index => index.ToString("D6")));
        }
    }
}

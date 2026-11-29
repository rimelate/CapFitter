using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading.Tasks;
using nadena.dev.ndmf;
using nadena.dev.ndmf.preview;
using UnityEditor.Animations;
using UnityEngine;

[assembly: ExportsPlugin(typeof(RimeRime.CapFitter.Editor.RimeRimeHoodieFitterPlugin))]

namespace RimeRime.CapFitter.Editor
{
    public class RimeRimeHoodieFitterPlugin : Plugin<RimeRimeHoodieFitterPlugin>
    {
        public override string QualifiedName => "com.rimerime.rimerimehoodiefitter";
        public override string DisplayName => "rimerime hoodiefitter";

        protected override void Configure()
        {
            InPhase(BuildPhase.Generating)
                .Run(new RimeRimeHoodieFitterPass())
                .PreviewingWith(new RimeRimeHoodieFitterRenderFilter());
        }
    }

    public class RimeRimeHoodieFitterPass : Pass<RimeRimeHoodieFitterPass>
    {
        protected override void Execute(BuildContext context)
        {
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(context.AvatarRootObject, false);

            var builders = RimeRimeHoodieFitterPriority
                .GetActiveBuildersInPriorityOrder(context.AvatarRootObject)
                .ToList();
            var claimedRenderers = new HashSet<SkinnedMeshRenderer>();

            foreach (RimeRimeHoodieFitter builder in builders)
            {
                try
                {
                    ProcessOne(builder, context, claimedRenderers);
                }
                catch (System.Exception ex)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime hoodiefitter] {builder.gameObject.name}: build processing failed.",
                        ex);
                }
            }
        }

        private static void ProcessOne(
            RimeRimeHoodieFitter builder,
            BuildContext context,
            HashSet<SkinnedMeshRenderer> claimedRenderers)
        {
            List<SkinnedMeshRenderer> validRenderers = RimeRimeHoodieFitterPriority
                .ClaimAvailableRenderers(builder, claimedRenderers)
                .Where(r => r != null)
                .ToList();

            if (validRenderers.Count == 0)
            {
                throw new System.InvalidOperationException(
                    $"[rimerime hoodiefitter] {builder.gameObject.name}: targetRenderers is empty.");
            }

            if (builder.fitProxyRenderers == null || builder.fitProxyRenderers.All(r => r == null))
            {
                throw new System.InvalidOperationException(
                    $"[rimerime hoodiefitter] {builder.gameObject.name}: fitProxyRenderers is empty.");
            }


            foreach (SkinnedMeshRenderer renderer in validRenderers)
            {
                Mesh sourceMesh = ResolveSourceMeshForBuild(builder, renderer);
                if (sourceMesh == null)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime hoodiefitter] {builder.gameObject.name}: {renderer.name} mesh is null.");
                }

                Mesh generated = RimeRimeCapFitterBuildHelpers.BuildHoodieMesh(
                    renderer,
                    sourceMesh,
                    builder.blendShapeName,
                    builder.fitProxyRenderers,
                    builder.invertProxyNormals,
                    builder.preferInnerProxySurface,
                    builder.innerTolerance,
                    builder.hairNormalDirectionBlend,
                    builder.stopRenderers,
                    builder.stopSurfaceOffset,
                    builder.GetMasksForRenderer(renderer));
                context.AssetSaver.SaveAsset(generated);
                renderer.sharedMesh = generated;

                int blendShapeIndex = generated.GetBlendShapeIndex(builder.blendShapeName);
                if (blendShapeIndex < 0)
                {
                    throw new System.InvalidOperationException(
                        $"[rimerime hoodiefitter] {builder.gameObject.name}: failed to generate blendshape {builder.blendShapeName} on {renderer.name}.");
                }

                float initialWeight = builder.generatedToggleObject == null || builder.toggleDefaultOn ? 100f : 0f;
                renderer.SetBlendShapeWeight(blendShapeIndex, initialWeight);
            }
            RimeRimeCapFitterBuildHelpers.RebuildToggleAnimatorForBuild(
                builder,
                builder.blendShapeName,
                builder.parameterName,
                builder.toggleDefaultOn,
                validRenderers,
                context);


            Object.DestroyImmediate(builder);
        }
        private static Mesh ResolveSourceMeshForBuild(RimeRimeHoodieFitter builder, SkinnedMeshRenderer renderer)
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

    internal sealed class RimeRimeHoodieFitterRenderFilter : IRenderFilter
    {
        private const string PreviewBlendShapeName = "__RimeRimeHoodieFitterPreview";

        public ImmutableList<RenderGroup> GetTargetGroups(ComputeContext context)
        {
            var builders = context.GetComponentsByType<RimeRimeHoodieFitter>();
            var configs = ImmutableList.CreateBuilder<RimeRimeHoodieFitterPreviewConfig>();
            var renderers = new HashSet<Renderer>();
            var claimedRenderers = new HashSet<SkinnedMeshRenderer>();

            foreach (RimeRimeHoodieFitter builder in RimeRimeHoodieFitterPriority.GetBuildersInPriorityOrder(builders))
            {
                context.Observe(builder, b => b.targetRenderers);
                context.Observe(builder, b => b.originalMeshes);
                context.Observe(builder, b => b.exclusionMasks);
                context.Observe(builder, b => b.fitProxyRenderers);
                context.Observe(builder, b => b.stopRenderers);
                context.Observe(builder, b => b.editPreviewEnabled);

                if (builder == null || builder.editPreviewEnabled) continue;
                if (builder.fitProxyRenderers == null || builder.fitProxyRenderers.All(r => r == null)) continue;

                List<SkinnedMeshRenderer> validRenderers = RimeRimeHoodieFitterPriority
                    .ClaimAvailableRenderers(builder, claimedRenderers)
                    .Where(r => r != null)
                    .ToList();
                if (validRenderers.Count == 0) continue;

                foreach (Renderer renderer in validRenderers)
                {
                    context.Observe(renderer);
                    renderers.Add(renderer);
                }

                foreach (Renderer proxyRenderer in (builder.fitProxyRenderers ?? new List<Renderer>()).Where(r => r != null))
                {
                    context.Observe(proxyRenderer);
                }

                foreach (Renderer stopRenderer in (builder.stopRenderers ?? new List<Renderer>()).Where(r => r != null))
                {
                    context.Observe(stopRenderer);
                }

                foreach (ExclusionMaskEntry entry in builder.exclusionMasks ?? new List<ExclusionMaskEntry>())
                {
                    if (entry != null && entry.mask != null)
                    {
                        context.Observe(entry.mask);
                    }
                }

                configs.Add(new RimeRimeHoodieFitterPreviewConfig(
                    builder,
                    context.Observe(builder, b => b.invertProxyNormals),
                    context.Observe(builder, b => b.preferInnerProxySurface),
                    context.Observe(builder, b => b.innerTolerance),
                    context.Observe(builder, b => b.hairNormalDirectionBlend),
                    context.Observe(builder, b => b.stopSurfaceOffset),
                    context.Observe(builder, b => b.maskVersion)));
            }

            if (configs.Count == 0 || renderers.Count == 0)
            {
                return ImmutableList<RenderGroup>.Empty;
            }

            return ImmutableList.Create(
                RenderGroup.For(renderers).WithData(new RimeRimeHoodieFitterPreviewConfigSet(configs.ToImmutable())));
        }

        public Task<IRenderFilterNode> Instantiate(
            RenderGroup group,
            IEnumerable<(Renderer, Renderer)> proxyPairs,
            ComputeContext context)
        {
            var configSet = group.GetData<RimeRimeHoodieFitterPreviewConfigSet>();
            var meshByOriginal = new Dictionary<Renderer, RimeRimePreviewMesh>();

            foreach (var (original, _) in proxyPairs)
            {
                if (!(original is SkinnedMeshRenderer smr)) continue;

                Mesh current = smr.sharedMesh;
                var previewShapes = new List<RimeRimePreviewShape>();

                foreach (RimeRimeHoodieFitterPreviewConfig config in configSet.Configs)
                {
                    if (config.Builder == null || config.Builder.targetRenderers == null || !config.Builder.targetRenderers.Contains(smr)) continue;

                    Mesh source = current ?? ResolveSourceMesh(config.Builder, smr);
                    if (source == null) continue;

                    string previewShapeName = PreviewBlendShapeName + "_" + config.Builder.GetInstanceID();
                    current = RimeRimeCapFitterBuildHelpers.BuildHoodieMesh(
                        smr,
                        source,
                        previewShapeName,
                        config.Builder.fitProxyRenderers,
                        config.InvertProxyNormals,
                        config.PreferInnerProxySurface,
                        config.InnerTolerance,
                        config.HairNormalDirectionBlend,
                        config.Builder.stopRenderers,
                        config.StopSurfaceOffset,
                        config.Builder.GetMasksForRenderer(smr));
                    previewShapes.Add(new RimeRimePreviewShape(current.GetBlendShapeIndex(previewShapeName), config.Builder));
                }

                if (current != null && previewShapes.Count > 0)
                {
                    meshByOriginal[original] = new RimeRimePreviewMesh(current, previewShapes.ToArray());
                }
            }

            return Task.FromResult<IRenderFilterNode>(new RimeRimeHoodieFitterPreviewNode(meshByOriginal));
        }
        private static Mesh ResolveSourceMesh(RimeRimeHoodieFitter builder, SkinnedMeshRenderer renderer)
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


    internal readonly struct RimeRimeHoodieFitterPreviewConfigSet
    {
        public readonly ImmutableList<RimeRimeHoodieFitterPreviewConfig> Configs;

        public RimeRimeHoodieFitterPreviewConfigSet(ImmutableList<RimeRimeHoodieFitterPreviewConfig> configs)
        {
            Configs = configs;
        }
    }
    internal readonly struct RimeRimeHoodieFitterPreviewConfig
    {
        public readonly RimeRimeHoodieFitter Builder;
        public readonly bool InvertProxyNormals;
        public readonly bool PreferInnerProxySurface;
        public readonly float InnerTolerance;
        public readonly float HairNormalDirectionBlend;
        public readonly float StopSurfaceOffset;
        public readonly int MaskVersion;

        public RimeRimeHoodieFitterPreviewConfig(
            RimeRimeHoodieFitter builder,
            bool invertProxyNormals,
            bool preferInnerProxySurface,
            float innerTolerance,
            float hairNormalDirectionBlend,
            float stopSurfaceOffset,
            int maskVersion)
        {
            Builder = builder;
            InvertProxyNormals = invertProxyNormals;
            PreferInnerProxySurface = preferInnerProxySurface;
            InnerTolerance = innerTolerance;
            HairNormalDirectionBlend = hairNormalDirectionBlend;
            StopSurfaceOffset = stopSurfaceOffset;
            MaskVersion = maskVersion;
        }
    }

    internal sealed class RimeRimeHoodieFitterPreviewNode : IRenderFilterNode
    {
        private const string PreviewBlendShapeName = "__RimeRimeHoodieFitterPreview";
        private readonly Dictionary<Renderer, RimeRimePreviewMesh> _meshByOriginal;

        public RimeRimeHoodieFitterPreviewNode(Dictionary<Renderer, RimeRimePreviewMesh> meshByOriginal)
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

    internal static class RimeRimeHoodieFitterPriority
    {
        internal static IEnumerable<RimeRimeHoodieFitter> GetActiveBuildersInPriorityOrder(GameObject avatarRoot)
        {
            if (avatarRoot == null)
            {
                return Enumerable.Empty<RimeRimeHoodieFitter>();
            }

            return GetActiveBuildersInPriorityOrder(
                avatarRoot.GetComponentsInChildren<RimeRimeHoodieFitter>(true));
        }

        internal static IEnumerable<RimeRimeHoodieFitter> GetActiveBuildersInPriorityOrder(
            IEnumerable<RimeRimeHoodieFitter> builders)
            => GetBuildersInPriorityOrder(builders)
                .Where(builder => builder.enabled);

        internal static IEnumerable<RimeRimeHoodieFitter> GetBuildersInPriorityOrder(
            IEnumerable<RimeRimeHoodieFitter> builders)
            => builders
                .Where(builder => builder != null)
                .OrderBy(BuildHierarchyPriorityKey)
                .ThenBy(builder => builder.GetInstanceID());

        internal static List<SkinnedMeshRenderer> ClaimAvailableRenderers(
            RimeRimeHoodieFitter builder,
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

        private static string BuildHierarchyPriorityKey(RimeRimeHoodieFitter builder)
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

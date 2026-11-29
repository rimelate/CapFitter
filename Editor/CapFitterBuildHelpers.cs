using System.Collections.Generic;
using System.IO;
using System.Linq;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VRC.SDK3.Avatars.Components;
using VRC.SDK3.Avatars.ScriptableObjects;

namespace RimeRime.CapFitter.Editor
{
    internal static class RimeRimeCapFitterBuildHelpers
    {
        // Undo can replace serialized lists after their meshes were destroyed. Keep live ownership separately.
        private static readonly Dictionary<Component, List<FitterEditPreviewMesh>> LiveEditPreviews =
            new Dictionary<Component, List<FitterEditPreviewMesh>>();

        internal static int CountChangedVertices(Mesh mesh, string shapeName)
        {
            int index = mesh.GetBlendShapeIndex(shapeName);
            if (index < 0 || mesh.GetBlendShapeFrameCount(index) == 0) return 0;
            var deltas = new Vector3[mesh.vertexCount];
            mesh.GetBlendShapeFrameVertices(index, mesh.GetBlendShapeFrameCount(index) - 1, deltas, null, null);
            return deltas.Count(delta => delta.sqrMagnitude > 1e-12f);
        }

        internal static Mesh BuildHoodieMesh(
            SkinnedMeshRenderer renderer,
            Mesh sourceMesh,
            string blendShapeName,
            IEnumerable<Renderer> proxyRenderers,
            bool invertProxyNormals,
            bool preferInnerProxySurface,
            float innerTolerance,
            float hairNormalDirectionBlend,
            IEnumerable<Renderer> stopRenderers,
            float stopSurfaceOffset,
            Texture2D[] exclusionMasks = null)
        {
            Mesh sanitizedSourceMesh = CreateMeshWithoutBlendShape(sourceMesh, blendShapeName);
            bool destroySanitizedSourceMesh = sanitizedSourceMesh != sourceMesh;
            Vector3[] workingVertices =
                RimeRimeFitterGeometry.GetCurrentDeformedVertices(renderer, sanitizedSourceMesh);
            SkinningData skinningData = BuildSkinningData(renderer, sanitizedSourceMesh);
            Vector3[] workingNormals = BuildCurrentDeformedNormals(sanitizedSourceMesh, skinningData);
            Vector2[] uv = sanitizedSourceMesh.uv;
            int[] vertexMaterialSlots = BuildVertexMaterialSlots(sanitizedSourceMesh);
            PreparedMaskSet preparedMasks = PrepareMasks(exclusionMasks);
            Mesh newMesh = Object.Instantiate(sanitizedSourceMesh);
            newMesh.name = sourceMesh.name + "_" + blendShapeName;

            try
            {
                if (destroySanitizedSourceMesh)
                {
                    Object.DestroyImmediate(sanitizedSourceMesh);
                }

                Vector3 proxyInteriorReferencePoint = BuildBoundsCenter(workingVertices);
                List<ProxyTriangle> proxyTriangles = BuildProxyTriangles(
                    proxyRenderers,
                    renderer.transform,
                    proxyInteriorReferencePoint);
                List<ProxyTriangle> stopTriangles = BuildProxyTriangles(stopRenderers, renderer.transform);
                if (proxyTriangles.Count == 0)
                {
                    newMesh.AddBlendShapeFrame(
                        blendShapeName,
                        100f,
                        new Vector3[workingVertices.Length],
                        new Vector3[workingVertices.Length],
                        new Vector3[workingVertices.Length]);
                    return newMesh;
                }

                Vector3[] deltaVertices = new Vector3[workingVertices.Length];
                Vector3[] deltaNormals = new Vector3[workingVertices.Length];
                Vector3[] deltaTangents = new Vector3[workingVertices.Length];
                Vector3[] fittedVertices = (Vector3[])workingVertices.Clone();
                bool[] affectedVertices = new bool[workingVertices.Length];
                float[] requiredInsideDistances = new float[workingVertices.Length];

                float safeInnerTolerance = Mathf.Max(0f, innerTolerance);
                float safeHairNormalDirectionBlend = Mathf.Clamp01(hairNormalDirectionBlend);

                for (int i = 0; i < workingVertices.Length; i++)
                {
                    int materialSlot = i < vertexMaterialSlots.Length ? vertexMaterialSlots[i] : -1;
                    Texture2D mask = ResolveMaskForSlot(preparedMasks.Masks, materialSlot);
                    float applyValue = SampleMask(mask, uv, i);
                    if (applyValue <= 0.001f)
                    {
                        continue;
                    }

                    Vector3 vertex = workingVertices[i];
                    if (!TryFindClosestProxyPoint(
                            vertex,
                            proxyTriangles,
                            preferInnerProxySurface,
                            out Vector3 closestPoint,
                            out Vector3 closestNormal,
                            out bool closestFacesProxyInterior,
                            out float closestDistance))
                    {
                        continue;
                    }

                    Vector3 inwardNormal = ResolveProxyInteriorDirection(
                        closestNormal,
                        closestFacesProxyInterior,
                        invertProxyNormals);
                    Vector3 outwardNormal = -inwardNormal;
                    float signedOutwardDistance = Vector3.Dot(vertex - closestPoint, outwardNormal);
                    bool isOutsideHoodie = signedOutwardDistance > 0f;
                    bool isTooCloseInside = signedOutwardDistance > -safeInnerTolerance;
                    if (!isOutsideHoodie && !isTooCloseInside)
                    {
                        continue;
                    }

                    const float forcedInsideOffset = 0.001f;
                    float targetInsideDistance = isOutsideHoodie
                        ? forcedInsideOffset
                        : safeInnerTolerance;
                    Vector3 hairShrinkDirection = ResolveHairShrinkDirection(workingNormals, i, inwardNormal);
                    Vector3 moveDirection = BlendShrinkDirection(
                        inwardNormal,
                        hairShrinkDirection,
                        safeHairNormalDirectionBlend);
                    Vector3 targetPoint = CalculateDirectionalInsideTarget(
                        vertex,
                        closestPoint,
                        outwardNormal,
                        inwardNormal,
                        moveDirection,
                        signedOutwardDistance,
                        targetInsideDistance);
                    targetPoint = ClampTargetBeforeStopSurface(
                        vertex,
                        targetPoint,
                        stopTriangles,
                        Mathf.Max(0f, stopSurfaceOffset));

                    float influence = applyValue;
                    if (influence <= 0.0001f)
                    {
                        continue;
                    }

                    Vector3 skinnedDelta = (targetPoint - vertex) * influence;
                    fittedVertices[i] = vertex + skinnedDelta;
                    affectedVertices[i] = true;
                    requiredInsideDistances[i] = targetInsideDistance;
                }

                ApplyHoodieDeltaFilter(
                    workingVertices,
                    fittedVertices,
                    affectedVertices,
                    requiredInsideDistances,
                    sanitizedSourceMesh,
                    proxyTriangles,
                    preferInnerProxySurface,
                    invertProxyNormals,
                    stopTriangles,
                    Mathf.Max(0f, stopSurfaceOffset));

                for (int i = 0; i < workingVertices.Length; i++)
                {
                    if (!affectedVertices[i])
                    {
                        continue;
                    }

                    Vector3 skinnedDelta = fittedVertices[i] - workingVertices[i];
                    deltaVertices[i] = ConvertSkinnedDeltaToBlendShapeDelta(skinningData, i, skinnedDelta);
                }

                newMesh.AddBlendShapeFrame(blendShapeName, 100f, deltaVertices, deltaNormals, deltaTangents);
                return newMesh;
            }
            finally
            {
                preparedMasks.Dispose();
            }
        }

        internal static Mesh BuildMesh(
            SkinnedMeshRenderer renderer,
            Mesh sourceMesh,
            string blendShapeName,
            Vector3 cylinderPosition,
            Vector3 cylinderEuler,
            float radius,
            float height,
            float shrinkAmount,
            BlendShapeMode mode = BlendShapeMode.Shrink,
            AnimationCurve falloffCurve = null,
            Texture2D[] exclusionMasks = null,
            IEnumerable<string> ignoredBlendShapes = null,
            CapFitterMeshDiagnostics diagnostics = null)
        {
            Mesh sanitizedSourceMesh = CreateMeshWithoutBlendShape(sourceMesh, blendShapeName);
            bool destroySanitizedSourceMesh = sanitizedSourceMesh != sourceMesh;
            Vector3[] workingVertices;
            var previousWeights = CaptureShapeWeights(renderer);
            try
            {
                // Each hat must be fitted against the base hairstyle, even when another hat starts on.
                if (ignoredBlendShapes != null && renderer.sharedMesh != null)
                    foreach (string name in ignoredBlendShapes)
                    {
                        int index = renderer.sharedMesh.GetBlendShapeIndex(name);
                        if (index >= 0) renderer.SetBlendShapeWeight(index, 0);
                    }
                workingVertices = RimeRimeFitterGeometry.GetCurrentDeformedVertices(renderer, sanitizedSourceMesh, diagnostics?.Geometry);
            }
            finally { RestoreShapeWeights(renderer, previousWeights); }
            SkinningData skinningData = BuildSkinningData(renderer, sanitizedSourceMesh);
            Vector2[] uv = sanitizedSourceMesh.uv;
            int[] vertexMaterialSlots = BuildVertexMaterialSlots(sanitizedSourceMesh);
            PreparedMaskSet preparedMasks = PrepareMasks(exclusionMasks);
            Mesh newMesh = Object.Instantiate(sanitizedSourceMesh);
            newMesh.name = sourceMesh.name + "_" + blendShapeName;

            try
            {
                if (destroySanitizedSourceMesh)
                {
                    Object.DestroyImmediate(sanitizedSourceMesh);
                }

                Vector3[] deltaVertices = new Vector3[workingVertices.Length];
                Vector3[] deltaNormals = new Vector3[workingVertices.Length];
                Vector3[] deltaTangents = new Vector3[workingVertices.Length];

                Transform rendererTransform = renderer.transform;
                Quaternion worldRotation = Quaternion.Euler(cylinderEuler);
                Matrix4x4 rendererToWorld = rendererTransform.localToWorldMatrix;
                Matrix4x4 worldToRenderer = rendererTransform.worldToLocalMatrix;
                Vector3 worldUp = worldRotation * Vector3.up;
                Vector3 worldRight = worldRotation * Vector3.right;
                Vector3 worldForward = worldRotation * Vector3.forward;

                for (int i = 0; i < workingVertices.Length; i++)
                {
                    Vector3 vertex = workingVertices[i];
                    Vector3 worldVertex = rendererToWorld.MultiplyPoint3x4(vertex);
                    diagnostics?.ObservePosition(worldVertex, cylinderPosition, worldUp);
                    int materialSlot = i < vertexMaterialSlots.Length ? vertexMaterialSlots[i] : -1;
                    Texture2D mask = ResolveMaskForSlot(preparedMasks.Masks, materialSlot);
                    float applyValue = SampleMask(mask, uv, i);
                    if (applyValue <= 0.001f)
                    {
                        if (diagnostics != null) diagnostics.MaskExcluded++;
                        continue;
                    }

                    if (!RimeRimeCapCylinderInfluence.TryEvaluate(
                            worldVertex,
                            cylinderPosition,
                            worldUp,
                            worldRight,
                            worldForward,
                            radius,
                            height,
                            shrinkAmount,
                            mode,
                            falloffCurve,
                            out Vector3 targetPoint,
                            out float influenceWeight,
                            out CapCylinderRejection rejection))
                    {
                        diagnostics?.Reject(rejection);
                        continue;
                    }

                    influenceWeight *= applyValue;
                    if (influenceWeight <= 0.0001f)
                    {
                        if (diagnostics != null) diagnostics.CombinedWeightExcluded++;
                        continue;
                    }

                    Vector3 worldDelta = (targetPoint - worldVertex) * influenceWeight;
                    Vector3 skinnedDelta = worldToRenderer.MultiplyVector(worldDelta);
                    deltaVertices[i] = ConvertSkinnedDeltaToBlendShapeDelta(skinningData, i, skinnedDelta);
                    diagnostics?.ObserveDelta(deltaVertices[i]);
                }

                newMesh.AddBlendShapeFrame(blendShapeName, 100f, deltaVertices, deltaNormals, deltaTangents);
                return newMesh;
            }
            finally
            {
                preparedMasks.Dispose();
            }
        }

        private static Vector3[] BuildCurrentDeformedNormals(Mesh sourceMesh, SkinningData skinningData)
        {
            if (sourceMesh == null)
            {
                return new Vector3[0];
            }

            Vector3[] sourceNormals = sourceMesh.normals;
            if (sourceNormals == null || sourceNormals.Length != sourceMesh.vertexCount)
            {
                return new Vector3[sourceMesh.vertexCount];
            }

            var normals = new Vector3[sourceNormals.Length];
            for (int i = 0; i < sourceNormals.Length; i++)
            {
                Vector3 normal = sourceNormals[i];
                if (normal.sqrMagnitude <= 0.0000001f)
                {
                    continue;
                }

                if (skinningData.IsValid && i < skinningData.BoneWeights.Length)
                {
                    Matrix4x4 skinMatrix = BuildWeightedSkinMatrix(skinningData, skinningData.BoneWeights[i]);
                    if (Mathf.Abs(skinMatrix.determinant) > 0.000001f)
                    {
                        normal = skinMatrix.MultiplyVector(normal);
                    }
                }

                normals[i] = normal.sqrMagnitude > 0.0000001f ? normal.normalized : Vector3.zero;
            }

            return normals;
        }

        private static Vector3 ResolveHairShrinkDirection(Vector3[] normals, int vertexIndex, Vector3 fallbackDirection)
        {
            if (normals == null || vertexIndex < 0 || vertexIndex >= normals.Length)
            {
                return fallbackDirection;
            }

            Vector3 normal = normals[vertexIndex];
            if (normal.sqrMagnitude <= 0.0000001f)
            {
                return fallbackDirection;
            }

            return -normal.normalized;
        }

        private static Vector3 BlendShrinkDirection(
            Vector3 hoodieInwardDirection,
            Vector3 hairShrinkDirection,
            float hairNormalDirectionBlend)
        {
            const float MinimumInwardDot = 0.35f;
            Vector3 hoodieDirection = hoodieInwardDirection.sqrMagnitude > 0.0000001f
                ? hoodieInwardDirection.normalized
                : Vector3.forward;
            Vector3 hairDirection = hairShrinkDirection.sqrMagnitude > 0.0000001f
                ? hairShrinkDirection.normalized
                : hoodieDirection;

            float hairInwardDot = Vector3.Dot(hairDirection, hoodieDirection);
            if (hairInwardDot <= 0.0001f)
            {
                return hoodieDirection;
            }

            float blend = Mathf.Clamp01(hairNormalDirectionBlend);
            blend *= Mathf.Clamp01(hairInwardDot / MinimumInwardDot);
            Vector3 blended = Vector3.Slerp(hoodieDirection, hairDirection, blend);
            if (blended.sqrMagnitude <= 0.0000001f)
            {
                blended = Vector3.Lerp(hoodieDirection, hairDirection, blend);
            }

            if (blended.sqrMagnitude <= 0.0000001f)
            {
                return hoodieDirection;
            }

            blended.Normalize();
            float blendedInwardDot = Vector3.Dot(blended, hoodieDirection);
            if (blendedInwardDot < MinimumInwardDot)
            {
                float restore = Mathf.InverseLerp(-1f, MinimumInwardDot, blendedInwardDot);
                blended = Vector3.Slerp(hoodieDirection, blended, restore);
            }

            return blended.sqrMagnitude > 0.0000001f ? blended.normalized : hoodieDirection;
        }

        private static Vector3 CalculateDirectionalInsideTarget(
            Vector3 vertex,
            Vector3 closestPoint,
            Vector3 outwardNormal,
            Vector3 inwardNormal,
            Vector3 moveDirection,
            float signedOutwardDistance,
            float targetInsideDistance)
        {
            Vector3 fallback = closestPoint + inwardNormal * targetInsideDistance;
            if (moveDirection.sqrMagnitude <= 0.0000001f || outwardNormal.sqrMagnitude <= 0.0000001f)
            {
                return fallback;
            }

            float directionOutward = Vector3.Dot(moveDirection.normalized, outwardNormal.normalized);
            if (directionOutward >= -0.0001f)
            {
                return fallback;
            }

            float moveDistance = (-targetInsideDistance - signedOutwardDistance) / directionOutward;
            if (moveDistance <= 0f || float.IsNaN(moveDistance) || float.IsInfinity(moveDistance))
            {
                return fallback;
            }

            float fallbackDistance = Vector3.Distance(vertex, fallback);
            float maxMoveDistance = Mathf.Max(fallbackDistance * 2.5f, fallbackDistance + 0.02f);
            if (moveDistance > maxMoveDistance)
            {
                return fallback;
            }

            return vertex + moveDirection.normalized * moveDistance;
        }

        private static void ApplyHoodieDeltaFilter(
            Vector3[] originalVertices,
            Vector3[] fittedVertices,
            bool[] affectedVertices,
            float[] requiredInsideDistances,
            Mesh sourceMesh,
            List<ProxyTriangle> proxyTriangles,
            bool preferInnerProxySurface,
            bool invertProxyNormals,
            List<ProxyTriangle> stopTriangles,
            float stopSurfaceOffset)
        {
            if (originalVertices == null ||
                fittedVertices == null ||
                affectedVertices == null ||
                sourceMesh == null)
            {
                return;
            }

            List<int>[] adjacency = BuildVertexAdjacency(sourceMesh);
            Vector3[] filteredVertices = (Vector3[])fittedVertices.Clone();
            int count = System.Math.Min(
                originalVertices.Length,
                System.Math.Min(fittedVertices.Length, affectedVertices.Length));

            for (int i = 0; i < count; i++)
            {
                if (!affectedVertices[i] || i >= adjacency.Length || adjacency[i].Count == 0)
                {
                    continue;
                }

                Vector3 currentDelta = fittedVertices[i] - originalVertices[i];
                float currentMagnitude = currentDelta.magnitude;
                Vector3 neighborDeltaSum = Vector3.zero;
                float neighborMagnitudeSum = 0f;
                int neighborCount = 0;

                foreach (int neighborIndex in adjacency[i])
                {
                    if (neighborIndex < 0 ||
                        neighborIndex >= count ||
                        !affectedVertices[neighborIndex])
                    {
                        continue;
                    }

                    Vector3 neighborDelta = fittedVertices[neighborIndex] - originalVertices[neighborIndex];
                    neighborDeltaSum += neighborDelta;
                    neighborMagnitudeSum += neighborDelta.magnitude;
                    neighborCount++;
                }

                if (neighborCount == 0)
                {
                    continue;
                }

                Vector3 averageDelta = neighborDeltaSum / neighborCount;
                float averageMagnitude = neighborMagnitudeSum / neighborCount;
                float maxExpectedMagnitude = Mathf.Max(averageMagnitude * 2.5f, averageMagnitude + 0.015f);

                Vector3 filteredDelta = currentDelta;
                if (currentMagnitude > maxExpectedMagnitude)
                {
                    filteredDelta = Vector3.Lerp(currentDelta, averageDelta, 0.85f);
                }
                else if (neighborCount >= 2)
                {
                    filteredDelta = Vector3.Lerp(currentDelta, averageDelta, 0.25f);
                }

                Vector3 filtered = originalVertices[i] + filteredDelta;
                float requiredInsideDistance = requiredInsideDistances != null && i < requiredInsideDistances.Length
                    ? Mathf.Max(0.001f, requiredInsideDistances[i])
                    : 0.001f;
                filtered = KeepPointInsideProxy(
                    filtered,
                    requiredInsideDistance,
                    proxyTriangles,
                    preferInnerProxySurface,
                    invertProxyNormals);
                filtered = ClampTargetBeforeStopSurface(
                    originalVertices[i],
                    filtered,
                    stopTriangles,
                    stopSurfaceOffset);

                filteredVertices[i] = filtered;
            }

            for (int i = 0; i < count; i++)
            {
                if (affectedVertices[i])
                {
                    fittedVertices[i] = filteredVertices[i];
                }
            }
        }

        private static List<int>[] BuildVertexAdjacency(Mesh mesh)
        {
            int vertexCount = mesh != null ? mesh.vertexCount : 0;
            var adjacencySets = new HashSet<int>[vertexCount];
            for (int i = 0; i < vertexCount; i++)
            {
                adjacencySets[i] = new HashSet<int>();
            }

            if (mesh == null)
            {
                return adjacencySets.Select(set => set.ToList()).ToArray();
            }

            for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
            {
                if (mesh.GetTopology(subMeshIndex) != MeshTopology.Triangles)
                {
                    continue;
                }

                int[] indices = mesh.GetTriangles(subMeshIndex);
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    AddAdjacencyEdge(adjacencySets, indices[i], indices[i + 1]);
                    AddAdjacencyEdge(adjacencySets, indices[i + 1], indices[i + 2]);
                    AddAdjacencyEdge(adjacencySets, indices[i + 2], indices[i]);
                }
            }

            return adjacencySets.Select(set => set.ToList()).ToArray();
        }

        private static void AddAdjacencyEdge(HashSet<int>[] adjacencySets, int a, int b)
        {
            if (a < 0 || b < 0 || a >= adjacencySets.Length || b >= adjacencySets.Length || a == b)
            {
                return;
            }

            adjacencySets[a].Add(b);
            adjacencySets[b].Add(a);
        }

        private static Vector3 KeepPointInsideProxy(
            Vector3 point,
            float requiredInsideDistance,
            List<ProxyTriangle> proxyTriangles,
            bool preferInnerProxySurface,
            bool invertProxyNormals)
        {
            if (!TryFindClosestProxyPoint(
                    point,
                    proxyTriangles,
                    preferInnerProxySurface,
                    out Vector3 closestPoint,
                    out Vector3 closestNormal,
                    out bool closestFacesProxyInterior,
                    out float closestDistance))
            {
                return point;
            }

            Vector3 inwardNormal = ResolveProxyInteriorDirection(
                closestNormal,
                closestFacesProxyInterior,
                invertProxyNormals);
            Vector3 outwardNormal = -inwardNormal;
            float signedOutwardDistance = Vector3.Dot(point - closestPoint, outwardNormal);
            if (signedOutwardDistance <= -requiredInsideDistance)
            {
                return point;
            }

            return closestPoint + inwardNormal * requiredInsideDistance;
        }

        private static SkinningData BuildSkinningData(SkinnedMeshRenderer renderer, Mesh mesh)
        {
            if (renderer == null || mesh == null)
            {
                return SkinningData.Identity;
            }

            BoneWeight[] boneWeights = mesh.boneWeights;
            Matrix4x4[] bindposes = mesh.bindposes;
            Transform[] bones = renderer.bones;
            if (boneWeights == null || boneWeights.Length != mesh.vertexCount ||
                bindposes == null || bindposes.Length == 0 ||
                bones == null || bones.Length == 0)
            {
                return SkinningData.Identity;
            }

            Matrix4x4[] boneMatrices = new Matrix4x4[bindposes.Length];
            Matrix4x4 worldToRenderer = renderer.transform.worldToLocalMatrix;
            for (int i = 0; i < boneMatrices.Length; i++)
            {
                Transform bone = i < bones.Length ? bones[i] : null;
                boneMatrices[i] = bone != null
                    ? worldToRenderer * bone.localToWorldMatrix * bindposes[i]
                    : Matrix4x4.identity;
            }

            return new SkinningData(boneWeights, boneMatrices);
        }

        private static Vector3 ConvertSkinnedDeltaToBlendShapeDelta(SkinningData skinningData, int vertexIndex, Vector3 skinnedDelta)
        {
            if (!skinningData.IsValid || vertexIndex < 0 || vertexIndex >= skinningData.BoneWeights.Length)
            {
                return skinnedDelta;
            }

            Matrix4x4 skinMatrix = BuildWeightedSkinMatrix(skinningData, skinningData.BoneWeights[vertexIndex]);
            if (Mathf.Abs(skinMatrix.determinant) <= 0.000001f)
            {
                return skinnedDelta;
            }

            return skinMatrix.inverse.MultiplyVector(skinnedDelta);
        }

        private static Matrix4x4 BuildWeightedSkinMatrix(SkinningData skinningData, BoneWeight weight)
        {
            Matrix4x4 matrix = default;
            AddWeightedMatrix(ref matrix, skinningData.BoneMatrices, weight.boneIndex0, weight.weight0);
            AddWeightedMatrix(ref matrix, skinningData.BoneMatrices, weight.boneIndex1, weight.weight1);
            AddWeightedMatrix(ref matrix, skinningData.BoneMatrices, weight.boneIndex2, weight.weight2);
            AddWeightedMatrix(ref matrix, skinningData.BoneMatrices, weight.boneIndex3, weight.weight3);
            return matrix;
        }

        private static void AddWeightedMatrix(ref Matrix4x4 target, Matrix4x4[] matrices, int index, float weight)
        {
            if (weight <= 0f || matrices == null || index < 0 || index >= matrices.Length)
            {
                return;
            }

            Matrix4x4 matrix = matrices[index];
            for (int row = 0; row < 4; row++)
            {
                for (int column = 0; column < 4; column++)
                {
                    target[row, column] += matrix[row, column] * weight;
                }
            }
        }

        private readonly struct SkinningData
        {
            public static readonly SkinningData Identity = new SkinningData(null, null);

            public readonly BoneWeight[] BoneWeights;
            public readonly Matrix4x4[] BoneMatrices;

            public bool IsValid => BoneWeights != null && BoneMatrices != null;

            public SkinningData(BoneWeight[] boneWeights, Matrix4x4[] boneMatrices)
            {
                BoneWeights = boneWeights;
                BoneMatrices = boneMatrices;
            }
        }

        private static Mesh CreateMeshWithoutBlendShape(Mesh sourceMesh, string excludedBlendShapeName)
        {
            if (sourceMesh == null || sourceMesh.GetBlendShapeIndex(excludedBlendShapeName) < 0)
            {
                return sourceMesh;
            }

            Mesh rebuiltMesh = new Mesh
            {
                name = sourceMesh.name + "_No" + excludedBlendShapeName,
                indexFormat = sourceMesh.indexFormat,
                vertices = sourceMesh.vertices,
                normals = sourceMesh.normals,
                tangents = sourceMesh.tangents,
                colors = sourceMesh.colors,
                uv = sourceMesh.uv,
                uv2 = sourceMesh.uv2,
                uv3 = sourceMesh.uv3,
                uv4 = sourceMesh.uv4,
                bindposes = sourceMesh.bindposes,
                boneWeights = sourceMesh.boneWeights,
                bounds = sourceMesh.bounds
            };

            rebuiltMesh.subMeshCount = sourceMesh.subMeshCount;
            for (int subMeshIndex = 0; subMeshIndex < sourceMesh.subMeshCount; subMeshIndex++)
            {
                rebuiltMesh.SetIndices(
                    sourceMesh.GetIndices(subMeshIndex),
                    sourceMesh.GetTopology(subMeshIndex),
                    subMeshIndex,
                    false);
            }

            Vector2[] uv5 = sourceMesh.uv5;
            Vector2[] uv6 = sourceMesh.uv6;
            Vector2[] uv7 = sourceMesh.uv7;
            Vector2[] uv8 = sourceMesh.uv8;
            if (uv5 != null && uv5.Length > 0) rebuiltMesh.uv5 = uv5;
            if (uv6 != null && uv6.Length > 0) rebuiltMesh.uv6 = uv6;
            if (uv7 != null && uv7.Length > 0) rebuiltMesh.uv7 = uv7;
            if (uv8 != null && uv8.Length > 0) rebuiltMesh.uv8 = uv8;

            for (int shapeIndex = 0; shapeIndex < sourceMesh.blendShapeCount; shapeIndex++)
            {
                string blendShapeName = sourceMesh.GetBlendShapeName(shapeIndex);
                if (blendShapeName == excludedBlendShapeName)
                {
                    continue;
                }

                int frameCount = sourceMesh.GetBlendShapeFrameCount(shapeIndex);
                for (int frameIndex = 0; frameIndex < frameCount; frameIndex++)
                {
                    Vector3[] frameDeltaVertices = new Vector3[sourceMesh.vertexCount];
                    Vector3[] frameDeltaNormals = new Vector3[sourceMesh.vertexCount];
                    Vector3[] frameDeltaTangents = new Vector3[sourceMesh.vertexCount];
                    sourceMesh.GetBlendShapeFrameVertices(shapeIndex, frameIndex, frameDeltaVertices, frameDeltaNormals, frameDeltaTangents);
                    float frameWeight = sourceMesh.GetBlendShapeFrameWeight(shapeIndex, frameIndex);
                    rebuiltMesh.AddBlendShapeFrame(blendShapeName, frameWeight, frameDeltaVertices, frameDeltaNormals, frameDeltaTangents);
                }
            }

            return rebuiltMesh;
        }

        private static int[] BuildVertexMaterialSlots(Mesh mesh)
        {
            var slots = Enumerable.Repeat(-1, mesh != null ? mesh.vertexCount : 0).ToArray();
            if (mesh == null)
            {
                return slots;
            }

            for (int subMeshIndex = 0; subMeshIndex < mesh.subMeshCount; subMeshIndex++)
            {
                int[] indices = mesh.GetIndices(subMeshIndex);
                for (int i = 0; i < indices.Length; i++)
                {
                    int vertexIndex = indices[i];
                    if (vertexIndex < 0 || vertexIndex >= slots.Length)
                    {
                        continue;
                    }

                    if (slots[vertexIndex] < 0)
                    {
                        slots[vertexIndex] = subMeshIndex;
                    }
                }
            }

            return slots;
        }

        private static List<ProxyTriangle> BuildProxyTriangles(
            IEnumerable<Renderer> proxyRenderers,
            Transform targetTransform)
            => BuildProxyTriangles(proxyRenderers, targetTransform, null);

        private static List<ProxyTriangle> BuildProxyTriangles(
            IEnumerable<Renderer> proxyRenderers,
            Transform targetTransform,
            Vector3? interiorReferencePoint)
        {
            var triangles = new List<ProxyTriangle>();
            if (proxyRenderers == null || targetTransform == null)
            {
                return triangles;
            }

            Matrix4x4 worldToTarget = targetTransform.worldToLocalMatrix;
            List<Renderer> renderers = proxyRenderers.Where(r => r != null).Distinct().ToList();
            Vector3 proxyInteriorReferencePoint = interiorReferencePoint
                ?? BuildTargetSpaceBoundsCenter(renderers, worldToTarget, targetTransform.position);

            foreach (Renderer proxyRenderer in renderers)
            {
                Mesh proxyMesh = ResolveRendererMesh(proxyRenderer);
                if (proxyMesh == null || proxyMesh.vertexCount == 0)
                {
                    continue;
                }

                Vector3[] vertices = proxyMesh.vertices;
                Vector3[] normals = proxyMesh.normals;
                Matrix4x4 proxyToTarget = worldToTarget * proxyRenderer.transform.localToWorldMatrix;
                Matrix4x4 normalToTarget = worldToTarget * proxyRenderer.transform.localToWorldMatrix;

                for (int subMeshIndex = 0; subMeshIndex < proxyMesh.subMeshCount; subMeshIndex++)
                {
                    if (proxyMesh.GetTopology(subMeshIndex) != MeshTopology.Triangles)
                    {
                        continue;
                    }

                    int[] indices = proxyMesh.GetIndices(subMeshIndex);
                    for (int i = 0; i + 2 < indices.Length; i += 3)
                    {
                        int i0 = indices[i];
                        int i1 = indices[i + 1];
                        int i2 = indices[i + 2];
                        if (i0 < 0 || i0 >= vertices.Length ||
                            i1 < 0 || i1 >= vertices.Length ||
                            i2 < 0 || i2 >= vertices.Length)
                        {
                            continue;
                        }

                        Vector3 a = proxyToTarget.MultiplyPoint3x4(vertices[i0]);
                        Vector3 b = proxyToTarget.MultiplyPoint3x4(vertices[i1]);
                        Vector3 c = proxyToTarget.MultiplyPoint3x4(vertices[i2]);
                        Vector3 normal = Vector3.Cross(b - a, c - a);
                        if (normal.sqrMagnitude <= 0.0000001f)
                        {
                            continue;
                        }

                        if (normals != null && normals.Length == vertices.Length)
                        {
                            Vector3 n0 = normalToTarget.MultiplyVector(normals[i0]);
                            Vector3 n1 = normalToTarget.MultiplyVector(normals[i1]);
                            Vector3 n2 = normalToTarget.MultiplyVector(normals[i2]);
                            Vector3 averaged = n0 + n1 + n2;
                            if (averaged.sqrMagnitude > 0.0000001f)
                            {
                                normal = averaged;
                            }
                        }

                        Vector3 normalizedNormal = normal.normalized;
                        Vector3 triangleCenter = (a + b + c) / 3f;
                        bool facesProxyInterior = Vector3.Dot(normalizedNormal, proxyInteriorReferencePoint - triangleCenter) > 0f;
                        triangles.Add(new ProxyTriangle(a, b, c, normalizedNormal, facesProxyInterior));
                    }
                }
            }

            return triangles;
        }

        private static Vector3 BuildBoundsCenter(Vector3[] points)
        {
            if (points == null || points.Length == 0)
            {
                return Vector3.zero;
            }

            Bounds bounds = new Bounds(points[0], Vector3.zero);
            for (int i = 1; i < points.Length; i++)
            {
                bounds.Encapsulate(points[i]);
            }

            return bounds.center;
        }

        private static Vector3 BuildTargetSpaceBoundsCenter(
            List<Renderer> renderers,
            Matrix4x4 worldToTarget,
            Vector3 fallbackWorldPosition)
        {
            bool initialized = false;
            Bounds combinedBounds = default;

            foreach (Renderer renderer in renderers)
            {
                Bounds worldBounds = renderer.bounds;
                Vector3 min = worldBounds.min;
                Vector3 max = worldBounds.max;
                Vector3[] corners =
                {
                    new Vector3(min.x, min.y, min.z),
                    new Vector3(min.x, min.y, max.z),
                    new Vector3(min.x, max.y, min.z),
                    new Vector3(min.x, max.y, max.z),
                    new Vector3(max.x, min.y, min.z),
                    new Vector3(max.x, min.y, max.z),
                    new Vector3(max.x, max.y, min.z),
                    new Vector3(max.x, max.y, max.z),
                };

                for (int i = 0; i < corners.Length; i++)
                {
                    Vector3 targetPoint = worldToTarget.MultiplyPoint3x4(corners[i]);
                    if (!initialized)
                    {
                        combinedBounds = new Bounds(targetPoint, Vector3.zero);
                        initialized = true;
                    }
                    else
                    {
                        combinedBounds.Encapsulate(targetPoint);
                    }
                }
            }

            return initialized
                ? combinedBounds.center
                : worldToTarget.MultiplyPoint3x4(fallbackWorldPosition);
        }

        private static Mesh ResolveRendererMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skinnedMeshRenderer)
            {
                return skinnedMeshRenderer.sharedMesh;
            }

            MeshFilter meshFilter = renderer.GetComponent<MeshFilter>();
            return meshFilter != null ? meshFilter.sharedMesh : null;
        }

        private static bool TryFindClosestProxyPoint(
            Vector3 point,
            List<ProxyTriangle> proxyTriangles,
            bool preferInnerProxySurface,
            out Vector3 closestPoint,
            out Vector3 closestNormal,
            out bool closestFacesProxyInterior,
            out float closestDistance)
        {
            closestPoint = default;
            closestNormal = Vector3.up;
            closestFacesProxyInterior = false;
            closestDistance = float.PositiveInfinity;

            if (proxyTriangles == null || proxyTriangles.Count == 0)
            {
                return false;
            }

            bool foundInnerSurface = false;
            float closestSqrDistance = FindClosestProxyPoint(
                point,
                proxyTriangles,
                preferInnerProxySurface,
                true,
                out closestPoint,
                out closestNormal,
                out closestFacesProxyInterior,
                out foundInnerSurface);

            if (!foundInnerSurface)
            {
                closestSqrDistance = FindClosestProxyPoint(
                    point,
                    proxyTriangles,
                    false,
                    false,
                    out closestPoint,
                    out closestNormal,
                    out closestFacesProxyInterior,
                    out _);
            }

            closestDistance = Mathf.Sqrt(closestSqrDistance);
            return true;
        }

        private static float FindClosestProxyPoint(
            Vector3 point,
            List<ProxyTriangle> proxyTriangles,
            bool preferInnerProxySurface,
            bool innerSurfaceOnly,
            out Vector3 closestPoint,
            out Vector3 closestNormal,
            out bool closestFacesProxyInterior,
            out bool found)
        {
            closestPoint = default;
            closestNormal = Vector3.up;
            closestFacesProxyInterior = false;
            found = false;
            float closestSqrDistance = float.PositiveInfinity;

            for (int i = 0; i < proxyTriangles.Count; i++)
            {
                ProxyTriangle triangle = proxyTriangles[i];
                if (preferInnerProxySurface && innerSurfaceOnly && !triangle.FacesProxyInterior)
                {
                    continue;
                }

                Vector3 candidate = ClosestPointOnTriangle(point, triangle.A, triangle.B, triangle.C);
                float sqrDistance = (point - candidate).sqrMagnitude;
                if (sqrDistance >= closestSqrDistance)
                {
                    continue;
                }

                found = true;
                closestSqrDistance = sqrDistance;
                closestPoint = candidate;
                closestNormal = triangle.Normal;
                closestFacesProxyInterior = triangle.FacesProxyInterior;
            }

            return closestSqrDistance;
        }

        private static Vector3 ResolveProxyInteriorDirection(
            Vector3 normal,
            bool facesProxyInterior,
            bool invertDirection)
        {
            Vector3 normalized = normal.sqrMagnitude > 0.0000001f ? normal.normalized : Vector3.up;
            Vector3 interiorDirection = facesProxyInterior ? normalized : -normalized;
            return invertDirection ? -interiorDirection : interiorDirection;
        }

        private static Vector3 ClampTargetBeforeStopSurface(
            Vector3 start,
            Vector3 target,
            List<ProxyTriangle> stopTriangles,
            float stopSurfaceOffset)
        {
            if (stopTriangles == null || stopTriangles.Count == 0)
            {
                return target;
            }

            Vector3 movement = target - start;
            float movementLength = movement.magnitude;
            if (movementLength <= 0.000001f)
            {
                return target;
            }

            Vector3 direction = movement / movementLength;
            float nearestT = float.PositiveInfinity;
            for (int i = 0; i < stopTriangles.Count; i++)
            {
                ProxyTriangle triangle = stopTriangles[i];
                if (!TryIntersectSegmentTriangle(
                        start,
                        direction,
                        movementLength,
                        triangle.A,
                        triangle.B,
                        triangle.C,
                        out float t))
                {
                    continue;
                }

                if (t < nearestT)
                {
                    nearestT = t;
                }
            }

            if (float.IsPositiveInfinity(nearestT))
            {
                return target;
            }

            float clampedDistance = Mathf.Max(0f, nearestT - stopSurfaceOffset);
            return start + direction * clampedDistance;
        }

        private static bool TryIntersectSegmentTriangle(
            Vector3 origin,
            Vector3 direction,
            float maxDistance,
            Vector3 a,
            Vector3 b,
            Vector3 c,
            out float distance)
        {
            distance = 0f;
            const float epsilon = 0.000001f;
            Vector3 edge1 = b - a;
            Vector3 edge2 = c - a;
            Vector3 p = Vector3.Cross(direction, edge2);
            float determinant = Vector3.Dot(edge1, p);
            if (Mathf.Abs(determinant) < epsilon)
            {
                return false;
            }

            float inverseDeterminant = 1f / determinant;
            Vector3 t = origin - a;
            float u = Vector3.Dot(t, p) * inverseDeterminant;
            if (u < 0f || u > 1f)
            {
                return false;
            }

            Vector3 q = Vector3.Cross(t, edge1);
            float v = Vector3.Dot(direction, q) * inverseDeterminant;
            if (v < 0f || u + v > 1f)
            {
                return false;
            }

            distance = Vector3.Dot(edge2, q) * inverseDeterminant;
            return distance > epsilon && distance <= maxDistance;
        }

        private static Vector3 ClosestPointOnTriangle(Vector3 point, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a;
            Vector3 ac = c - a;
            Vector3 ap = point - a;

            float d1 = Vector3.Dot(ab, ap);
            float d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;

            Vector3 bp = point - b;
            float d3 = Vector3.Dot(ab, bp);
            float d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
            {
                float v = d1 / (d1 - d3);
                return a + ab * v;
            }

            Vector3 cp = point - c;
            float d5 = Vector3.Dot(ab, cp);
            float d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
            {
                float w = d2 / (d2 - d6);
                return a + ac * w;
            }

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
            {
                float w = (d4 - d3) / ((d4 - d3) + (d5 - d6));
                return b + (c - b) * w;
            }

            float denom = 1f / (va + vb + vc);
            float vInside = vb * denom;
            float wInside = vc * denom;
            return a + ab * vInside + ac * wInside;
        }

        private readonly struct ProxyTriangle
        {
            public readonly Vector3 A;
            public readonly Vector3 B;
            public readonly Vector3 C;
            public readonly Vector3 Normal;
            public readonly bool FacesProxyInterior;

            public ProxyTriangle(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, bool facesProxyInterior)
            {
                A = a;
                B = b;
                C = c;
                Normal = normal;
                FacesProxyInterior = facesProxyInterior;
            }
        }

        private static Texture2D ResolveMaskForSlot(Texture2D[] masks, int materialSlot)
        {
            if (masks == null || materialSlot < 0 || materialSlot >= masks.Length)
            {
                return null;
            }

            return masks[materialSlot];
        }

        private static PreparedMaskSet PrepareMasks(Texture2D[] sourceMasks)
        {
            if (sourceMasks == null || sourceMasks.Length == 0)
            {
                return new PreparedMaskSet(new Texture2D[0], new List<Texture2D>());
            }

            Texture2D[] prepared = new Texture2D[sourceMasks.Length];
            List<Texture2D> generated = new List<Texture2D>();
            for (int i = 0; i < sourceMasks.Length; i++)
            {
                Texture2D mask = sourceMasks[i];
                if (mask == null)
                {
                    continue;
                }

                prepared[i] = mask.isReadable ? mask : CreateReadableCopy(mask, generated);
            }

            return new PreparedMaskSet(prepared, generated);
        }

        private static Texture2D CreateReadableCopy(Texture2D source, List<Texture2D> generated)
        {
            RenderTexture temporary = RenderTexture.GetTemporary(
                source.width,
                source.height,
                0,
                RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Linear);

            RenderTexture previous = RenderTexture.active;
            Graphics.Blit(source, temporary);
            RenderTexture.active = temporary;

            Texture2D readable = new Texture2D(source.width, source.height, TextureFormat.RGBA32, false, true)
            {
                name = source.name + "_ReadableCopy",
                wrapMode = source.wrapMode,
                filterMode = source.filterMode
            };
            readable.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0);
            readable.Apply(false, false);

            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(temporary);

            generated.Add(readable);
            return readable;
        }

        private static float SampleMask(Texture2D mask, Vector2[] uv, int index)
        {
            if (mask == null || uv == null || index < 0 || index >= uv.Length)
            {
                return 1f;
            }

            Color color = mask.GetPixelBilinear(uv[index].x, uv[index].y);
            return Mathf.Clamp01((color.r + color.g + color.b) / 3f);
        }

        private readonly struct PreparedMaskSet
        {
            public readonly Texture2D[] Masks;
            private readonly List<Texture2D> _generatedMasks;

            public PreparedMaskSet(Texture2D[] masks, List<Texture2D> generatedMasks)
            {
                Masks = masks;
                _generatedMasks = generatedMasks;
            }

            public void Dispose()
            {
                if (_generatedMasks == null)
                {
                    return;
                }

                foreach (Texture2D mask in _generatedMasks)
                {
                    if (mask != null)
                    {
                        Object.DestroyImmediate(mask);
                    }
                }
            }
        }

        internal static void CreateOrUpdateCapFitterToggle(RimeRimeCapFitter builder, bool useUndo)
        {
            if (builder == null) return;
            CapFitterConfiguration.EnsureNames(builder);
            builder.EnsureCurveData();

            List<SkinnedMeshRenderer> renderers = builder.targetRenderers != null
                ? builder.targetRenderers.Where(renderer => renderer != null).Distinct().ToList()
                : new List<SkinnedMeshRenderer>();
            if (renderers.Count == 0)
            {
                Debug.LogWarning("[rimerime capfitter] オンオフメニューを作る対象メッシュがありません。", builder);
                return;
            }

            CreateOrUpdateToggleAssetsAndObject(
                builder,
                builder.menuLabel,
                builder.blendShapeName,
                builder.parameterName,
                builder.toggleDefaultOn,
                builder.menuParent,
                renderers,
                useUndo);
        }

        internal static void CreateOrUpdateHoodieFitterToggle(RimeRimeHoodieFitter builder, bool useUndo)
        {
            if (builder == null) return;

            List<SkinnedMeshRenderer> renderers = builder.targetRenderers != null
                ? builder.targetRenderers.Where(renderer => renderer != null).Distinct().ToList()
                : new List<SkinnedMeshRenderer>();
            if (renderers.Count == 0)
            {
                Debug.LogWarning("[rimerime hoodiefitter] オンオフメニューを作る対象メッシュがありません。", builder);
                return;
            }

            CreateOrUpdateToggleAssetsAndObject(
                builder,
                builder.menuLabel,
                builder.blendShapeName,
                builder.parameterName,
                builder.toggleDefaultOn,
                builder.menuParent,
                renderers,
                useUndo);
        }

        private static void CreateOrUpdateToggleAssetsAndObject(
            MonoBehaviour builder,
            string menuLabel,
            string blendShapeName,
            string parameterName,
            bool defaultOn,
            GameObject menuParent,
            List<SkinnedMeshRenderer> renderers,
            bool useUndo)
        {
            if (builder == null) return;

            Transform avatarRoot = FindAvatarRoot(builder.transform);
            GameObject avatarRootObject = avatarRoot != null ? avatarRoot.gameObject : builder.gameObject;
            string resolvedParameterName = string.IsNullOrWhiteSpace(parameterName) ? blendShapeName : parameterName;
            string assetDirectory = ResolveGeneratedAssetDirectory(builder);
            EnsureAssetFolder(assetDirectory);
            string assetPrefix = SanitizeIdentifier(string.IsNullOrWhiteSpace(menuLabel) ? blendShapeName : menuLabel);
            if (string.IsNullOrWhiteSpace(assetPrefix)) assetPrefix = "RimeRimeToggle";
            if (builder is RimeRimeCapFitter capFitter)
                assetPrefix += "_" + capFitter.generatedIdentity;

            AnimationClip offClip = BuildClip(
                blendShapeName,
                renderers,
                avatarRoot,
                0f,
                builder.gameObject,
                false);
            AnimationClip onClip = BuildClip(
                blendShapeName,
                renderers,
                avatarRoot,
                100f,
                builder.gameObject,
                true);
            AnimatorController controller = BuildController(
                blendShapeName,
                resolvedParameterName,
                offClip,
                onClip,
                defaultOn);

            SaveAssetReplacingExisting(offClip, assetDirectory + "/" + assetPrefix + "_Off.anim");
            SaveAssetReplacingExisting(onClip, assetDirectory + "/" + assetPrefix + "_On.anim");
            SaveAssetReplacingExisting(controller, assetDirectory + "/" + assetPrefix + "_FX.controller");
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            GameObject resolvedMenuParent = menuParent != null ? menuParent : avatarRootObject;
            GameObject existingToggleObject = ResolveExistingGeneratedToggleObject(builder);
            GameObject toggleObject = ConfigureModularAvatarComponents(
                menuLabel,
                blendShapeName,
                resolvedParameterName,
                defaultOn,
                resolvedMenuParent,
                avatarRoot,
                controller,
                existingToggleObject,
                useUndo);
            AssignGeneratedToggleObject(builder, toggleObject, useUndo);
        }

        private static GameObject ResolveExistingGeneratedToggleObject(MonoBehaviour builder)
        {
            GameObject generated = null;
            if (builder is RimeRimeCapFitter capBuilder)
            {
                generated = capBuilder.generatedToggleObject;
            }
            else if (builder is RimeRimeHoodieFitter hoodieBuilder)
            {
                generated = hoodieBuilder.generatedToggleObject;
            }

            if (generated == null) return null;
            return generated;
        }

        private static void AssignGeneratedToggleObject(MonoBehaviour builder, GameObject generatedObject, bool useUndo)
        {
            if (builder == null) return;
            if (useUndo) Undo.RecordObject(builder, "Assign RimeRime Toggle Object");

            if (builder is RimeRimeCapFitter capBuilder)
            {
                capBuilder.createToggle = generatedObject != null;
                capBuilder.generatedToggleObject = generatedObject;
                if (generatedObject != null) capBuilder.menuMode = CapFitterMenuMode.ModularAvatar;
            }
            else if (builder is RimeRimeHoodieFitter hoodieBuilder)
            {
                hoodieBuilder.createToggle = generatedObject != null;
                hoodieBuilder.generatedToggleObject = generatedObject;
            }

            EditorUtility.SetDirty(builder);
        }

        private static string ResolveGeneratedAssetDirectory(MonoBehaviour builder)
        {
            string baseDirectory = "Assets/rimerime/capfitter/Generated";
            MonoScript script = MonoScript.FromMonoBehaviour(builder);
            string scriptPath = script != null ? AssetDatabase.GetAssetPath(script) : null;
            if (!string.IsNullOrWhiteSpace(scriptPath))
            {
                string scriptDirectory = Path.GetDirectoryName(scriptPath);
                if (!string.IsNullOrWhiteSpace(scriptDirectory))
                {
                    string candidate = NormalizeAssetPath(Path.Combine(scriptDirectory, "Generated"));
                    // VPM版はスクリプトがPackages配下にあり書き込めないため、既定のAssets配下に保存する
                    if (candidate.StartsWith("Assets/", System.StringComparison.Ordinal))
                    {
                        baseDirectory = candidate;
                    }
                }
            }

            return baseDirectory;
        }

        private static void EnsureAssetFolder(string assetDirectory)
        {
            assetDirectory = NormalizeAssetPath(assetDirectory);
            if (AssetDatabase.IsValidFolder(assetDirectory)) return;

            string[] parts = assetDirectory.Split('/');
            if (parts.Length == 0 || parts[0] != "Assets")
            {
                throw new System.InvalidOperationException("Generated asset directory must be under Assets: " + assetDirectory);
            }

            string current = "Assets";
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }

                current = next;
            }
        }

        private static void SaveAssetReplacingExisting(Object asset, string assetPath)
        {
            assetPath = NormalizeAssetPath(assetPath);
            Object existing = AssetDatabase.LoadAssetAtPath<Object>(assetPath);
            if (existing != null)
            {
                AssetDatabase.DeleteAsset(assetPath);
            }

            AssetDatabase.CreateAsset(asset, assetPath);
            if (asset is AnimatorController controller)
            {
                SaveAnimatorControllerSubAssets(
                    controller,
                    subAsset => AssetDatabase.AddObjectToAsset(subAsset, controller));
                EditorUtility.SetDirty(controller);
            }
        }

        private static void SaveAnimatorControllerSubAssets(
            AnimatorController controller,
            System.Action<Object> saveAsset)
        {
            if (controller == null || saveAsset == null) return;

            var saved = new HashSet<Object>();
            foreach (AnimatorControllerLayer layer in controller.layers)
            {
                SaveStateMachine(layer.stateMachine);
            }

            void SaveStateMachine(AnimatorStateMachine stateMachine)
            {
                if (stateMachine == null || !saved.Add(stateMachine)) return;
                stateMachine.hideFlags = HideFlags.HideInHierarchy;
                saveAsset(stateMachine);

                foreach (ChildAnimatorState childState in stateMachine.states)
                {
                    AnimatorState state = childState.state;
                    if (state == null || !saved.Add(state)) continue;

                    state.hideFlags = HideFlags.HideInHierarchy;
                    saveAsset(state);
                    foreach (AnimatorStateTransition transition in state.transitions)
                    {
                        if (transition == null || !saved.Add(transition)) continue;
                        transition.hideFlags = HideFlags.HideInHierarchy;
                        saveAsset(transition);
                    }
                }

                foreach (AnimatorStateTransition transition in stateMachine.anyStateTransitions)
                {
                    if (transition == null || !saved.Add(transition)) continue;
                    transition.hideFlags = HideFlags.HideInHierarchy;
                    saveAsset(transition);
                }

                foreach (AnimatorTransition transition in stateMachine.entryTransitions)
                {
                    if (transition == null || !saved.Add(transition)) continue;
                    transition.hideFlags = HideFlags.HideInHierarchy;
                    saveAsset(transition);
                }

                foreach (ChildAnimatorStateMachine childStateMachine in stateMachine.stateMachines)
                {
                    SaveStateMachine(childStateMachine.stateMachine);
                }
            }
        }

        private static string NormalizeAssetPath(string path)
            => string.IsNullOrWhiteSpace(path) ? path : path.Replace('\\', '/');
        internal static AnimationClip BuildClip(
            string blendShapeName,
            IEnumerable<SkinnedMeshRenderer> renderers,
            Transform avatarRoot,
            float value,
            GameObject hatObject = null,
            bool hatActive = true)
        {
            AnimationClip clip = new AnimationClip();
            clip.name = blendShapeName + (value > 0f ? "_On" : "_Off");

            foreach (SkinnedMeshRenderer renderer in renderers)
            {
                if (renderer == null) continue;

                string relativePath = AnimationUtility.CalculateTransformPath(renderer.transform, avatarRoot);
                EditorCurveBinding binding = EditorCurveBinding.FloatCurve(
                    relativePath,
                    typeof(SkinnedMeshRenderer),
                    "blendShape." + blendShapeName);
                AnimationUtility.SetEditorCurve(clip, binding, AnimationCurve.Constant(0f, 0f, value));
            }

            if (hatObject != null)
            {
                string hatPath = AnimationUtility.CalculateTransformPath(hatObject.transform, avatarRoot);
                EditorCurveBinding hatBinding = EditorCurveBinding.FloatCurve(
                    hatPath,
                    typeof(GameObject),
                    "m_IsActive");
                AnimationUtility.SetEditorCurve(clip, hatBinding, AnimationCurve.Constant(0f, 0f, hatActive ? 1f : 0f));
            }

            return clip;
        }
        internal static void RebuildToggleAnimatorForBuild(
            MonoBehaviour builder,
            string blendShapeName,
            string parameterName,
            bool defaultOn,
            IEnumerable<SkinnedMeshRenderer> renderers,
            BuildContext context,
            IReadOnlyList<FitterToggleBinding> extraBindings = null)
        {
            if (builder == null || context == null) return;

            GameObject toggleObject = ResolveExistingGeneratedToggleObject(builder);
            if (toggleObject == null) return;

            Transform avatarRoot = context.AvatarRootTransform;
            if (avatarRoot == null || !toggleObject.transform.IsChildOf(avatarRoot))
            {
                throw new System.InvalidOperationException(
                    $"[rimerime fitter] {builder.gameObject.name}: generated toggle object must be inside the avatar root.");
            }

            ModularAvatarMergeAnimator mergeAnimator = toggleObject.GetComponent<ModularAvatarMergeAnimator>();
            if (mergeAnimator == null)
            {
                throw new System.InvalidOperationException(
                    $"[rimerime fitter] {builder.gameObject.name}: generated toggle object has no Modular Avatar Merge Animator. Regenerate the toggle.");
            }

            List<SkinnedMeshRenderer> buildRenderers = renderers
                .Where(renderer => renderer != null)
                .Distinct()
                .ToList();
            if (buildRenderers.Count == 0)
            {
                throw new System.InvalidOperationException(
                    $"[rimerime fitter] {builder.gameObject.name}: no renderer is available for the build-time toggle animation.");
            }

            string resolvedParameterName = string.IsNullOrWhiteSpace(parameterName)
                ? blendShapeName
                : parameterName;
            AnimationClip offClip = BuildClip(
                blendShapeName,
                buildRenderers,
                avatarRoot,
                0f,
                builder.gameObject,
                false);
            AnimationClip onClip = BuildClip(
                blendShapeName,
                buildRenderers,
                avatarRoot,
                100f,
                builder.gameObject,
                true);
            AddToggleBindings(offClip, onClip, avatarRoot, extraBindings);
            AnimatorController controller = BuildController(
                blendShapeName,
                resolvedParameterName,
                offClip,
                onClip,
                defaultOn);

            // Inspector-generated clips can become stale when another NDMF tool changes the hierarchy.
            // Always bind the upload animation against the actual build clone.
            context.AssetSaver.SaveAsset(offClip);
            context.AssetSaver.SaveAsset(onClip);
            context.AssetSaver.SaveAsset(controller);

            SaveAnimatorControllerSubAssets(controller, context.AssetSaver.SaveAsset);
            mergeAnimator.animator = controller;
            mergeAnimator.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            mergeAnimator.deleteAttachedAnimator = true;
            mergeAnimator.pathMode = MergeAnimatorPathMode.Absolute;
            mergeAnimator.matchAvatarWriteDefaults = true;
            mergeAnimator.mergeAnimatorMode = MergeAnimatorMode.Append;
        }


        private static void AddToggleBindings(
            AnimationClip offClip,
            AnimationClip onClip,
            Transform avatarRoot,
            IReadOnlyList<FitterToggleBinding> bindings)
        {
            if (bindings == null) return;
            foreach (FitterToggleBinding binding in bindings)
            {
                if (binding.Target == null) continue;
                string path = AnimationUtility.CalculateTransformPath(binding.Target, avatarRoot);
                EditorCurveBinding curveBinding = EditorCurveBinding.FloatCurve(path, binding.Type, binding.Property);
                AnimationUtility.SetEditorCurve(offClip, curveBinding, AnimationCurve.Constant(0f, 0f, binding.OffValue));
                AnimationUtility.SetEditorCurve(onClip, curveBinding, AnimationCurve.Constant(0f, 0f, binding.OnValue));
            }
        }

        internal static AnimatorController BuildController(
            string blendShapeName,
            string parameterName,
            AnimationClip offClip,
            AnimationClip onClip,
            bool defaultOn)
        {
            AnimatorController controller = new AnimatorController();
            controller.name = blendShapeName + "_FX";
            controller.AddParameter(new AnimatorControllerParameter
            {
                name = parameterName,
                type = AnimatorControllerParameterType.Bool,
                defaultBool = defaultOn
            });

            AnimatorControllerLayer layer = new AnimatorControllerLayer
            {
                name = blendShapeName,
                defaultWeight = 1f,
                stateMachine = new AnimatorStateMachine()
            };

            AnimatorState offState = layer.stateMachine.AddState("Off");
            offState.motion = offClip;
            offState.writeDefaultValues = true;

            AnimatorState onState = layer.stateMachine.AddState("On");
            onState.motion = onClip;
            onState.writeDefaultValues = true;

            layer.stateMachine.defaultState = defaultOn ? onState : offState;

            AnimatorStateTransition offToOn = offState.AddTransition(onState);
            offToOn.hasExitTime = false;
            offToOn.duration = 0f;
            offToOn.AddCondition(AnimatorConditionMode.If, 0f, parameterName);

            AnimatorStateTransition onToOff = onState.AddTransition(offState);
            onToOff.hasExitTime = false;
            onToOff.duration = 0f;
            onToOff.AddCondition(AnimatorConditionMode.IfNot, 0f, parameterName);

            controller.AddLayer(layer);
            return controller;
        }


        internal static void RefreshEditPreview(Component source, bool useUndo)
        {
            if (source == null) return;
            Transform avatarRoot = FindAvatarRoot(source.transform);
            RefreshEditPreview(avatarRoot != null ? avatarRoot.gameObject : source.gameObject, useUndo);
        }

        internal static void RefreshEditPreview(GameObject avatarRootObject, bool useUndo)
        {
            if (avatarRootObject == null) return;

            var capBuilders = RimeRimeCapFitterPriority
                .GetBuildersInPriorityOrder(avatarRootObject.GetComponentsInChildren<RimeRimeCapFitter>(true))
                .ToList();
            var hoodieBuilders = RimeRimeHoodieFitterPriority
                .GetBuildersInPriorityOrder(avatarRootObject.GetComponentsInChildren<RimeRimeHoodieFitter>(true))
                .ToList();

            ClearEditPreview(capBuilders, hoodieBuilders, useUndo);

            foreach (RimeRimeCapFitter builder in capBuilders.Where(
                         builder => builder != null &&
                                    builder.isActiveAndEnabled &&
                                    builder.editPreviewEnabled))
            {
                ApplyCapEditPreview(builder, useUndo);
            }

            foreach (RimeRimeHoodieFitter builder in hoodieBuilders.Where(
                         builder => builder != null &&
                                    builder.isActiveAndEnabled &&
                                    builder.editPreviewEnabled))
            {
                ApplyHoodieEditPreview(builder, useUndo);
            }
        }


        internal static void ClearAllEditPreviews(bool useUndo)
        {
            // Unwind in the reverse order of generation, including shared hair meshes.
            var caps = RimeRimeCapFitterPriority.GetBuildersInPriorityOrder(
                Resources.FindObjectsOfTypeAll<RimeRimeCapFitter>()
                    .Where(b => b != null && !EditorUtility.IsPersistent(b))).ToList();
            var hoodies = RimeRimeHoodieFitterPriority.GetBuildersInPriorityOrder(
                Resources.FindObjectsOfTypeAll<RimeRimeHoodieFitter>()
                    .Where(b => b != null && !EditorUtility.IsPersistent(b))).ToList();
            ClearEditPreview(caps, hoodies, useUndo);
        }

        internal static void ClearEditPreview(Component source, bool useUndo)
        {
            if (source == null) return;
            Transform root = FindAvatarRoot(source.transform);
            ClearEditPreview(root.gameObject, useUndo);
        }

        internal static void RestoreAllEditPreviews()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling) return;
            var roots = new HashSet<GameObject>();
            foreach (RimeRimeCapFitter builder in Resources.FindObjectsOfTypeAll<RimeRimeCapFitter>())
                if (builder != null && !EditorUtility.IsPersistent(builder) && builder.gameObject.scene.isLoaded)
                {
                    // Scene-load migrations run on the editor thread, never in OnValidate's loading thread.
                    builder.EnsureCylinderCoordinates();
                    CapFitterConfiguration.EnsureNames(builder);
                    CapFitterConfiguration.SyncGeneratedToggleSettings(builder, false);
                    roots.Add(FindAvatarRoot(builder.transform).gameObject);
                }
            foreach (RimeRimeHoodieFitter builder in Resources.FindObjectsOfTypeAll<RimeRimeHoodieFitter>())
                if (builder != null && !EditorUtility.IsPersistent(builder) && builder.gameObject.scene.isLoaded)
                    roots.Add(FindAvatarRoot(builder.transform).gameObject);
            foreach (GameObject root in roots) RefreshEditPreview(root, false);
            SceneView.RepaintAll();
        }
        internal static void ClearEditPreview(GameObject avatarRootObject, bool useUndo)
        {
            if (avatarRootObject == null) return;

            var capBuilders = RimeRimeCapFitterPriority
                .GetBuildersInPriorityOrder(avatarRootObject.GetComponentsInChildren<RimeRimeCapFitter>(true))
                .ToList();
            var hoodieBuilders = RimeRimeHoodieFitterPriority
                .GetBuildersInPriorityOrder(avatarRootObject.GetComponentsInChildren<RimeRimeHoodieFitter>(true))
                .ToList();

            ClearEditPreview(capBuilders, hoodieBuilders, useUndo);
        }

        private static void ClearEditPreview(
            List<RimeRimeCapFitter> capBuilders,
            List<RimeRimeHoodieFitter> hoodieBuilders,
            bool useUndo)
        {
            for (int i = hoodieBuilders.Count - 1; i >= 0; i--)
            {
                ClearHoodieEditPreview(hoodieBuilders[i], useUndo);
            }

            for (int i = capBuilders.Count - 1; i >= 0; i--)
            {
                ClearCapEditPreview(capBuilders[i], useUndo);
            }
        }

        private static void ApplyCapEditPreview(RimeRimeCapFitter builder, bool useUndo)
        {
            if (builder == null || builder.targetRenderers == null) return;
            builder.EnsureCurveData();
            builder.EnsureCylinderCoordinates();
            builder.editPreviewMeshes ??= new List<FitterEditPreviewMesh>();
            string[] fitterShapes = FindAvatarRoot(builder.transform).GetComponentsInChildren<RimeRimeCapFitter>(true)
                .Select(b => b.blendShapeName).ToArray();
            foreach (SkinnedMeshRenderer renderer in builder.targetRenderers.Where(r => r != null).Distinct())
            {
                Mesh sourceMesh = renderer.sharedMesh;
                if (sourceMesh == null) continue;
                Mesh generated = BuildMesh(renderer, sourceMesh, builder.blendShapeName,
                    builder.CylinderWorldPosition, builder.CylinderWorldEuler, builder.radius, builder.height,
                    builder.shrinkAmount, builder.blendShapeMode, builder.falloffCurve,
                    builder.GetMasksForRenderer(renderer), fitterShapes);
                AssignEditPreview(builder, builder.editPreviewMeshes, renderer, sourceMesh, generated,
                    builder.blendShapeName, useUndo);
            }
            builder.editPreviewMeshes.RemoveAll(entry => entry == null ||
                entry.renderer == null || !builder.targetRenderers.Contains(entry.renderer));
        }

        private static void ApplyHoodieEditPreview(RimeRimeHoodieFitter builder, bool useUndo)
        {
            if (builder == null || builder.targetRenderers == null) return;
            builder.editPreviewMeshes ??= new List<FitterEditPreviewMesh>();
            if (builder.fitProxyRenderers == null || builder.fitProxyRenderers.All(r => r == null)) return;
            foreach (SkinnedMeshRenderer renderer in builder.targetRenderers.Where(r => r != null).Distinct())
            {
                Mesh sourceMesh = renderer.sharedMesh;
                if (sourceMesh == null) continue;
                Mesh generated = BuildHoodieMesh(renderer, sourceMesh, builder.blendShapeName,
                    builder.fitProxyRenderers, builder.invertProxyNormals, builder.preferInnerProxySurface,
                    builder.innerTolerance, builder.hairNormalDirectionBlend, builder.stopRenderers,
                    builder.stopSurfaceOffset, builder.GetMasksForRenderer(renderer));
                AssignEditPreview(builder, builder.editPreviewMeshes, renderer, sourceMesh, generated,
                    builder.blendShapeName, useUndo);
            }
            builder.editPreviewMeshes.RemoveAll(entry => entry == null ||
                entry.renderer == null || !builder.targetRenderers.Contains(entry.renderer));
        }

        private static Dictionary<string, float> CaptureShapeWeights(SkinnedMeshRenderer renderer)
        {
            var weights = new Dictionary<string, float>();
            Mesh mesh = renderer != null ? renderer.sharedMesh : null;
            if (mesh == null) return weights;
            for (int i = 0; i < mesh.blendShapeCount; i++)
                weights[mesh.GetBlendShapeName(i)] = renderer.GetBlendShapeWeight(i);
            return weights;
        }

        private static void RestoreShapeWeights(SkinnedMeshRenderer renderer, Dictionary<string, float> weights)
        {
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null) return;
            for (int i = 0; i < mesh.blendShapeCount; i++)
                renderer.SetBlendShapeWeight(i, weights.TryGetValue(mesh.GetBlendShapeName(i), out float weight) ? weight : 0f);
        }

        private static void AssignEditPreview(Component owner, List<FitterEditPreviewMesh> entries,
            SkinnedMeshRenderer renderer, Mesh original, Mesh generated, string shapeName, bool useUndo)
        {
            var weights = CaptureShapeWeights(renderer);
            FitterEditPreviewMesh entry = entries.FirstOrDefault(e => e != null && e.renderer == renderer);
            if (entry == null)
            {
                entry = new FitterEditPreviewMesh { renderer = renderer };
                entries.Add(entry);
            }
            // Preserve an author's weight across rebuilds, saves and assembly reloads.
            if (weights.TryGetValue(shapeName, out float currentWeight)) entry.weight = currentWeight;
            weights[shapeName] = entry.weight;
            entry.original = original;
            entry.generated = generated;
            entry.shapeName = shapeName;
            if (!LiveEditPreviews.TryGetValue(owner, out var liveEntries))
                LiveEditPreviews[owner] = liveEntries = new List<FitterEditPreviewMesh>();
            liveEntries.Add(new FitterEditPreviewMesh
            {
                renderer = renderer, original = original, generated = generated,
                shapeName = shapeName, weight = entry.weight
            });
            generated.name = original.name + "_" + shapeName + "_EditPreview";
            generated.hideFlags = HideFlags.HideAndDontSave;
            // Temporary meshes must not be recorded in Undo: Undo would resurrect destroyed references.
            renderer.sharedMesh = generated;
            RestoreShapeWeights(renderer, weights);
        }

        private static void ClearCapEditPreview(RimeRimeCapFitter builder, bool useUndo)
        {
            if (builder == null) return;
            ClearOwnedEditPreview(builder, builder.editPreviewMeshes);
            ClearLegacyEditPreview(builder.targetRenderers, builder.originalMeshes, builder.generatedMeshes);
        }

        private static void ClearHoodieEditPreview(RimeRimeHoodieFitter builder, bool useUndo)
        {
            if (builder == null) return;
            ClearOwnedEditPreview(builder, builder.editPreviewMeshes);
            ClearLegacyEditPreview(builder.targetRenderers, builder.originalMeshes, builder.generatedMeshes);
        }

        private static void ClearOwnedEditPreview(Component owner, List<FitterEditPreviewMesh> entries)
        {
            if (!LiveEditPreviews.TryGetValue(owner, out var liveEntries))
            {
                ClearBuilderEditPreview(entries);
                return;
            }
            LiveEditPreviews.Remove(owner);
            ClearBuilderEditPreview(liveEntries);
            if (entries != null)
                foreach (FitterEditPreviewMesh live in liveEntries)
                {
                    FitterEditPreviewMesh saved = entries.FirstOrDefault(e => e != null && e.renderer == live.renderer);
                    if (saved == null) { saved = new FitterEditPreviewMesh(); entries.Add(saved); }
                    saved.renderer = live.renderer;
                    saved.original = live.original;
                    saved.generated = null;
                    saved.shapeName = live.shapeName;
                    saved.weight = live.weight;
                }
        }

        private static void ClearBuilderEditPreview(List<FitterEditPreviewMesh> entries)
        {
            if (entries == null) return;
            for (int i = entries.Count - 1; i >= 0; i--)
            {
                FitterEditPreviewMesh entry = entries[i];
                if (entry == null) continue;
                Mesh generated = entry.generated;
                SkinnedMeshRenderer renderer = entry.renderer;
                if (renderer != null && entry.original != null &&
                    ((generated != null && renderer.sharedMesh == generated) || renderer.sharedMesh == null))
                {
                    var weights = CaptureShapeWeights(renderer);
                    if (!string.IsNullOrEmpty(entry.shapeName) && weights.TryGetValue(entry.shapeName, out float weight))
                        entry.weight = weight;
                    renderer.sharedMesh = entry.original;
                    RestoreShapeWeights(renderer, weights);
                }
                entry.generated = null;
                if (generated != null && generated != entry.original && !AssetDatabase.Contains(generated) &&
                    !LiveEditPreviews.Values.Any(list => list.Any(live =>
                        live.generated == generated || live.original == generated)))
                    Object.DestroyImmediate(generated);
            }
        }

        // Upgrade snapshots made by 1.3.0 before the target list can be changed.
        private static void ClearLegacyEditPreview(List<SkinnedMeshRenderer> renderers,
            List<Mesh> originals, List<Mesh> generatedMeshes)
        {
            if (generatedMeshes == null || originals == null || renderers == null) return;
            for (int i = generatedMeshes.Count - 1; i >= 0; i--)
            {
                Mesh generated = generatedMeshes[i];
                Mesh original = i < originals.Count ? originals[i] : null;
                SkinnedMeshRenderer renderer = i < renderers.Count ? renderers[i] : null;
                if (generated != null && original != null && generated != original &&
                    renderer != null && renderer.sharedMesh == generated)
                {
                    var weights = CaptureShapeWeights(renderer);
                    renderer.sharedMesh = original;
                    RestoreShapeWeights(renderer, weights);
                }
                if (generated != null && generated != original && !AssetDatabase.Contains(generated))
                    Object.DestroyImmediate(generated);
                generatedMeshes[i] = null;
            }
        }
        internal static Transform FindAvatarRoot(Transform source)
        {
            if (source == null) return null;

            Transform current = source;
            Transform animatorRoot = null;
            while (current != null)
            {
                if (current.GetComponent<Animator>() != null)
                {
                    animatorRoot = current;
                }

                current = current.parent;
            }

            if (animatorRoot != null) return animatorRoot;

            current = source;
            while (current.parent != null)
            {
                current = current.parent;
            }

            return current;
        }
        internal static GameObject ConfigureExternalObjectShapeChanger(
            string blendShapeName,
            IEnumerable<SkinnedMeshRenderer> renderers,
            GameObject toggleObject,
            bool inverted,
            bool useUndo)
        {
            if (toggleObject == null) return null;

            string driverName = "__RimeRime " + blendShapeName + " Shape Driver";
            Transform existingDriver = toggleObject.transform.Find(driverName);
            GameObject driverObject = existingDriver != null ? existingDriver.gameObject : new GameObject(driverName);

            if (existingDriver == null)
            {
                if (useUndo)
                {
                    Undo.RegisterCreatedObjectUndo(driverObject, "Create RimeRime Shape Driver");
                }

                driverObject.transform.SetParent(toggleObject.transform, false);
            }

            ModularAvatarShapeChanger shapeChanger = GetOrAdd<ModularAvatarShapeChanger>(driverObject, useUndo);
            shapeChanger.Inverted = inverted;
            shapeChanger.Threshold = 0.01f;

            shapeChanger.Shapes = renderers
                .Where(renderer => renderer != null)
                .Select(renderer => new ChangedShape
                {
                    Object = new AvatarObjectReference(renderer.gameObject),
                    ShapeName = blendShapeName,
                    ChangeType = ShapeChangeType.Set,
                    Value = 100f
                })
                .ToList();

            if (useUndo)
            {
                EditorUtility.SetDirty(driverObject);
                EditorUtility.SetDirty(shapeChanger);
            }

            return driverObject;
        }
        internal static GameObject ConfigureModularAvatarComponents(
            string menuLabel,
            string blendShapeName,
            string parameterName,
            bool defaultOn,
            GameObject menuParent,
            Transform avatarRoot,
            RuntimeAnimatorController animatorController,
            GameObject existingToggleObject,
            bool useUndo)
        {
            string toggleName = (string.IsNullOrWhiteSpace(menuLabel) ? blendShapeName : menuLabel) + " Toggle";
            GameObject toggleObject = existingToggleObject;

            if (toggleObject == null)
            {
                toggleObject = new GameObject(toggleName);
                if (useUndo)
                {
                    Undo.RegisterCreatedObjectUndo(toggleObject, "Create Modular Avatar Toggle");
                }
            }

            if (useUndo)
            {
                Undo.RecordObject(toggleObject, "Configure Modular Avatar Toggle");
            }

            toggleObject.transform.SetParent(menuParent.transform, false);

            ModularAvatarMergeAnimator mergeAnimator = GetOrAdd<ModularAvatarMergeAnimator>(toggleObject, useUndo);
            mergeAnimator.animator = animatorController;
            mergeAnimator.layerType = VRCAvatarDescriptor.AnimLayerType.FX;
            mergeAnimator.deleteAttachedAnimator = true;
            mergeAnimator.pathMode = MergeAnimatorPathMode.Absolute;
            mergeAnimator.matchAvatarWriteDefaults = true;
            mergeAnimator.layerPriority = 0;
            mergeAnimator.mergeAnimatorMode = MergeAnimatorMode.Append;

            string label = string.IsNullOrWhiteSpace(menuLabel) ? blendShapeName : menuLabel;
            ModularAvatarMenuItem menuItem = GetOrAdd<ModularAvatarMenuItem>(toggleObject, useUndo);
            menuItem.Control = new VRCExpressionsMenu.Control
            {
                type = VRCExpressionsMenu.Control.ControlType.Toggle,
                name = label,
                value = 1f,
                parameter = new VRCExpressionsMenu.Control.Parameter { name = parameterName }
            };
            menuItem.MenuSource = SubmenuSource.Children;
            menuItem.isDefault = defaultOn;
            menuItem.isSaved = true;
            menuItem.isSynced = true;
            menuItem.automaticValue = false;
            menuItem.label = label;

            ModularAvatarParameters parameters = GetOrAdd<ModularAvatarParameters>(toggleObject, useUndo);
            parameters.parameters = new List<ParameterConfig>
            {
                new ParameterConfig
                {
                    nameOrPrefix = parameterName,
                    remapTo = "",
                    internalParameter = false,
                    isPrefix = false,
                    syncType = ParameterSyncType.Bool,
                    localOnly = false,
                    defaultValue = defaultOn ? 1f : 0f,
                    saved = true,
                    hasExplicitDefaultValue = true
                }
            };

            bool parentIsSubmenu = IsChildrenSubmenu(menuParent);
            ModularAvatarMenuInstaller installer = toggleObject.GetComponent<ModularAvatarMenuInstaller>();
            if (parentIsSubmenu)
            {
                if (installer != null)
                {
                    if (useUndo) Undo.DestroyObjectImmediate(installer);
                    else Object.DestroyImmediate(installer);
                }
            }
            else if (installer == null)
            {
                installer = useUndo
                    ? Undo.AddComponent<ModularAvatarMenuInstaller>(toggleObject)
                    : toggleObject.AddComponent<ModularAvatarMenuInstaller>();
            }

            if (installer != null)
            {
                installer.menuToAppend = null;
                installer.installTargetMenu = null;
            }

            if (useUndo)
            {
                EditorUtility.SetDirty(toggleObject);
            }

            return toggleObject;
        }
        internal static bool IsChildrenSubmenu(GameObject parent)
        {
            ModularAvatarMenuItem item = parent != null ? parent.GetComponent<ModularAvatarMenuItem>() : null;
            return item != null
                && item.Control != null
                && item.Control.type == VRCExpressionsMenu.Control.ControlType.SubMenu
                && item.MenuSource == SubmenuSource.Children;
        }

        internal static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            return string.IsNullOrWhiteSpace(name) ? "HatHairFitter" : name;
        }

        internal static string SanitizeIdentifier(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

            char[] chars = raw.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] != '_')
                {
                    chars[i] = '_';
                }
            }

            return new string(chars).Trim('_');
        }

        private static T GetOrAdd<T>(GameObject obj, bool useUndo) where T : Component
        {
            T existing = obj.GetComponent<T>();
            if (existing != null) return existing;
            return useUndo ? Undo.AddComponent<T>(obj) : obj.AddComponent<T>();
        }
        private static void RemoveIfExists<T>(GameObject obj, bool useUndo) where T : Component
        {
            T existing = obj.GetComponent<T>();
            if (existing == null) return;

            if (useUndo) Undo.DestroyObjectImmediate(existing);
            else Object.DestroyImmediate(existing);
        }
    }
    [InitializeOnLoad]
    internal static class RimeRimeEditPreviewLifetime
    {
        static RimeRimeEditPreviewLifetime()
        {
            QueueRestore();
            AssemblyReloadEvents.beforeAssemblyReload += ClearPreviewMeshes;
            EditorApplication.quitting += ClearPreviewMeshes;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            EditorSceneManager.sceneSaved += _ => QueueRestore();
            EditorSceneManager.sceneOpened += (_, __) => QueueRestore();
            Undo.undoRedoPerformed += QueueRestore;
            EditorApplication.update += WatchPreviewTransforms;
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) ClearPreviewMeshes();
                if (state == PlayModeStateChange.EnteredEditMode) QueueRestore();
            };
        }

        private static bool _restoreQueued;
        private static double _nextTransformCheck;
        private static readonly Dictionary<RimeRimeCapFitter, Matrix4x4> PreviewTransforms =
            new Dictionary<RimeRimeCapFitter, Matrix4x4>();

        private static void WatchPreviewTransforms()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling ||
                EditorApplication.timeSinceStartup < _nextTransformCheck) return;
            _nextTransformCheck = EditorApplication.timeSinceStartup + .25;
            var active = new HashSet<RimeRimeCapFitter>();
            foreach (RimeRimeCapFitter builder in Resources.FindObjectsOfTypeAll<RimeRimeCapFitter>())
            {
                if (builder == null || EditorUtility.IsPersistent(builder) || !builder.gameObject.scene.isLoaded ||
                    !builder.editPreviewEnabled || !builder.isActiveAndEnabled) continue;
                active.Add(builder);
                Matrix4x4 matrix = builder.transform.localToWorldMatrix;
                if (!PreviewTransforms.TryGetValue(builder, out Matrix4x4 previous) || previous != matrix)
                {
                    PreviewTransforms[builder] = matrix;
                    QueueRestore();
                }
            }
            foreach (RimeRimeCapFitter builder in PreviewTransforms.Keys.Where(b => !active.Contains(b)).ToArray())
            {
                PreviewTransforms.Remove(builder);
                QueueRestore();
            }
        }

        internal static void QueueRestore()
        {
            if (_restoreQueued) return;
            _restoreQueued = true;
            EditorApplication.delayCall += () =>
            {
                _restoreQueued = false;
                RimeRimeCapFitterBuildHelpers.RestoreAllEditPreviews();
            };
        }

        private static void OnSceneSaving(Scene scene, string path)
        {
            ClearPreviewMeshes();
        }

        private static void ClearPreviewMeshes()
        {
            RimeRimeCapFitterBuildHelpers.ClearAllEditPreviews(false);
        }
    }
}

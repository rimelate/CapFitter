using System.Collections.Generic;
using UnityEngine;

namespace RimeRime.CapFitter
{
    public static class RimeRimeFitterInfo
    {
        public const string Version = "1.4.0-beta.1";
    }

    public enum BlendShapeMode
    {
        [InspectorName("半径内へ寄せる")]
        Shrink,
        [InspectorName("底面へ押しつぶす")]
        Squish,
    }

    [System.Serializable]
    public class ExclusionMaskEntry
    {
        public SkinnedMeshRenderer renderer;
        public int materialSlot;
        public string materialName;
        public Texture2D mask;
    }

    // Keep the renderer with its snapshot: target list indices may change during editing.
    [System.Serializable]
    public class FitterEditPreviewMesh
    {
        public SkinnedMeshRenderer renderer;
        public Mesh original;
        public Mesh generated;
        public string shapeName;
        public float weight;
    }

    public sealed class FitterGeometryDiagnostics
    {
        public int BakedVertexCount;
        public bool UsedSourceFallback;
    }

    public static class RimeRimeFitterGeometry
    {
        public static bool TryGetCurrentGeometry(
            Renderer renderer,
            out Mesh mesh,
            out Vector3[] vertices,
            out Matrix4x4 localToWorld)
        {
            try
            {
                return TryGetCurrentGeometryCore(
                    renderer,
                    out mesh,
                    out vertices,
                    out localToWorld);
            }
            catch (UnityException)
            {
                mesh = null;
                vertices = null;
                localToWorld = Matrix4x4.identity;
                return false;
            }
        }

        private static bool TryGetCurrentGeometryCore(
            Renderer renderer,
            out Mesh mesh,
            out Vector3[] vertices,
            out Matrix4x4 localToWorld)
        {
            mesh = null;
            vertices = null;
            localToWorld = Matrix4x4.identity;
            if (renderer == null)
            {
                return false;
            }

            localToWorld = renderer.transform.localToWorldMatrix;
            if (renderer is SkinnedMeshRenderer skinnedRenderer)
            {
                mesh = skinnedRenderer.sharedMesh;
                if (mesh == null)
                {
                    return false;
                }

                vertices = GetCurrentDeformedVertices(skinnedRenderer, mesh);
                return vertices != null && vertices.Length == mesh.vertexCount;
            }

            if (renderer is MeshRenderer meshRenderer)
            {
                MeshFilter meshFilter = meshRenderer.GetComponent<MeshFilter>();
                mesh = meshFilter != null ? meshFilter.sharedMesh : null;
                if (mesh == null)
                {
                    return false;
                }

                vertices = mesh.vertices;
                return vertices != null && vertices.Length == mesh.vertexCount;
            }

            return false;
        }

        public static Vector3[] GetCurrentDeformedVertices(
            SkinnedMeshRenderer renderer,
            Mesh sourceMesh,
            FitterGeometryDiagnostics diagnostics = null)
        {
            if (renderer == null || sourceMesh == null)
            {
                return sourceMesh != null ? sourceMesh.vertices : new Vector3[0];
            }

            Mesh previousMesh = renderer.sharedMesh;
            Dictionary<string, float> previousWeights = CaptureBlendShapeWeights(renderer, previousMesh);
            Mesh bakedMesh = new Mesh();

            try
            {
                renderer.sharedMesh = sourceMesh;
                ApplyBlendShapeWeightsByName(renderer, sourceMesh, previousWeights);
                // With useScale=false the bake uses a position/rotation-only frame.
                // Convert that frame to renderer-local coordinates before callers apply
                // localToWorldMatrix. Otherwise renderer scale is applied twice (e.g. FBX 100).
                renderer.BakeMesh(bakedMesh, false);

                Vector3[] bakedVertices = bakedMesh.vertices;
                if (diagnostics != null) diagnostics.BakedVertexCount = bakedVertices?.Length ?? 0;
                if (bakedVertices != null && bakedVertices.Length == sourceMesh.vertexCount)
                {
                    Transform rendererTransform = renderer.transform;
                    Matrix4x4 bakedToLocal = rendererTransform.worldToLocalMatrix
                        * Matrix4x4.TRS(rendererTransform.position, rendererTransform.rotation, Vector3.one);
                    for (int i = 0; i < bakedVertices.Length; i++)
                        bakedVertices[i] = bakedToLocal.MultiplyPoint3x4(bakedVertices[i]);
                    return bakedVertices;
                }
            }
            finally
            {
                renderer.sharedMesh = previousMesh;
                ApplyBlendShapeWeightsByName(renderer, previousMesh, previousWeights);
                Object.DestroyImmediate(bakedMesh);
            }

            if (diagnostics != null) diagnostics.UsedSourceFallback = true;
            return sourceMesh.vertices;
        }

        private static Dictionary<string, float> CaptureBlendShapeWeights(
            SkinnedMeshRenderer renderer,
            Mesh mesh)
        {
            var weights = new Dictionary<string, float>();
            if (renderer == null || mesh == null)
            {
                return weights;
            }

            for (int shapeIndex = 0; shapeIndex < mesh.blendShapeCount; shapeIndex++)
            {
                string shapeName = mesh.GetBlendShapeName(shapeIndex);
                weights[shapeName] = renderer.GetBlendShapeWeight(shapeIndex);
            }

            return weights;
        }

        private static void ApplyBlendShapeWeightsByName(
            SkinnedMeshRenderer renderer,
            Mesh mesh,
            Dictionary<string, float> weights)
        {
            if (renderer == null || mesh == null)
            {
                return;
            }

            for (int shapeIndex = 0; shapeIndex < mesh.blendShapeCount; shapeIndex++)
            {
                string shapeName = mesh.GetBlendShapeName(shapeIndex);
                float weight = 0f;
                if (weights != null && weights.TryGetValue(shapeName, out float storedWeight))
                {
                    weight = storedWeight;
                }

                renderer.SetBlendShapeWeight(shapeIndex, weight);
            }
        }
    }

    public enum CapCylinderRejection
    {
        None, AboveTop, BottomRimInsideRadius, BelowBottomInsideRadius,
        StrengthZero, FalloffZero, InfluenceTooSmall
    }

    public static class RimeRimeCapCylinderInfluence
    {
        private const float MinimumSize = 0.0005f;
        private const float CylinderShrinkStrength = 0.98f;

        public static bool TryEvaluate(
            Vector3 vertex,
            Vector3 center,
            Vector3 up,
            Vector3 right,
            Vector3 forward,
            float radius,
            float height,
            float shrinkAmount,
            BlendShapeMode mode,
            AnimationCurve falloffCurve,
            out Vector3 targetPoint,
            out float weight)
            => TryEvaluate(vertex, center, up, right, forward, radius, height, shrinkAmount,
                mode, falloffCurve, out targetPoint, out weight, out _);

        public static bool TryEvaluate(
            Vector3 vertex, Vector3 center, Vector3 up, Vector3 right, Vector3 forward,
            float radius, float height, float shrinkAmount, BlendShapeMode mode,
            AnimationCurve falloffCurve, out Vector3 targetPoint, out float weight,
            out CapCylinderRejection rejection)
        {
            rejection = CapCylinderRejection.None;
            float safeRadius = Mathf.Max(MinimumSize, radius);
            float safeHeight = Mathf.Max(MinimumSize, height);
            float halfHeight = safeHeight * 0.5f;
            float rimZoneHeight = Mathf.Max(0.001f, safeHeight * 0.22f);
            Vector3 bottomCenter = center - up * halfHeight;

            Vector3 delta = vertex - center;
            float ySigned = Vector3.Dot(delta, up);
            float x = Vector3.Dot(delta, right);
            float z = Vector3.Dot(delta, forward);
            float radial = Mathf.Sqrt(x * x + z * z);
            Vector3 radialDirection = radial > 0.0001f
                ? (right * (x / radial)) + (forward * (z / radial))
                : right;

            float influence;
            float strength;
            if (ySigned >= -halfHeight && ySigned <= halfHeight)
            {
                bool isBottomRimZone = ySigned <= (-halfHeight + rimZoneHeight);
                if (isBottomRimZone)
                {
                    if (radial <= safeRadius)
                    {
                        rejection = CapCylinderRejection.BottomRimInsideRadius;
                        targetPoint = default;
                        weight = 0f;
                        return false;
                    }

                    targetPoint = bottomCenter + radialDirection * safeRadius;
                }
                else
                {
                    targetPoint = center;
                }

                influence = 1f;
                strength = CylinderShrinkStrength;
            }
            else if (ySigned < -halfHeight)
            {
                if (!TryCalculateBelowBottomTarget(
                        mode,
                        center,
                        up,
                        radialDirection,
                        bottomCenter,
                        ySigned,
                        radial,
                        safeRadius,
                        out targetPoint))
                {
                    rejection = CapCylinderRejection.BelowBottomInsideRadius;
                    weight = 0f;
                    return false;
                }

                float distanceBelow = -halfHeight - ySigned;
                float falloffT = distanceBelow / safeHeight;
                influence = EvaluateFalloff(falloffCurve, falloffT);
                strength = Mathf.Clamp01(shrinkAmount);
            }
            else
            {
                rejection = CapCylinderRejection.AboveTop;
                targetPoint = default;
                weight = 0f;
                return false;
            }

            weight = strength * influence;
            if (weight > 0.0001f) return true;
            rejection = strength <= 0f ? CapCylinderRejection.StrengthZero
                : influence <= 0f ? CapCylinderRejection.FalloffZero
                : CapCylinderRejection.InfluenceTooSmall;
            return false;
        }

        private static float EvaluateFalloff(AnimationCurve curve, float t)
            => curve != null && curve.length > 0
                ? Mathf.Clamp01(curve.Evaluate(Mathf.Clamp01(t)))
                : 1f - Mathf.Clamp01(t);

        private static bool TryCalculateBelowBottomTarget(
            BlendShapeMode mode,
            Vector3 center,
            Vector3 up,
            Vector3 radialDirection,
            Vector3 bottomCenter,
            float ySigned,
            float radial,
            float radius,
            out Vector3 targetPoint)
        {
            if (mode == BlendShapeMode.Squish)
            {
                targetPoint = bottomCenter + radialDirection * Mathf.Min(radial, radius);
                return true;
            }

            if (radial <= radius)
            {
                targetPoint = default;
                return false;
            }

            targetPoint = center + up * ySigned + radialDirection * radius;
            return true;
        }
    }
}

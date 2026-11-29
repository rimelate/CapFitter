using System;
using System.Globalization;
using System.Linq;
using System.Text;
using nadena.dev.modular_avatar.core;
using nadena.dev.ndmf.preview;
using nadena.dev.ndmf.preview.UI;
using UnityEditor.PackageManager;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    // Collected only for an explicit diagnostic run, from the same gates used by BuildMesh.
    internal sealed class CapFitterMeshDiagnostics
    {
        internal readonly FitterGeometryDiagnostics Geometry = new FitterGeometryDiagnostics();
        internal readonly int[] Rejections = new int[Enum.GetValues(typeof(CapCylinderRejection)).Length];
        internal int Visited, MaskExcluded, CombinedWeightExcluded, Changed, Unchanged, InvalidDelta, InvalidPosition;
        private int finitePositions;
        private Bounds worldBounds;
        private float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;

        internal static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);
        private static bool Finite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
        internal void ObservePosition(Vector3 world, Vector3 center, Vector3 up)
        {
            Visited++;
            if (!Finite(world)) { InvalidPosition++; return; }
            if (finitePositions++ == 0) worldBounds = new Bounds(world, Vector3.zero);
            else worldBounds.Encapsulate(world);
            float y = Vector3.Dot(world - center, up);
            minY = Mathf.Min(minY, y);
            maxY = Mathf.Max(maxY, y);
        }
        internal void Reject(CapCylinderRejection reason) => Rejections[(int)reason]++;
        internal void ObserveDelta(Vector3 delta)
        {
            if (!Finite(delta)) InvalidDelta++;
            else if (delta.sqrMagnitude > 1e-12f) Changed++;
            else Unchanged++;
        }
        internal int Accounted => MaskExcluded + Rejections.Sum() + CombinedWeightExcluded + Changed + Unchanged + InvalidDelta;
        internal void AppendTo(StringBuilder report)
        {
            report.AppendLine($"BakeMesh頂点数={Geometry.BakedVertexCount}, 元頂点へのフォールバック={Geometry.UsedSourceFallback}");
            if (finitePositions > 0)
            {
                report.AppendLine("判定に使用した髪のワールド範囲: " + CapFitterDiagnosticReport.BoundsText(worldBounds));
                report.AppendLine($"円柱中心からの高さ（円柱の上方向）: {CapFitterDiagnosticReport.Number(minY)} ～ {CapFitterDiagnosticReport.Number(maxY)}");
            }
            report.AppendLine("頂点の処理結果（最初に該当した理由。各項目の合計＝処理頂点数）:");
            report.AppendLine($"  マスクで除外（値 <= 0.001）: {MaskExcluded}");
            Add(report, CapCylinderRejection.AboveTop, "円柱の天面より上");
            Add(report, CapCylinderRejection.BottomRimInsideRadius, "底面付近・半径内（仕様上動かさない）");
            Add(report, CapCylinderRejection.BelowBottomInsideRadius, "底面より下・半径内（横方向の補正不要）");
            Add(report, CapCylinderRejection.StrengthZero, "底面より下の強さが0");
            Add(report, CapCylinderRejection.FalloffZero, "底面より下のカーブ値が0");
            Add(report, CapCylinderRejection.InfluenceTooSmall, "影響量が微小または不正");
            report.AppendLine($"  マスク乗算後の影響量 <= 0.0001: {CombinedWeightExcluded}");
            report.AppendLine($"  計算後の移動量が微小（メッシュ座標で1e-6以下）: {Unchanged}");
            report.AppendLine($"  有限の変形デルタ: {Changed}, 不正な変形デルタ（NaN/Infinity）: {InvalidDelta}");
            report.AppendLine($"集計合計={Accounted}, 処理頂点数={Visited}, 不正な入力座標={InvalidPosition}（別集計）");
        }
        private void Add(StringBuilder report, CapCylinderRejection reason, string label)
            => report.AppendLine($"  {label}: {Rejections[(int)reason]}");
    }

    internal static class CapFitterDiagnosticReport
    {
        internal static string Number(float value) => value.ToString("G9", CultureInfo.InvariantCulture);
        internal static string Vector(Vector3 v) => $"({Number(v.x)}, {Number(v.y)}, {Number(v.z)})";
        internal static string BoundsText(Bounds b) => $"min={Vector(b.min)}, max={Vector(b.max)}, size={Vector(b.size)}";

        internal static StringBuilder Create(RimeRimeCapFitter builder)
        {
            var report = new StringBuilder();
            report.AppendLine($"CapFitter 詳細診断 v{RimeRimeFitterInfo.Version} / {DateTimeOffset.Now:O}");
            report.AppendLine($"Unity={Application.unityVersion}, OS={SystemInfo.operatingSystem}, PlayMode={Application.isPlaying}");
            Package(report, typeof(ModularAvatarMenuItem), "Modular Avatar");
            Package(report, typeof(NDMFPreview), "NDMF");
            report.AppendLine($"NDMF全体プレビュー={NDMFPreviewPrefs.instance.EnablePreview}, 停止深度={NDMFPreview.DisablePreviewDepth}, セッション有効={PreviewSession.Current != null}");
            report.AppendLine("注意: 元の髪を診断します。MA等による表示用プレビューとの座標の一致や、個別プレビューの有効状態はこのログだけでは保証しません。");
            report.AppendLine("頂点座標: BakeMesh(useScale=false) → 位置・回転のみでワールドへ → Rendererローカルへ変換（スケールの二重適用を補正）");
            report.AppendLine($"CapFitter有効={builder.isActiveAndEnabled}, 外部アニメーション作成モード={builder.editPreviewEnabled}, BlendShape={builder.blendShapeName}");
            TransformInfo(report, "帽子", builder.transform);
            var up = Quaternion.Euler(builder.CylinderWorldEuler) * Vector3.up;
            float half = Mathf.Max(.0005f, builder.height) * .5f;
            report.AppendLine($"円柱: worldPosition={Vector(builder.CylinderWorldPosition)}, worldEuler={Vector(builder.CylinderWorldEuler)}, up={Vector(up)}");
            report.AppendLine($"円柱: 半径={Number(builder.radius)}, 高さ={Number(builder.height)}, 有効高さ範囲=[{Number(-half)}, {Number(half)}], 座標バージョン={builder.cylinderCoordinatesVersion}");
            report.AppendLine($"底面より下: mode={builder.blendShapeMode}, strength={Number(builder.shrinkAmount)}");
            report.AppendLine("カーブ（time,value,inTangent,outTangent）: " + (builder.falloffCurve == null ? "null" :
                string.Join("; ", builder.falloffCurve.keys.Select(k => $"{Number(k.time)},{Number(k.value)},{Number(k.inTangent)},{Number(k.outTangent)}"))));
            // Types and object names only: no component serialization, absolute asset paths or account data.
            report.AppendLine("階層内の外部コンポーネント（存在のみ。関与を断定する情報ではありません）:");
            foreach (var c in builder.transform.root.GetComponentsInChildren<Component>(true)
                .Where(c => c != null && !(c is Transform)))
            {
                Type type = c.GetType();
                string ns = type.Namespace ?? "";
                if (ns.StartsWith("UnityEngine", StringComparison.Ordinal) || ns.StartsWith("UnityEditor", StringComparison.Ordinal)
                    || ns.StartsWith("VRC", StringComparison.Ordinal) || ns.StartsWith("RimeRime.CapFitter", StringComparison.Ordinal)) continue;
                report.AppendLine($"  {Path(c.transform)}: {type.FullName}" + (c is Behaviour b ? $", enabled={b.enabled}" : ""));
            }
            return report;
        }

        internal static void RendererInfo(StringBuilder report, SkinnedMeshRenderer renderer, Texture2D[] masks)
        {
            report.AppendLine();
            report.AppendLine("=== 対象の髪 ===");
            TransformInfo(report, "髪", renderer.transform);
            report.AppendLine($"enabled={renderer.enabled}, activeInHierarchy={renderer.gameObject.activeInHierarchy}, updateWhenOffscreen={renderer.updateWhenOffscreen}, quality={renderer.quality}");
            report.AppendLine("Renderer.bounds（元Renderer）: " + BoundsText(renderer.bounds));
            report.AppendLine("Renderer.localBounds: " + BoundsText(renderer.localBounds));
            TransformInfo(report, "RootBone", renderer.rootBone);
            var bones = renderer.bones;
            report.AppendLine($"bones={bones.Length}, null bones={bones.Count(b => b == null)}");
            foreach (var bone in bones.Where(b => b != null).Distinct()) TransformInfo(report, "Bone", bone);
            for (Transform t = renderer.transform.parent; t != null; t = t.parent) TransformInfo(report, "髪の親", t);
            Mesh mesh = renderer.sharedMesh;
            if (mesh == null) { report.AppendLine("メッシュ未設定"); return; }
            report.AppendLine($"mesh={mesh.name}, 頂点数={mesh.vertexCount}, readable={mesh.isReadable}, subMeshes={mesh.subMeshCount}, UV数={mesh.uv.Length}, bindposes={mesh.bindposes.Length}, boneWeights={mesh.boneWeights.Length}");
            report.AppendLine("元Mesh.bounds（ローカル）: " + BoundsText(mesh.bounds));
            for (int i = 0; i < mesh.blendShapeCount; i++)
                report.AppendLine($"BlendShape[{i}] {mesh.GetBlendShapeName(i)}={Number(renderer.GetBlendShapeWeight(i))}");
            for (int i = 0; i < Math.Max(mesh.subMeshCount, masks?.Length ?? 0); i++)
            {
                var mask = masks != null && i < masks.Length ? masks[i] : null;
                report.AppendLine($"Mask[{i}]: " + (mask == null ? "なし（適用値1）" : $"{mask.name}, {mask.width}x{mask.height}, readable={mask.isReadable}, wrap={mask.wrapMode}, filter={mask.filterMode}"));
            }
        }
        private static void Package(StringBuilder report, Type type, string label)
        {
            var package = PackageInfo.FindForAssembly(type.Assembly);
            report.AppendLine($"{label}={package?.version ?? "package不明"}, assembly={type.Assembly.GetName().Version}");
        }
        private static void TransformInfo(StringBuilder report, string label, Transform t)
        {
            if (t == null) { report.AppendLine(label + "=null"); return; }
            report.AppendLine($"{label}: {Path(t)}, worldPosition={Vector(t.position)}, worldEuler={Vector(t.eulerAngles)}, localScale={Vector(t.localScale)}, lossyScale={Vector(t.lossyScale)}");
        }
        private static string Path(Transform t)
        {
            var parts = new System.Collections.Generic.List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts);
        }
    }
}

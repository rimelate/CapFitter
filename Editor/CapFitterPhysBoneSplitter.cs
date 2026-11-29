using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using VRC.Dynamics;
using VRC.SDK3.Dynamics.PhysBone.Components;

namespace RimeRime.CapFitter.Editor
{
    // 帽子オン時に使う「底面から下だけ揺れるPhysBone」1つ分。
    internal sealed class PhysBoneSplitGroup
    {
        public Transform Root;
        public readonly List<Transform> Starts = new List<Transform>();
        public readonly List<Transform> Ignore = new List<Transform>();
        public bool ForceIgnoreRoot;
        public float NormalizedStart;
    }

    internal sealed class PhysBoneSplitPlan
    {
        public VRCPhysBone Source;
        public readonly List<PhysBoneSplitGroup> Groups = new List<PhysBoneSplitGroup>();
        public int FixedBoneCount;
    }

    // アニメーションで切り替える値。帽子オン・オフそれぞれの値を持つ。
    internal readonly struct FitterToggleBinding
    {
        public readonly Transform Target;
        public readonly System.Type Type;
        public readonly string Property;
        public readonly float OnValue;
        public readonly float OffValue;

        public FitterToggleBinding(Transform target, System.Type type, string property, float onValue, float offValue)
        {
            Target = target;
            Type = type;
            Property = property;
            OnValue = onValue;
            OffValue = offValue;
        }
    }

    internal static class CapFitterPhysBoneSplitter
    {
        private const float RadiusMargin = 1.25f;
        private const float MinimumWeight = 0.0001f;

        internal static List<PhysBoneSplitPlan> Analyze(
            RimeRimeCapFitter builder,
            IEnumerable<SkinnedMeshRenderer> renderers,
            Transform avatarRoot,
            ICollection<VRCPhysBone> claimed = null)
        {
            var plans = new List<PhysBoneSplitPlan>();
            if (builder == null || avatarRoot == null) return plans;

            HashSet<Transform> weightedBones = CollectWeightedBones(renderers);
            if (weightedBones.Count == 0) return plans;

            Quaternion rotation = Quaternion.Euler(builder.CylinderWorldEuler);
            var region = new CylinderRegion(
                builder.CylinderWorldPosition,
                rotation * Vector3.up,
                Mathf.Max(0.0005f, builder.radius),
                Mathf.Max(0.0005f, builder.height));

            foreach (VRCPhysBone physBone in avatarRoot.GetComponentsInChildren<VRCPhysBone>(true))
            {
                if (physBone == null || !physBone.enabled) continue;
                if (claimed != null && claimed.Contains(physBone)) continue;

                PhysBoneSplitPlan plan = AnalyzeOne(physBone, weightedBones, region);
                if (plan != null) plans.Add(plan);
            }

            return plans;
        }

        private static PhysBoneSplitPlan AnalyzeOne(
            VRCPhysBone physBone,
            HashSet<Transform> weightedBones,
            CylinderRegion region)
        {
            Transform root = physBone.rootTransform != null ? physBone.rootTransform : physBone.transform;
            var ignored = new HashSet<Transform>((physBone.ignoreTransforms ?? new List<Transform>()).Where(t => t != null));
            if (ignored.Contains(root)) return null;

            List<Transform> chain = CollectChain(root, ignored);
            // 対象の髪にウェイトがあるPhysBoneだけを扱う（耳や帽子自体の揺れものは触らない）。
            if (!chain.Any(weightedBones.Contains)) return null;
            // 帽子の中から始まっていないPhysBoneは、帽子オン時もそのまま揺らす。
            if (!region.Contains(root.position)) return null;

            var plan = new PhysBoneSplitPlan { Source = physBone };
            var splitsByParent = new Dictionary<Transform, List<Transform>>();
            var stack = new Stack<Transform>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Transform current = stack.Pop();
                plan.FixedBoneCount++;
                foreach (Transform child in current)
                {
                    if (ignored.Contains(child)) continue;
                    if (region.Contains(child.position))
                    {
                        stack.Push(child);
                        continue;
                    }

                    // 帽子の中から外へ出た最初の関節を、帽子オン時の揺れの起点にする。
                    if (!splitsByParent.TryGetValue(current, out List<Transform> starts))
                    {
                        starts = new List<Transform>();
                        splitsByParent.Add(current, starts);
                    }

                    starts.Add(child);
                }
            }

            foreach (KeyValuePair<Transform, List<Transform>> pair in splitsByParent)
            {
                plan.Groups.Add(BuildGroup(root, pair.Key, pair.Value, ignored));
            }

            return plan;
        }

        private static PhysBoneSplitGroup BuildGroup(
            Transform physBoneRoot,
            Transform parent,
            List<Transform> starts,
            HashSet<Transform> ignored)
        {
            var group = new PhysBoneSplitGroup();
            group.Starts.AddRange(starts);
            if (starts.Count == 1)
            {
                group.Root = starts[0];
            }
            else
            {
                // 同じ親から複数の束が出る場合は1つにまとめ、親（帽子の中）は動かさない。
                group.Root = parent;
                group.ForceIgnoreRoot = true;
                foreach (Transform sibling in parent)
                {
                    if (!starts.Contains(sibling) && !ignored.Contains(sibling)) group.Ignore.Add(sibling);
                }
            }

            foreach (Transform ignoredTransform in ignored)
            {
                if (ignoredTransform.IsChildOf(group.Root)) group.Ignore.Add(ignoredTransform);
            }

            group.NormalizedStart = starts
                .Select(start => NormalizedPosition(physBoneRoot, start, ignored))
                .DefaultIfEmpty(0f)
                .Average();
            return group;
        }

        // 元のPhysBoneの長さに対して、揺れの起点がどの位置にあるか（0〜1）。カーブの引き継ぎに使う。
        private static float NormalizedPosition(Transform physBoneRoot, Transform start, HashSet<Transform> ignored)
        {
            float before = 0f;
            for (Transform current = start; current != null && current != physBoneRoot; current = current.parent)
            {
                if (current.parent == null) break;
                before += Vector3.Distance(current.position, current.parent.position);
            }

            float after = LongestDescendantLength(start, ignored);
            float total = before + after;
            return total > 0.000001f ? Mathf.Clamp01(before / total) : 0f;
        }

        private static float LongestDescendantLength(Transform start, HashSet<Transform> ignored)
        {
            float longest = 0f;
            foreach (Transform child in start)
            {
                if (ignored.Contains(child)) continue;
                float length = Vector3.Distance(start.position, child.position) + LongestDescendantLength(child, ignored);
                longest = Mathf.Max(longest, length);
            }

            return longest;
        }

        private static List<Transform> CollectChain(Transform root, HashSet<Transform> ignored)
        {
            var result = new List<Transform>();
            var stack = new Stack<Transform>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                Transform current = stack.Pop();
                result.Add(current);
                foreach (Transform child in current)
                {
                    if (!ignored.Contains(child)) stack.Push(child);
                }
            }

            return result;
        }

        private static HashSet<Transform> CollectWeightedBones(IEnumerable<SkinnedMeshRenderer> renderers)
        {
            var bones = new HashSet<Transform>();
            foreach (SkinnedMeshRenderer renderer in renderers ?? Enumerable.Empty<SkinnedMeshRenderer>())
            {
                if (renderer == null || renderer.sharedMesh == null) continue;
                Transform[] rendererBones = renderer.bones;
                BoneWeight[] weights = renderer.sharedMesh.boneWeights;
                if (rendererBones == null || weights == null) continue;

                foreach (BoneWeight weight in weights)
                {
                    AddWeightedBone(bones, rendererBones, weight.boneIndex0, weight.weight0);
                    AddWeightedBone(bones, rendererBones, weight.boneIndex1, weight.weight1);
                    AddWeightedBone(bones, rendererBones, weight.boneIndex2, weight.weight2);
                    AddWeightedBone(bones, rendererBones, weight.boneIndex3, weight.weight3);
                }
            }

            return bones;
        }

        private static void AddWeightedBone(HashSet<Transform> bones, Transform[] rendererBones, int index, float weight)
        {
            if (weight <= MinimumWeight || index < 0 || index >= rendererBones.Length) return;
            Transform bone = rendererBones[index];
            if (bone != null) bones.Add(bone);
        }

        // ビルド時に、帽子オン用のPhysBoneを作り、切り替えに使う値を返す。
        internal static List<FitterToggleBinding> Apply(
            RimeRimeCapFitter builder,
            Transform avatarRoot,
            IReadOnlyList<PhysBoneSplitPlan> plans,
            bool initialOn,
            ICollection<VRCPhysBone> claimed)
        {
            var bindings = new List<FitterToggleBinding>();
            if (plans == null || plans.Count == 0) return bindings;

            // 帽子オン用は、どの揺れものの階層にも入らないようアバター直下に置く。
            var holder = new GameObject("CapFitter_PhysBone_" + builder.blendShapeName);
            holder.transform.SetParent(avatarRoot, false);
            bindings.Add(new FitterToggleBinding(holder.transform, typeof(GameObject), "m_IsActive", 1f, 0f));

            foreach (PhysBoneSplitPlan plan in plans)
            {
                VRCPhysBone source = plan.Source;
                claimed.Add(source);
                // 帽子をかぶったとき、帽子の中の髪を初期姿勢に戻す。揺れ方そのものは変えない。
                SetResetWhenDisabled(source);

                for (int i = 0; i < plan.Groups.Count; i++)
                {
                    PhysBoneSplitGroup group = plan.Groups[i];
                    var child = new GameObject(source.name + "_" + group.Root.name);
                    child.transform.SetParent(holder.transform, false);
                    var copy = child.AddComponent<VRCPhysBone>();
                    EditorUtility.CopySerialized(source, copy);
                    copy.rootTransform = group.Root;
                    copy.ignoreTransforms = group.Ignore.Distinct().ToList();
                    if (group.ForceIgnoreRoot) copy.multiChildType = VRCPhysBoneBase.MultiChildType.Ignore;
                    // 帽子オン用が複数ある場合は、同じパラメーターを取り合わないよう外す。
                    if (plan.Groups.Count > 1) copy.parameter = string.Empty;
                    copy.enabled = true;
                    RemapCurves(copy, group.NormalizedStart);
                    claimed.Add(copy);
                }

                Transform toggleTarget = ResolveSourceToggleTarget(source, avatarRoot, out System.Type type, out string property);
                if (toggleTarget.TryGetComponent(out VRCPhysBone moved)) claimed.Add(moved);
                bindings.Add(new FitterToggleBinding(toggleTarget, type, property, 0f, 1f));
            }

            foreach (FitterToggleBinding binding in bindings)
            {
                ApplyInitialValue(binding, initialOn);
            }

            return bindings;
        }

        private static Transform ResolveSourceToggleTarget(
            VRCPhysBone source,
            Transform avatarRoot,
            out System.Type type,
            out string property)
        {
            // 同じオブジェクトに1つだけなら、その場でコンポーネントのオンオフを切り替える。
            if (source.GetComponents<VRCPhysBone>().Length == 1)
            {
                type = typeof(VRCPhysBone);
                property = "m_Enabled";
                return source.transform;
            }

            // 複数並んでいるとアニメーションで区別できないため、専用のオブジェクトへ移す。
            var moved = new GameObject("CapFitter_PhysBoneOriginal_" + source.name);
            moved.transform.SetParent(avatarRoot, false);
            var copy = moved.AddComponent<VRCPhysBone>();
            EditorUtility.CopySerialized(source, copy);
            if (copy.rootTransform == null) copy.rootTransform = source.transform;
            Object.DestroyImmediate(source);
            type = typeof(GameObject);
            property = "m_IsActive";
            return moved.transform;
        }

        private static void ApplyInitialValue(FitterToggleBinding binding, bool initialOn)
        {
            bool value = (initialOn ? binding.OnValue : binding.OffValue) > 0.5f;
            if (binding.Type == typeof(GameObject))
            {
                binding.Target.gameObject.SetActive(value);
            }
            else if (binding.Target.GetComponent(binding.Type) is Behaviour behaviour)
            {
                behaviour.enabled = value;
            }
        }

        private static void SetResetWhenDisabled(VRCPhysBone physBone)
        {
            var serialized = new SerializedObject(physBone);
            SerializedProperty property = serialized.FindProperty("resetWhenDisabled");
            if (property == null) return;
            property.boolValue = true;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void RemapCurves(VRCPhysBone physBone, float start)
        {
            if (start <= 0.001f) return;
            var serialized = new SerializedObject(physBone);
            SerializedProperty iterator = serialized.GetIterator();
            bool enterChildren = true;
            while (iterator.Next(enterChildren))
            {
                enterChildren = true;
                if (iterator.propertyType != SerializedPropertyType.AnimationCurve) continue;
                enterChildren = false;
                AnimationCurve curve = iterator.animationCurveValue;
                if (curve == null || curve.length == 0) continue;
                iterator.animationCurveValue = RemapCurve(curve, start);
            }

            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        // 元のカーブのうち、揺れの起点より先の部分を0〜1に引き伸ばす。
        internal static AnimationCurve RemapCurve(AnimationCurve curve, float start)
        {
            float scale = 1f - start;
            if (scale < 0.01f)
            {
                float end = curve.Evaluate(1f);
                return new AnimationCurve(new Keyframe(0f, end), new Keyframe(1f, end));
            }

            const float delta = 0.001f;
            float slope = (curve.Evaluate(Mathf.Min(1f, start + delta)) - curve.Evaluate(Mathf.Max(0f, start - delta))) /
                          (Mathf.Min(1f, start + delta) - Mathf.Max(0f, start - delta));
            var keys = new List<Keyframe> { new Keyframe(0f, curve.Evaluate(start), slope * scale, slope * scale) };
            foreach (Keyframe key in curve.keys)
            {
                if (key.time <= start + 0.0001f) continue;
                keys.Add(new Keyframe((key.time - start) / scale, key.value, key.inTangent * scale, key.outTangent * scale));
            }

            if (keys.Count == 1) keys.Add(new Keyframe(1f, curve.Evaluate(1f)));
            return new AnimationCurve(keys.ToArray())
            {
                preWrapMode = curve.preWrapMode,
                postWrapMode = curve.postWrapMode
            };
        }

        private readonly struct CylinderRegion
        {
            private readonly Vector3 _center;
            private readonly Vector3 _up;
            private readonly float _radius;
            private readonly float _halfHeight;

            public CylinderRegion(Vector3 center, Vector3 up, float radius, float height)
            {
                _center = center;
                _up = up.normalized;
                _radius = radius * RadiusMargin;
                _halfHeight = height * 0.5f;
            }

            // 底面より上で半径内なら「帽子の中」。天面より上も、帽子に隠れる頭頂部として中に含める。
            public bool Contains(Vector3 point)
            {
                Vector3 delta = point - _center;
                float y = Vector3.Dot(delta, _up);
                if (y < -_halfHeight) return false;
                Vector3 radial = delta - _up * y;
                return radial.magnitude <= _radius;
            }
        }
    }
}

#if UNITY_EDITOR

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    [CustomEditor(typeof(RimeRimeHoodieFitter))]
    [CanEditMultipleObjects]
    internal class RimeRimeHoodieFitterEditor : UnityEditor.Editor
    {
        private const string MaskFoldoutKey = "RimeRime.HoodieFitter.MaskFoldout";
        private const int MaskPickerControlBase = 58200;

        private SerializedProperty _targetRenderers;
        private SerializedProperty _fitProxyRenderers;
        private SerializedProperty _stopRenderers;
        private SerializedProperty _menuLabel;
        private SerializedProperty _innerTolerance;
        private SerializedProperty _hairNormalDirectionBlend;
        private SerializedProperty _exclusionMasks;
        private SerializedProperty _blendShapeName;
        private SerializedProperty _parameterName;
        private SerializedProperty _createToggle;
        private SerializedProperty _toggleDefaultOn;
        private SerializedProperty _editPreviewEnabled;

        private GUIStyle _cardStyle;
        private GUIStyle _hintStyle;
        private readonly Dictionary<int, Texture> _maskPreviewCache = new Dictionary<int, Texture>();

        private RimeRimeHoodieFitter Builder => (RimeRimeHoodieFitter)target;

        private void OnEnable()
        {
            _targetRenderers = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.targetRenderers));
            _fitProxyRenderers = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.fitProxyRenderers));
            _stopRenderers = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.stopRenderers));
            _menuLabel = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.menuLabel));
            _innerTolerance = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.innerTolerance));
            _hairNormalDirectionBlend = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.hairNormalDirectionBlend));
            _exclusionMasks = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.exclusionMasks));
            _blendShapeName = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.blendShapeName));
            _parameterName = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.parameterName));
            _createToggle = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.createToggle));
            _toggleDefaultOn = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.toggleDefaultOn));
            _editPreviewEnabled = serializedObject.FindProperty(nameof(RimeRimeHoodieFitter.editPreviewEnabled));

            Builder.SyncMaskEntries();
            EnsureDefaultNames();
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(Builder);
        }

        public override void OnInspectorGUI()
        {
            InitStyles();
            serializedObject.Update();
            EnsureDefaultNames();

            EditorGUILayout.LabelField(
                "rimerime HoodieFitter",
                "Version " + RimeRimeFitterInfo.Version);
            EditorGUILayout.Space(4f);
            DrawTargetCard();
            DrawFitCard();
            DrawToggleMenuCard();

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawTargetCard()
        {
            BeginCard("1. 対象メッシュ");

            bool hasProxy = Builder.fitProxyRenderers != null && Builder.fitProxyRenderers.Any(r => r != null);
            if (!hasProxy)
            {
                if (GUILayout.Button("子からフード形状を自動検出", GUILayout.Height(24f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    Undo.RecordObject(Builder, "Auto Find Hoodie Proxy Renderers");
                    Builder.AutoFindProxyRenderers();
                    EditorUtility.SetDirty(Builder);
                    if (Builder.editPreviewEnabled) RefreshEditPreview();
                    serializedObject.Update();
                    SceneView.RepaintAll();
                }

                EditorGUILayout.Space(4f);
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_fitProxyRenderers, new GUIContent("フード形状"), true);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(Builder);
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                serializedObject.Update();
                SceneView.RepaintAll();
            }

            EditorGUILayout.LabelField("フード本体、または内側判定用の軽いプロキシメッシュを指定します。", _hintStyle);
            EditorGUILayout.Space(8f);

            bool hasAnyTargetRenderer = Builder.targetRenderers.Any(r => r != null);
            if (!hasAnyTargetRenderer)
            {
                if (GUILayout.Button("髪メッシュを自動検出", GUILayout.Height(24f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    Undo.RecordObject(Builder, "Auto Find Hair Renderers");
                    Builder.AutoFindTargetRenderers();
                    AutoSetupFromRenderers();
                    EditorUtility.SetDirty(Builder);
                    if (Builder.editPreviewEnabled) RefreshEditPreview();
                    serializedObject.Update();
                    SceneView.RepaintAll();
                }

                EditorGUILayout.Space(4f);
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_targetRenderers, new GUIContent("変形する髪メッシュ"), true);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                bool removedDuplicates = RemoveDuplicateRenderers();
                AutoSetupFromRenderers();
                if (removedDuplicates)
                {
                    serializedObject.Update();
                }

                Builder.SyncMaskEntries();
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                serializedObject.Update();
                SceneView.RepaintAll();
            }

            if (!Builder.targetRenderers.Any(r => r != null))
            {
                EditorGUILayout.HelpBox(
                    "Hoodie_Fit ブレンドシェイプを追加する髪の SkinnedMeshRenderer を指定してください。",
                    MessageType.Info);
            }
            else
            {
                EditorGUILayout.Space(6f);
                DrawMaskEntriesFoldout();
            }

            EditorGUILayout.Space(8f);

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_stopRenderers, new GUIContent("貫通させないメッシュ"), true);
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(Builder);
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                serializedObject.Update();
                SceneView.RepaintAll();
            }

            EditorGUILayout.LabelField("髪が貫通してはいけない頭・顔・体などの Renderer を指定します。", _hintStyle);

            EndCard();
        }

        private void DrawFitCard()
        {
            BeginCard("2. 補正設定");

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Slider(
                _innerTolerance,
                0f,
                0.08f,
                new GUIContent("内側の髪の影響範囲", "フード外の髪は内側へ戻し、近い髪も範囲内で補正します。"));
            EditorGUILayout.Slider(
                _hairNormalDirectionBlend,
                0f,
                1f,
                new GUIContent("髪法線方向ブレンド", "髪表面の裏方向を混ぜ、縮み方を髪の流れに寄せます。"));
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(Builder);
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                SceneView.RepaintAll();
            }

            EndCard();
        }

        private void DrawEditPreviewControls()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("外部メニュー用BlendShape", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(_editPreviewEnabled, new GUIContent("編集用BlendShapeを表示"));
                if (EditorGUI.EndChangeCheck())
                {
                    RefreshEditPreview();
                }

                EditorGUILayout.LabelField(
                    "対象メッシュを一時Meshに差し替えて、生成予定のBlendShapeをInspectorから確認できるようにします。Weightは固定しません。",
                    _hintStyle);
                EditorGUILayout.LabelField("BlendShape", _blendShapeName.stringValue, _hintStyle);
            }
        }
        private void RefreshEditPreview()
        {
            serializedObject.ApplyModifiedProperties();
            RimeRimeCapFitterBuildHelpers.RefreshEditPreview(Builder, true);
            serializedObject.Update();
            SceneView.RepaintAll();
            Repaint();
        }
        private void DrawToggleMenuCard()
        {
            BeginCard("3. オンオフメニュー");

            EditorGUILayout.LabelField("メニュー設定", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                string oldBlendShapeName = _blendShapeName.stringValue;
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(_menuLabel, new GUIContent("メニュー名"));
                EditorGUILayout.PropertyField(_toggleDefaultOn, new GUIContent("デフォルトでオン"));

                if (EditorGUI.EndChangeCheck())
                {
                    SyncNamesFromMenuLabel();
                    bool blendShapeNameChanged = oldBlendShapeName != _blendShapeName.stringValue;
                    serializedObject.ApplyModifiedProperties();
                    if (Builder.editPreviewEnabled && blendShapeNameChanged) RefreshEditPreview();
                }
            }

            DrawGenerateToggleButton();
            DrawEditPreviewControls();

            EndCard();
        }
        private void DrawGenerateToggleButton()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("MAメニュー生成", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                if (GUILayout.Button("MAオンオフメニューを生成/更新", GUILayout.Height(26f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    SyncNamesFromMenuLabel();
                    serializedObject.ApplyModifiedProperties();
                    RimeRimeCapFitterBuildHelpers.CreateOrUpdateHoodieFitterToggle(Builder, true);
                    serializedObject.Update();
                    Repaint();
                }

                if (Builder.generatedToggleObject != null)
                {
                    EditorGUILayout.ObjectField("生成済み", Builder.generatedToggleObject, typeof(GameObject), true);
                }
                else
                {
                    EditorGUILayout.LabelField("未生成です。メニューで切り替えたい場合は上のボタンでMA構成を作成してください。", _hintStyle);
                }

                EditorGUILayout.LabelField(
                    "Animator、MenuItem、ParameterをHierarchyに作成します。生成後は他のメニュー作成ツールと同じように編集できます。",
                    _hintStyle);
            }
        }
        private void DrawMaskEntriesFoldout()
        {
            bool expanded = SessionState.GetBool(MaskFoldoutKey, false);
            expanded = EditorGUILayout.Foldout(expanded, "マテリアル別マスク", true);
            SessionState.SetBool(MaskFoldoutKey, expanded);

            if (!expanded)
            {
                return;
            }

            EditorGUILayout.LabelField("黒い部分はフード補正から除外されます。", _hintStyle);
            EditorGUILayout.Space(4f);
            DrawMaskEntries();
        }

        private void DrawMaskEntries()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("マスク", EditorStyles.boldLabel, GUILayout.Width(80f));
            EditorGUILayout.LabelField("四角をクリック、またはテクスチャをドラッグして指定します。", _hintStyle);
            EditorGUILayout.EndHorizontal();

            for (int i = 0; i < _exclusionMasks.arraySize; i++)
            {
                SerializedProperty entry = _exclusionMasks.GetArrayElementAtIndex(i);
                SerializedProperty rendererProperty = entry.FindPropertyRelative("renderer");
                SerializedProperty materialNameProperty = entry.FindPropertyRelative("materialName");
                SerializedProperty materialSlotProperty = entry.FindPropertyRelative("materialSlot");
                SerializedProperty maskProperty = entry.FindPropertyRelative("mask");

                Object rendererObject = rendererProperty.objectReferenceValue;
                string rendererName = rendererObject != null ? rendererObject.name : "Renderer";
                string materialName = string.IsNullOrWhiteSpace(materialNameProperty.stringValue)
                    ? "要素 " + materialSlotProperty.intValue
                    : materialNameProperty.stringValue;

                Rect rowRect = EditorGUILayout.GetControlRect(false, 22f);
                float previewSize = 18f;
                float spacing = 8f;
                float rendererWidth = Mathf.Min(140f, rowRect.width * 0.34f);
                float materialWidth = Mathf.Min(170f, rowRect.width * 0.38f);

                Rect rendererRect = new Rect(rowRect.x, rowRect.y + 1f, rendererWidth, EditorGUIUtility.singleLineHeight);
                Rect materialRect = new Rect(rendererRect.xMax + spacing, rowRect.y + 1f, materialWidth, EditorGUIUtility.singleLineHeight);
                Rect previewRect = new Rect(rowRect.xMax - previewSize, rowRect.y + 2f, previewSize, previewSize);

                EditorGUI.LabelField(rendererRect, rendererName);
                EditorGUI.LabelField(materialRect, materialName);
                DrawMaskPreviewField(previewRect, maskProperty, MaskPickerControlBase + i);
            }
        }

        private void DrawMaskPreviewField(Rect previewRect, SerializedProperty maskProperty, int controlId)
        {
            Texture2D currentMask = maskProperty.objectReferenceValue as Texture2D;

            EditorGUI.DrawRect(previewRect, new Color(0.18f, 0.18f, 0.18f, 1f));
            if (currentMask != null)
            {
                Texture previewTexture = GetMaskPreviewTexture(currentMask);
                if (previewTexture != null)
                {
                    GUI.DrawTexture(previewRect, previewTexture, ScaleMode.ScaleToFit, true);
                }
            }
            else
            {
                EditorGUI.LabelField(previewRect, GUIContent.none, EditorStyles.helpBox);
            }

            EditorGUI.DrawRect(new Rect(previewRect.x, previewRect.y, previewRect.width, 1f), new Color(0f, 0f, 0f, 0.35f));
            EditorGUI.DrawRect(new Rect(previewRect.x, previewRect.yMax - 1f, previewRect.width, 1f), new Color(1f, 1f, 1f, 0.08f));

            Event currentEvent = Event.current;
            if (currentEvent.type == EventType.MouseDown && previewRect.Contains(currentEvent.mousePosition))
            {
                EditorGUIUtility.ShowObjectPicker<Texture2D>(currentMask, false, string.Empty, controlId);
                currentEvent.Use();
            }

            if (currentEvent.type == EventType.DragUpdated || currentEvent.type == EventType.DragPerform)
            {
                if (previewRect.Contains(currentEvent.mousePosition))
                {
                    bool hasTexture = DragAndDrop.objectReferences.Any(obj => obj is Texture2D);
                    if (hasTexture)
                    {
                        DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                        if (currentEvent.type == EventType.DragPerform)
                        {
                            DragAndDrop.AcceptDrag();
                            maskProperty.objectReferenceValue = DragAndDrop.objectReferences.OfType<Texture2D>().FirstOrDefault();
                            serializedObject.ApplyModifiedProperties();
                            Builder.NotifyMaskChanged();
                            EditorUtility.SetDirty(Builder);
                            if (Builder.editPreviewEnabled) RefreshEditPreview();
                            SceneView.RepaintAll();
                            Repaint();
                            GUI.changed = true;
                        }

                        currentEvent.Use();
                    }
                }
            }

            if (Event.current.commandName == "ObjectSelectorUpdated" && EditorGUIUtility.GetObjectPickerControlID() == controlId)
            {
                maskProperty.objectReferenceValue = EditorGUIUtility.GetObjectPickerObject() as Texture2D;
                serializedObject.ApplyModifiedProperties();
                Builder.NotifyMaskChanged();
                EditorUtility.SetDirty(Builder);
                            if (Builder.editPreviewEnabled) RefreshEditPreview();
                SceneView.RepaintAll();
                Repaint();
            }
        }

        private Texture GetMaskPreviewTexture(Texture2D mask)
        {
            if (mask == null) return null;

            int key = mask.GetInstanceID();
            if (_maskPreviewCache.TryGetValue(key, out Texture cachedPreview) && cachedPreview != null)
            {
                return cachedPreview;
            }

            Texture previewTexture = AssetPreview.GetAssetPreview(mask) ?? AssetPreview.GetMiniThumbnail(mask);
            if (previewTexture != null)
            {
                _maskPreviewCache[key] = previewTexture;
            }

            return previewTexture;
        }
        private void AutoSetupFromRenderers()
        {
            Builder.SyncMaskEntries();
            Builder.originalMeshes = Builder.targetRenderers
                .Select(r => r != null ? r.sharedMesh : null)
                .ToList();

            if (string.IsNullOrWhiteSpace(Builder.menuLabel))
            {
                Builder.menuLabel = string.IsNullOrWhiteSpace(Builder.gameObject.name)
                    ? "Hoodie"
                    : Builder.gameObject.name;
            }

            SyncNamesFromMenuLabel();
            EditorUtility.SetDirty(Builder);
        }

        private void EnsureDefaultNames()
        {
            if (string.IsNullOrWhiteSpace(_menuLabel.stringValue))
            {
                _menuLabel.stringValue = string.IsNullOrWhiteSpace(Builder.gameObject.name)
                    ? "Hoodie"
                    : Builder.gameObject.name;
            }

            SyncNamesFromMenuLabel();
        }
        private void SyncNamesFromMenuLabel()
        {
            string label = string.IsNullOrWhiteSpace(_menuLabel.stringValue)
                ? "Hoodie"
                : _menuLabel.stringValue.Trim();
            if (_menuLabel.stringValue != label)
            {
                _menuLabel.stringValue = label;
            }

            string safe = RimeRimeCapFitterBuildHelpers.SanitizeIdentifier(label);
            if (string.IsNullOrWhiteSpace(safe))
            {
                safe = "Hoodie";
            }

            string blendShapeName = safe + "_Fit";
            if (_blendShapeName.stringValue != blendShapeName)
            {
                _blendShapeName.stringValue = blendShapeName;
            }

            if (string.IsNullOrWhiteSpace(_parameterName.stringValue))
            {
                string parameterName = safe + "_Fit";
                if (_parameterName.stringValue != parameterName)
                {
                    _parameterName.stringValue = parameterName;
                }
            }
        }
        private bool RemoveDuplicateRenderers()
        {
            var seen = new HashSet<SkinnedMeshRenderer>();
            var uniqueRenderers = new List<SkinnedMeshRenderer>(Builder.targetRenderers.Count);
            bool changed = false;

            foreach (SkinnedMeshRenderer renderer in Builder.targetRenderers)
            {
                if (renderer == null)
                {
                    uniqueRenderers.Add(null);
                    continue;
                }

                if (seen.Add(renderer))
                {
                    uniqueRenderers.Add(renderer);
                    continue;
                }

                uniqueRenderers.Add(null);
                changed = true;
            }

            if (!changed)
            {
                return false;
            }

            Undo.RecordObject(Builder, "Remove Duplicate Target Meshes");
            Builder.targetRenderers = uniqueRenderers;
            EditorUtility.SetDirty(Builder);
            return true;
        }

        private void BeginCard(string title)
        {
            InitStyles();
            EditorGUILayout.BeginVertical(_cardStyle);
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
            EditorGUILayout.Space(2f);
        }

        private void EndCard()
        {
            EditorGUILayout.EndVertical();
            EditorGUILayout.Space(6f);
        }

        private void InitStyles()
        {
            if (_cardStyle != null)
            {
                return;
            }

            _cardStyle = new GUIStyle("HelpBox")
            {
                padding = new RectOffset(12, 12, 10, 10),
                margin = new RectOffset(0, 0, 0, 0)
            };

            _hintStyle = new GUIStyle(EditorStyles.miniLabel)
            {
                wordWrap = true
            };
        }
    }

    internal static class RimeRimeHoodieFitterMenuItems
    {
        [MenuItem("GameObject/rimerime/HoodieFitter", false, 11)]
        private static void AddHoodieFitterToSelection(MenuCommand menuCommand)
        {
            GameObject targetObject = Selection.activeGameObject;
            if (targetObject == null)
            {
                return;
            }

            if (targetObject.GetComponent<RimeRimeHoodieFitter>() == null)
            {
                RimeRimeHoodieFitter fitter = Undo.AddComponent<RimeRimeHoodieFitter>(targetObject);
                Undo.RecordObject(fitter, "Initialize rimerime hoodiefitter");
                fitter.InitializeFromHierarchy();
                EditorUtility.SetDirty(fitter);
            }

            Selection.activeGameObject = targetObject;
        }

        [MenuItem("GameObject/rimerime/HoodieFitter", true)]
        private static bool ValidateAddHoodieFitterToSelection()
        {
            return Selection.activeGameObject != null;
        }
    }
}

#endif

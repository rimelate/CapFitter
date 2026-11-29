#if UNITY_EDITOR

using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    [CustomEditor(typeof(RimeRimeCapFitter))]
    internal partial class RimeRimeCapFitterEditor : UnityEditor.Editor
    {
        private const string CurveFoldoutKey = "RimeRime.CapFitter.CurveFoldout";
        private const string MaskFoldoutKey = "RimeRime.CapFitter.MaskFoldout";
        private const int MaskPickerControlBase = 47200;
        private const float CurveEditorHeight = 74f;

        private static readonly Color FillColor = new Color(0.15f, 0.75f, 1f, 0.16f);
        private static readonly Color OutlineColor = new Color(0.15f, 0.8f, 1f, 0.95f);
        private static readonly Color CurveColor = new Color(0.15f, 0.8f, 1f, 1f);
        private static readonly Rect CurveValueRange = new Rect(0f, 0f, 1f, 1f);

        private SerializedProperty _targetRenderers;
        private SerializedProperty _menuLabel;
        private SerializedProperty _radius;
        private SerializedProperty _height;
        private SerializedProperty _exclusionMasks;
        private SerializedProperty _blendShapeName;
        private SerializedProperty _parameterName;
        private SerializedProperty _blendShapeMode;
        private SerializedProperty _createToggle;
        private SerializedProperty _toggleDefaultOn;
        private SerializedProperty _shrinkAmount;
        private SerializedProperty _falloffCurve;
        private SerializedProperty _cylinderEuler;
        private SerializedProperty _editPreviewEnabled;

        private GUIStyle _cardStyle;
        private GUIStyle _hintStyle;
        private readonly Dictionary<int, Texture> _maskPreviewCache = new Dictionary<int, Texture>();

        private RimeRimeCapFitter Builder => (RimeRimeCapFitter)target;

        private void OnEnable()
        {
            RimeRimeCapFitterBuildHelpers.ClearEditPreview(Builder, false);
            Builder.EnsureCylinderCoordinates();
            CapFitterConfiguration.EnsureNames(Builder);
            CapFitterConfiguration.SyncGeneratedToggleSettings(Builder, false);
            serializedObject.Update();
            _targetRenderers = serializedObject.FindProperty(nameof(RimeRimeCapFitter.targetRenderers));
            _menuLabel = serializedObject.FindProperty(nameof(RimeRimeCapFitter.menuLabel));
            _radius = serializedObject.FindProperty(nameof(RimeRimeCapFitter.radius));
            _height = serializedObject.FindProperty(nameof(RimeRimeCapFitter.height));
            _exclusionMasks = serializedObject.FindProperty(nameof(RimeRimeCapFitter.exclusionMasks));
            _blendShapeName = serializedObject.FindProperty(nameof(RimeRimeCapFitter.blendShapeName));
            _parameterName = serializedObject.FindProperty(nameof(RimeRimeCapFitter.parameterName));
            _blendShapeMode = serializedObject.FindProperty(nameof(RimeRimeCapFitter.blendShapeMode));
            _createToggle = serializedObject.FindProperty(nameof(RimeRimeCapFitter.createToggle));
            _toggleDefaultOn = serializedObject.FindProperty(nameof(RimeRimeCapFitter.toggleDefaultOn));
            _shrinkAmount = serializedObject.FindProperty(nameof(RimeRimeCapFitter.shrinkAmount));
            _falloffCurve = serializedObject.FindProperty(nameof(RimeRimeCapFitter.falloffCurve));
            _cylinderEuler = serializedObject.FindProperty(nameof(RimeRimeCapFitter.cylinderLocalEuler));
            _editPreviewEnabled = serializedObject.FindProperty(nameof(RimeRimeCapFitter.editPreviewEnabled));

            Builder.EnsureCurveData();
            Builder.SyncMaskEntries();

            if (!Builder.cylinderPositionSet)
            {
                Builder.ApplyAutoCylinderPlacement();
                serializedObject.Update();
            }

            EnsureDefaultNames();
            serializedObject.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(Builder);
            RimeRimeEditPreviewLifetime.QueueRestore();
        }

        private void OnDisable()
        {
            if (Builder != null)
            {
                Builder.editSizeInScene = false;
            }

            Tools.hidden = false;
        }

        public override void OnInspectorGUI()
        {
            InitStyles();
            serializedObject.Update();
            EnsureDefaultNames();

            EditorGUILayout.LabelField(
                "rimerime CapFitter",
                "Version " + RimeRimeFitterInfo.Version);
            EditorGUILayout.Space(4f);

            DrawPreviewStatus();
            DrawTargetCard();
            DrawSizeCard();
            DrawToggleMenuCard();
            DrawPhysBoneCard();
            DrawDiagnostics();

            serializedObject.ApplyModifiedProperties();
        }

        private void OnSceneGUI()
        {
            if (!Builder.enabled || !Builder.editSizeInScene || Builder.targetRenderers.All(r => r == null))
            {
                Tools.hidden = false;
                return;
            }

            Tools.hidden = true;

            float radius = Mathf.Max(0.0005f, Builder.radius);
            float height = Mathf.Max(0.0005f, Builder.height);
            Quaternion cylinderRotation = Quaternion.Euler(Builder.CylinderWorldEuler);
            Vector3 cylinderPosition = Builder.CylinderWorldPosition;
            Vector3 cylinderUp = cylinderRotation * Vector3.up;

            using (new Handles.DrawingScope(Matrix4x4.TRS(cylinderPosition, cylinderRotation, Vector3.one)))
            {
                DrawSolidCylinder(radius, height);
            }

            EditorGUI.BeginChangeCheck();
            Vector3 movedPosition = Handles.PositionHandle(cylinderPosition, cylinderRotation);
            Quaternion movedRotation = Handles.RotationHandle(cylinderRotation, cylinderPosition);
            float movedRadius = Handles.RadiusHandle(cylinderRotation, cylinderPosition, radius);

            float handleSize = HandleUtility.GetHandleSize(cylinderPosition) * 0.08f;
            Vector3 movedTop = Handles.Slider(
                cylinderPosition + cylinderUp * (height * 0.5f),
                cylinderUp,
                handleSize,
                Handles.DotHandleCap,
                0f);
            Vector3 movedBottom = Handles.Slider(
                cylinderPosition - cylinderUp * (height * 0.5f),
                -cylinderUp,
                handleSize,
                Handles.DotHandleCap,
                0f);

            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(Builder, "Adjust Fit Cylinder");
                Builder.SetCylinderWorldPose(movedPosition, movedRotation);
                Builder.radius = Mathf.Max(0.0005f, movedRadius);
                Builder.height = Mathf.Max(0.0005f, Vector3.Distance(movedTop, movedBottom));
                EditorUtility.SetDirty(Builder);
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                SceneView.RepaintAll();
            }

            Handles.Label(
                cylinderPosition + cylinderUp * (HandleUtility.GetHandleSize(cylinderPosition) * 0.2f + height * 0.5f),
                "天面：これより上は変形しません");
            Handles.Label(cylinderPosition - cylinderUp * (height * 0.5f), "底面：下側は詳細カーブで調整");
        }

        private void DrawTargetCard()
        {
            BeginCard("1. ターゲットメッシュ");

            DrawCandidateSearch();

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_targetRenderers, new GUIContent("対象メッシュ"), true);
            if (EditorGUI.EndChangeCheck())
            {
                // Restore using the old renderer snapshots before applying the edited list.
                RimeRimeCapFitterBuildHelpers.ClearEditPreview(Builder, false);
                serializedObject.ApplyModifiedProperties();

                bool removedDuplicates = RemoveDuplicateRenderers();
                AutoSetupFromRenderers(false);

                if (removedDuplicates)
                {
                    serializedObject.Update();
                }

                Builder.SyncMaskEntries();
                RimeRimeEditPreviewLifetime.QueueRestore();
                serializedObject.Update();
                SceneView.RepaintAll();
            }

            if (!Builder.targetRenderers.Any(r => r != null))
            {
                EditorGUILayout.HelpBox(
                    "補正したい髪の SkinnedMeshRenderer を追加してください。",
                    MessageType.Info);
            }
            else
            {
                EditorGUILayout.Space(6f);
                DrawMaskEntriesFoldout();
            }

            EndCard();
        }

        private void DrawMaskEntries()
        {
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("除外マスク", EditorStyles.boldLabel, GUILayout.Width(80f));
            EditorGUILayout.LabelField("黒く塗ると除外されます", _hintStyle);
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
                    ? "Element " + materialSlotProperty.intValue
                    : materialNameProperty.stringValue;

                Rect rowRect = EditorGUILayout.GetControlRect(false, 22f);
                float previewSize = 18f;
                float spacing = 8f;
                float rendererWidth = Mathf.Min(140f, rowRect.width * 0.34f);
                float materialWidth = Mathf.Min(170f, rowRect.width * 0.38f);
                float previewWidth = previewSize;

                Rect rendererRect = new Rect(rowRect.x, rowRect.y + 1f, rendererWidth, EditorGUIUtility.singleLineHeight);
                Rect materialRect = new Rect(rendererRect.xMax + spacing, rowRect.y + 1f, materialWidth, EditorGUIUtility.singleLineHeight);
                Rect previewRect = new Rect(rowRect.xMax - previewWidth, rowRect.y + 2f, previewWidth, previewWidth);

                EditorGUI.LabelField(rendererRect, rendererName);
                EditorGUI.LabelField(materialRect, materialName);
                DrawMaskPreviewField(previewRect, maskProperty, MaskPickerControlBase + i);
            }
        }

        private void DrawMaskEntriesFoldout()
        {
            bool expanded = SessionState.GetBool(MaskFoldoutKey, false);
            expanded = EditorGUILayout.Foldout(expanded, "除外マスク", true);
            SessionState.SetBool(MaskFoldoutKey, expanded);

            if (!expanded)
            {
                return;
            }

            EditorGUILayout.LabelField("黒く塗ると除外されます", _hintStyle);
            EditorGUILayout.Space(4f);
            DrawMaskEntries();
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
        private void DrawSizeCard()
        {
            BeginCard("2. サイズ調整");

            if (!Builder.editSizeInScene)
            {
                if (GUILayout.Button("サイズ調整", GUILayout.Height(28f)))
                {
                    serializedObject.ApplyModifiedProperties();
                    Builder.editSizeInScene = true;
                    SceneView.RepaintAll();
                }
            }
            else
            {
                if (GUILayout.Button("サイズ調整を終了", GUILayout.Height(28f)))
                {
                    Builder.editSizeInScene = false;
                    Tools.hidden = false;
                    SceneView.RepaintAll();
                }
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.Slider(_radius, 0.0005f, 0.2f, new GUIContent("半径"));
            EditorGUILayout.Slider(_height, 0.0005f, 0.3f, new GUIContent("高さ"));
            EditorGUILayout.PropertyField(_cylinderEuler, new GUIContent("帽子に対する向き"));
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                EditorUtility.SetDirty(Builder);
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                SceneView.RepaintAll();
            }

            EditorGUILayout.LabelField(
                "Scene 上では半透明の円柱を動かして、位置、向き、サイズを直接調整できます。",
                _hintStyle);
            EditorGUILayout.HelpBox("円柱の天面より上は変形しません。底面付近では半径の外側を内側へ寄せます。底面より下は詳細カーブで調整します。半径・高さはワールド単位です。", MessageType.Info);
            if (GUILayout.Button("円柱を帽子の位置に合わせ直す"))
            {
                serializedObject.ApplyModifiedProperties();
                Undo.RecordObject(Builder, "Reset fit cylinder placement");
                Builder.ApplyAutoCylinderPlacement();
                serializedObject.Update();
                if (Builder.editPreviewEnabled) RefreshEditPreview();
                SceneView.RepaintAll();
            }

            EditorGUILayout.Space(8f);
            DrawCurveSettings();

            EndCard();
        }

        private void DrawEditPreviewControls()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("外部アニメーション作成", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(_cardStyle))
            {
                var toggleRect = EditorGUILayout.GetControlRect();
                var toggleLabel = new GUIContent("編集用BlendShapeを有効にする");
                EditorGUI.BeginProperty(toggleRect, toggleLabel, _editPreviewEnabled);
                EditorGUI.BeginChangeCheck();
                bool enabled = EditorGUI.ToggleLeft(toggleRect, toggleLabel, _editPreviewEnabled.boolValue);
                bool changed = EditorGUI.EndChangeCheck();
                if (changed) _editPreviewEnabled.boolValue = enabled;
                EditorGUI.EndProperty();
                if (changed)
                {
                    RefreshEditPreview();
                }

                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField(
                    "外部ツールでアニメーションを作るときに使います。通常のサイズ調整ではオフにしてください。",
                    EditorStyles.wordWrappedLabel);
                if (_editPreviewEnabled.boolValue)
                {
                    EditorGUILayout.Space(4f);
                    EditorGUILayout.HelpBox(
                        "通常プレビューは停止中です。\n髪のInspectorで、下のBlendShapeのWeightを100にすると変形を確認できます。",
                        MessageType.Info);
                }

                EditorGUILayout.Space(10f);
                DrawCopyableReference("編集用BlendShape名", _blendShapeName.stringValue);
                EditorGUILayout.Space(8f);
                DrawCopyableReference("内部パラメーター名", _parameterName.stringValue);
                EditorGUILayout.LabelField("外部ツールから参照する場合に使います。", _hintStyle);
            }
        }

        private static void DrawCopyableReference(string label, string value)
        {
            EditorGUILayout.LabelField(label, EditorStyles.boldLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.SelectableLabel(value, EditorStyles.textField,
                    GUILayout.Height(EditorGUIUtility.singleLineHeight));
                using (new EditorGUI.DisabledScope(string.IsNullOrEmpty(value)))
                {
                    if (GUILayout.Button(new GUIContent("コピー", label + "をコピー"),
                        GUILayout.Width(60f), GUILayout.Height(EditorGUIUtility.singleLineHeight)))
                    {
                        EditorGUIUtility.systemCopyBuffer = value;
                    }
                }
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

            EditorGUILayout.LabelField("帽子の表示・切り替え方法", EditorStyles.boldLabel);
            var mode = Builder.EffectiveMenuMode;
            EditorGUI.BeginChangeCheck();
            int selected;
            using (new EditorGUI.DisabledScope(Builder.generatedToggleObject != null))
            {
                selected = GUILayout.Toolbar((int)mode - 1, new[]
                {
                    "デフォルトで表示",
                    "MAでメニュー作成",
                    "自分でメニューを組む"
                }, GUILayout.Height(26f));
            }
            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.FindProperty(nameof(RimeRimeCapFitter.menuMode)).intValue = selected + 1;
                // Leaving manual authoring must also restore the ordinary fitting preview.
                if (selected != (int)CapFitterMenuMode.Custom - 1)
                    _editPreviewEnabled.boolValue = false;
                RefreshEditPreview();
                mode = Builder.EffectiveMenuMode;
            }

            EditorGUILayout.Space(8f);
            if (mode == CapFitterMenuMode.AlwaysOn)
            {
                EditorGUILayout.HelpBox("オンオフメニューを作らず、髪の補正を常に適用します。帽子はHierarchyで表示状態にしてください。", MessageType.Info);
            }
            else if (mode == CapFitterMenuMode.ModularAvatar)
            {
                EditorGUILayout.LabelField("帽子の表示と髪の補正を、MAメニューで一緒に切り替えます。", EditorStyles.wordWrappedLabel);
                DrawMaMenuSettings();
                DrawGenerateToggleButton();
                EditorGUILayout.LabelField("メニュー名・初期オンオフの変更は生成済みメニューにも反映されます。VRChatで保存済みのオンオフ状態は初期値より優先されます。", _hintStyle);
                // An old scene may already have authoring enabled alongside an MA menu.
                if (_editPreviewEnabled.boolValue) DrawEditPreviewControls();
            }
            else
            {
                EditorGUILayout.LabelField("帽子の表示と、髪のBlendShape（オフ：0／オン：100）を切り替えるアニメーションを自分で設定します。", EditorStyles.wordWrappedLabel);
                EditorGUI.BeginChangeCheck();
                bool defaultOn = EditorGUILayout.ToggleLeft("髪の補正を初期状態でオン", Builder.InitialFitWeight > 0f);
                if (EditorGUI.EndChangeCheck())
                {
                    _toggleDefaultOn.boolValue = defaultOn;
                    serializedObject.FindProperty(nameof(RimeRimeCapFitter.menuMode)).intValue = (int)CapFitterMenuMode.Custom;
                }
                EditorGUILayout.LabelField("帽子の初期表示とメニューの初期値も、使用するツール側で合わせてください。", _hintStyle);
                DrawEditPreviewControls();
            }

            EndCard();
        }

        private void DrawPhysBoneCard()
        {
            BeginCard("4. PhysBone（試験的）");

            SerializedProperty split = serializedObject.FindProperty(nameof(RimeRimeCapFitter.splitPhysBones));
            split.boolValue = EditorGUILayout.ToggleLeft("帽子の底面でPhysBoneを分割する", split.boolValue);
            EditorGUILayout.LabelField(
                "帽子をかぶっているときは、帽子の中の髪を固定し、底面より下の髪だけを揺らします。帽子を外しているときは、ツールを使っていないときと同じ揺れ方です。",
                _hintStyle);

            if (split.boolValue && Builder.EffectiveMenuMode == CapFitterMenuMode.Custom)
            {
                EditorGUILayout.HelpBox("「自分でメニューを組む」では分割しません。「デフォルトで表示」か「MAでメニュー作成」を選んでください。", MessageType.Warning);
            }

            if (split.boolValue)
            {
                EditorGUILayout.LabelField("揺れはビルド後（Play・アップロード）に反映されます。", _hintStyle);
            }

            EndCard();
        }

        private void DrawMaMenuSettings()
        {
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
                    CapFitterConfiguration.SyncGeneratedToggleSettings(Builder, true);
                    if (Builder.editPreviewEnabled && blendShapeNameChanged) RefreshEditPreview();
                }
            }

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
                    RimeRimeCapFitterBuildHelpers.CreateOrUpdateCapFitterToggle(Builder, true);
                    serializedObject.Update();
                    Repaint();
                }

                if (Builder.generatedToggleObject != null)
                {
                    EditorGUILayout.ObjectField("生成済み", Builder.generatedToggleObject, typeof(GameObject), true);
                    EditorGUILayout.HelpBox("別の方法を選ぶには、先に生成済みMAメニューを削除してください。", MessageType.Info);
                    if (GUILayout.Button("生成済みMAメニューを削除"))
                    {
                        serializedObject.ApplyModifiedProperties();
                        Undo.IncrementCurrentGroup();
                        int undoGroup = Undo.GetCurrentGroup();
                        Undo.SetCurrentGroupName("Delete CapFitter MA menu");
                        Undo.RecordObject(Builder, "Delete CapFitter MA menu");
                        Undo.DestroyObjectImmediate(Builder.generatedToggleObject);
                        Builder.generatedToggleObject = null;
                        Builder.createToggle = false;
                        Builder.menuMode = CapFitterMenuMode.ModularAvatar;
                        EditorUtility.SetDirty(Builder);
                        Undo.CollapseUndoOperations(undoGroup);
                        serializedObject.Update();
                        Repaint();
                    }
                }
                else
                {
                    EditorGUILayout.HelpBox("まだメニューがありません。上のボタンで生成してください。未生成のままではメニューで切り替えられず、髪の補正は常に適用されます。", MessageType.Warning);
                }

                EditorGUILayout.LabelField(
                    "Animator、MenuItem、ParameterをHierarchyに作成します。生成後は他のメニュー作成ツールと同じように編集できます。",
                    _hintStyle);
            }
        }
        private void DrawCurveSettings()
        {
            bool expanded = SessionState.GetBool(CurveFoldoutKey, false);
            expanded = EditorGUILayout.Foldout(expanded, "詳細カーブ", true);
            SessionState.SetBool(CurveFoldoutKey, expanded);

            if (!expanded)
            {
                return;
            }

            EditorGUI.BeginChangeCheck();
            EditorGUILayout.PropertyField(_blendShapeMode, new GUIContent("底面より下の挙動"));
            EditorGUILayout.Slider(_shrinkAmount, 0f, 1f, new GUIContent("底面より下の強さ"));
            AnimationCurve editedCurve = EditorGUILayout.CurveField(
                new GUIContent("底面より下カーブ"),
                _falloffCurve.animationCurveValue,
                CurveColor,
                CurveValueRange,
                GUILayout.Height(CurveEditorHeight));

            if (GUILayout.Button("カーブを初期化", GUILayout.Width(120f)))
            {
                _falloffCurve.animationCurveValue = SmoothCurve(AnimationCurve.EaseInOut(0f, 1f, 1f, 0f));
                editedCurve = _falloffCurve.animationCurveValue;
                GUI.changed = true;
            }

            if (EditorGUI.EndChangeCheck() || GUI.changed)
            {
                _falloffCurve.animationCurveValue = ClampCurveKeys(editedCurve);
                ApplyCurveChanges();
            }

            EditorGUILayout.LabelField(
                "円柱内は固定の補正で収めます。底面より下の頂点だけ、挙動・強さ・カーブで調整されます。",
                _hintStyle);
        }

        private void ApplyCurveChanges()
        {
            serializedObject.ApplyModifiedProperties();
            Undo.RecordObject(Builder, "Update Falloff Curve");
            Builder.EnsureCurveData();
            Builder.NotifyCurveChanged();
            EditorUtility.SetDirty(Builder);
            serializedObject.Update();
            if (Builder.editPreviewEnabled) RefreshEditPreview();
            SceneView.RepaintAll();
            Repaint();
        }

        private static AnimationCurve SmoothCurve(AnimationCurve source)
        {
            AnimationCurve curve = ClampCurveKeys(source);
            for (int i = 0; i < curve.length; i++)
            {
                curve.SmoothTangents(i, 0f);
            }

            return curve;
        }

        private static AnimationCurve ClampCurveKeys(AnimationCurve source)
        {
            if (source == null || source.length == 0)
            {
                return AnimationCurve.EaseInOut(0f, 1f, 1f, 0f);
            }

            Keyframe[] keys = source.keys;
            for (int i = 0; i < keys.Length; i++)
            {
                keys[i].time = Mathf.Clamp01(keys[i].time);
                keys[i].value = Mathf.Clamp01(keys[i].value);
            }

            return new AnimationCurve(keys)
            {
                preWrapMode = source.preWrapMode,
                postWrapMode = source.postWrapMode
            };
        }

        private bool RemoveDuplicateRenderers()
        {
            var seen = new HashSet<SkinnedMeshRenderer>();
            bool changed = false;
            List<SkinnedMeshRenderer> uniqueRenderers = new List<SkinnedMeshRenderer>(Builder.targetRenderers.Count);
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

        private void AutoSetupFromRenderers(bool recenterCylinder)
        {
            Builder.SyncMaskEntries();
            Builder.originalMeshes = Builder.targetRenderers
                .Select(r => r != null ? r.sharedMesh : null)
                .ToList();

            if ((string.IsNullOrWhiteSpace(Builder.menuLabel) || Builder.menuLabel == "Hat"))
            {
                Builder.menuLabel = ResolveDefaultMenuLabel();
            }

            SkinnedMeshRenderer firstRenderer = Builder.targetRenderers.FirstOrDefault(r => r != null);
            if (recenterCylinder && firstRenderer != null)
            {
                Undo.RecordObject(Builder, "Auto Place Fit Cylinder");
                Builder.ApplyAutoCylinderPlacement();
            }

            SyncNamesFromMenuLabel();
            EditorUtility.SetDirty(Builder);
        }

        private void EnsureDefaultNames()
        {
            if ((string.IsNullOrWhiteSpace(_menuLabel.stringValue) || _menuLabel.stringValue == "Hat"))
            {
                _menuLabel.stringValue = ResolveDefaultMenuLabel();
            }

            SyncNamesFromMenuLabel();
        }

        private string ResolveDefaultMenuLabel()
            => string.IsNullOrWhiteSpace(Builder.gameObject.name) ? "rimerime capfitter" : Builder.gameObject.name;

        private void SyncNamesFromMenuLabel()
        {
            // Display labels are editable; animation bindings and parameter IDs remain stable.
            _menuLabel.stringValue = string.IsNullOrWhiteSpace(_menuLabel.stringValue)
                ? ResolveDefaultMenuLabel() : _menuLabel.stringValue.Trim();
        }
        private static void DrawSolidCylinder(float radius, float height)
        {
            const int segments = 24;
            float halfHeight = height * 0.5f;
            Vector3[] top = new Vector3[segments];
            Vector3[] bottom = new Vector3[segments];

            for (int i = 0; i < segments; i++)
            {
                float angle = i / (float)segments * Mathf.PI * 2f;
                float x = Mathf.Cos(angle) * radius;
                float z = Mathf.Sin(angle) * radius;
                top[i] = new Vector3(x, halfHeight, z);
                bottom[i] = new Vector3(x, -halfHeight, z);
            }

            Handles.color = FillColor;
            for (int i = 0; i < segments; i++)
            {
                int next = (i + 1) % segments;
                Handles.DrawAAConvexPolygon(bottom[i], bottom[next], top[next], top[i]);
            }

            Handles.DrawAAConvexPolygon(top);
            Handles.DrawAAConvexPolygon(bottom);

            Handles.color = OutlineColor;
            Handles.DrawWireDisc(Vector3.up * halfHeight, Vector3.up, radius);
            Handles.DrawWireDisc(Vector3.down * halfHeight, Vector3.up, radius);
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

    internal static class RimeRimeCapFitterMenuItems
    {
        [MenuItem("GameObject/rimerime/CapFitter", false, 10)]
        private static void AddCapFitterToSelection(MenuCommand menuCommand)
        {
            GameObject targetObject = Selection.activeGameObject;
            if (targetObject == null)
            {
                return;
            }

            if (targetObject.GetComponent<RimeRimeCapFitter>() == null)
            {
                RimeRimeCapFitter fitter = Undo.AddComponent<RimeRimeCapFitter>(targetObject);
                Undo.RecordObject(fitter, "Initialize rimerime capfitter");
                fitter.InitializeFromHierarchy();
                EditorUtility.SetDirty(fitter);
            }

            Selection.activeGameObject = targetObject;
        }

        [MenuItem("GameObject/rimerime/CapFitter", true)]
        private static bool ValidateAddCapFitterToSelection()
        {
            return Selection.activeGameObject != null;
        }
    }
}

#endif

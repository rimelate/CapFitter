using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using nadena.dev.ndmf.preview;
using nadena.dev.ndmf.preview.UI;
using UnityEditor;
using UnityEngine;

namespace RimeRime.CapFitter.Editor
{
    internal partial class RimeRimeCapFitterEditor
    {
        private List<SkinnedMeshRenderer> _searchCandidates;
        private readonly HashSet<SkinnedMeshRenderer> _selectedCandidates = new HashSet<SkinnedMeshRenderer>();
        private string _diagnosticText;
        private string _diagnosticReport;
        private Vector2 _diagnosticScroll;
        private bool _showDiagnosticReport;
        private MessageType _diagnosticType;

        private void DrawPreviewStatus()
        {
            if (!Builder.isActiveAndEnabled)
                EditorGUILayout.HelpBox("帽子またはCapFitterが無効のため、プレビューは停止しています。", MessageType.Warning);
            else if (Builder.editPreviewEnabled)
                EditorGUILayout.HelpBox("外部アニメーション作成モードです。通常プレビューは停止中です。髪のBlendShapeのWeightを操作してください。", MessageType.Info);
            else if (!NDMFPreviewPrefs.instance.EnablePreview || NDMFPreview.DisablePreviewDepth != 0 || PreviewSession.Current == null)
                EditorGUILayout.HelpBox("NDMFプレビューが停止しています。円柱を動かしてもScene上の髪には反映されません。Tools > NDM Framework > Enable Previews と個別設定を確認してください。", MessageType.Warning);
        }

        private void DrawCandidateSearch()
        {
            if (GUILayout.Button("髪メッシュの候補を検索", GUILayout.Height(24f)))
            {
                serializedObject.ApplyModifiedProperties();
                RimeRimeCapFitterBuildHelpers.ClearEditPreview(Builder, false);
                try
                {
                    _searchCandidates = Builder.FindTargetRendererCandidates();
                    _selectedCandidates.Clear();
                }
                finally { RimeRimeEditPreviewLifetime.QueueRestore(); }
            }
            if (_searchCandidates == null) return;
            EditorGUILayout.HelpBox("顔や体が候補に含まれることがあります。髪を確認して選んでください。既存の対象はそのまま残ります。非表示の髪も検索します。", MessageType.Info);
            if (_searchCandidates.Count == 0)
                EditorGUILayout.HelpBox("円柱の変形範囲に候補がありません。円柱の位置・高さを確認するか、対象メッシュを手動で追加してください。", MessageType.Warning);
            foreach (SkinnedMeshRenderer renderer in _searchCandidates.Where(r => r != null))
            {
                bool alreadyAdded = Builder.targetRenderers.Contains(renderer);
                using (new EditorGUILayout.HorizontalScope())
                {
                    using (new EditorGUI.DisabledScope(alreadyAdded))
                    {
                        bool selected = EditorGUILayout.Toggle(alreadyAdded || _selectedCandidates.Contains(renderer), GUILayout.Width(20));
                        if (selected && !alreadyAdded) _selectedCandidates.Add(renderer);
                        else _selectedCandidates.Remove(renderer);
                    }
                    EditorGUILayout.ObjectField(renderer, typeof(SkinnedMeshRenderer), true);
                    if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
                        GUILayout.Label("非表示", GUILayout.Width(42));
                }
            }
            using (new EditorGUI.DisabledScope(_selectedCandidates.Count == 0))
            {
                if (GUILayout.Button("選択した候補を対象に追加"))
                {
                    serializedObject.ApplyModifiedProperties();
                    RimeRimeCapFitterBuildHelpers.ClearEditPreview(Builder, false);
                    Undo.RecordObject(Builder, "Add hair candidates");
                    Builder.targetRenderers = Builder.targetRenderers.Concat(_selectedCandidates)
                        .Where(r => r != null).Distinct().ToList();
                    AutoSetupFromRenderers(false);
                    serializedObject.Update();
                    _searchCandidates = null;
                    _selectedCandidates.Clear();
                    RimeRimeEditPreviewLifetime.QueueRestore();
                }
            }
        }

        private void DrawDiagnostics()
        {
            const string foldoutKey = "RimeRime.CapFitter.DiagnosticsFoldout";
            EditorGUILayout.BeginVertical(_cardStyle);
            bool expanded = SessionState.GetBool(foldoutKey, false);
            expanded = EditorGUILayout.Foldout(expanded, "動かないときの確認", true, EditorStyles.foldout);
            SessionState.SetBool(foldoutKey, expanded);
            if (!expanded)
            {
                EndCard();
                return;
            }
            EditorGUILayout.Space(2f);
            EditorGUILayout.LabelField("対象メッシュ数", Builder.targetRenderers.Where(r => r != null).Distinct().Count().ToString());
            if (GUILayout.Button("現在の設定で変形する頂点数を確認・詳細ログを作成"))
            {
                serializedObject.ApplyModifiedProperties();
                var report = new StringBuilder();
                var summary = new StringBuilder();
                int total = 0;
                int targetCount = 0;
                bool failed = false;
                try
                {
                    report = CapFitterDiagnosticReport.Create(Builder);
                    RimeRimeCapFitterBuildHelpers.ClearEditPreview(Builder, false);
                    foreach (SkinnedMeshRenderer renderer in Builder.targetRenderers.Where(r => r != null).Distinct())
                    {
                        targetCount++;
                        Mesh result = null;
                        var diagnostics = new CapFitterMeshDiagnostics();
                        try
                        {
                            Texture2D[] masks = Builder.GetMasksForRenderer(renderer);
                            CapFitterDiagnosticReport.RendererInfo(report, renderer, masks);
                            if (renderer.sharedMesh == null)
                            {
                                summary.AppendLine(renderer.name + "：メッシュが未設定です。");
                                failed = true;
                                continue;
                            }
                            result = RimeRimeCapFitterBuildHelpers.BuildMesh(renderer, renderer.sharedMesh,
                                Builder.blendShapeName, Builder.CylinderWorldPosition, Builder.CylinderWorldEuler,
                                Builder.radius, Builder.height, Builder.shrinkAmount, Builder.blendShapeMode,
                                Builder.falloffCurve, masks, diagnostics: diagnostics);
                            int count = RimeRimeCapFitterBuildHelpers.CountChangedVertices(result, Builder.blendShapeName);
                            total += count;
                            string line = $"{renderer.name}：{count:N0} / {result.vertexCount:N0} 頂点" +
                                (!renderer.enabled || !renderer.gameObject.activeInHierarchy ? "（髪が非表示）" : "");
                            summary.AppendLine(line);
                            report.AppendLine(line);
                            if (diagnostics.InvalidDelta > 0 || diagnostics.InvalidPosition > 0) failed = true;
                        }
                        catch (Exception exception)
                        {
                            failed = true;
                            summary.AppendLine(renderer.name + "：診断中にエラー（詳細ログ参照）");
                            report.AppendLine(exception.ToString());
                        }
                        finally
                        {
                            diagnostics.AppendTo(report);
                            if (result != null) DestroyImmediate(result);
                        }
                    }
                    if (targetCount == 0) summary.AppendLine("対象に髪のSkinnedMeshRendererを追加してください。");
                    else if (failed) summary.AppendLine("診断エラーまたは不正なデータがあります。詳細ログを確認してください。");
                    else if (total == 0) summary.AppendLine("変形する頂点がありません。詳細ログに除外理由を記録しました。");
                    else summary.AppendLine("変形データは生成できます。見た目が変わらない場合はプレビュー設定・髪の表示状態・BlendShapeのWeightを確認してください。");
                    _diagnosticType = failed ? MessageType.Error : total > 0 ? MessageType.Info : MessageType.Warning;
                }
                catch (Exception exception)
                {
                    summary.AppendLine("診断を完了できませんでした：" + exception.Message);
                    report.AppendLine(exception.ToString());
                    _diagnosticType = MessageType.Error;
                }
                finally { RimeRimeEditPreviewLifetime.QueueRestore(); }
                _diagnosticText = summary.ToString();
                report.AppendLine("\n=== 結果 ===");
                report.Append(_diagnosticText);
                _diagnosticReport = report.ToString();
            }
            if (_diagnosticText != null)
            {
                EditorGUILayout.HelpBox("確認ボタンを押した時点の結果です。設定を変えたら再確認してください。\n" + _diagnosticText, _diagnosticType);
                EditorGUILayout.HelpBox("お問い合わせには「詳細ログをコピー」の全文、または保存したtxtをお送りください。オブジェクト名や設定を含みます。自動送信はしません。", MessageType.Info);
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("詳細ログをコピー")) EditorGUIUtility.systemCopyBuffer = _diagnosticReport;
                    if (GUILayout.Button("詳細ログをtxtで保存"))
                    {
                        string path = EditorUtility.SaveFilePanel("CapFitter 詳細ログを保存", "", "CapFitter-diagnostics-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), "txt");
                        if (!string.IsNullOrEmpty(path))
                        {
                            try { System.IO.File.WriteAllText(path, _diagnosticReport, new UTF8Encoding(false)); }
                            catch (Exception e) { EditorUtility.DisplayDialog("ログを保存できませんでした", e.Message, "閉じる"); }
                        }
                    }
                }
                _showDiagnosticReport = EditorGUILayout.Foldout(_showDiagnosticReport, "詳細ログを表示", true);
                if (_showDiagnosticReport)
                {
                    _diagnosticScroll = EditorGUILayout.BeginScrollView(_diagnosticScroll, GUILayout.Height(240));
                    EditorGUILayout.TextArea(_diagnosticReport, GUILayout.ExpandHeight(true));
                    EditorGUILayout.EndScrollView();
                }
            }
            EndCard();
        }
    }
}

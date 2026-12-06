using System;
using System.Collections.Generic;
using System.IO;
using Bpsim.Optimization.LevelOptimizer;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Bpsim.EditorTools.LevelOptimizer
{
	/// <summary>
	/// Super Level Optimizer 2-inspired Editor tool for BPSim:
	/// Tab 1: Profile-Guided Analyzer (Draw Calls, SetPass, Materials, Repeated Meshes, Recommendations)
	/// Tab 2: Optimizer (Presets, Spatial Chunking, Color-Only Material Merge, Texture Atlasing, Vertex Stripping, GPU Indirect Culling, Asset Baking)
	/// Tab 3: Non-Destructive Operation History & One-Click Rollback
	/// </summary>
	public sealed class BpsimLevelOptimizerWindow : EditorWindow
	{
		private enum Tab
		{
			Analyzer = 0,
			Optimize = 1,
			History = 2
		}

		private enum TargetMode
		{
			SelectedGameObject = 0,
			ActiveScene = 1
		}

		private static readonly List<LevelOptimizationHandle> s_history = new List<LevelOptimizationHandle>();

		private Tab m_tab = Tab.Analyzer;
		private TargetMode m_targetMode = TargetMode.SelectedGameObject;
		private GameObject m_customTarget;
		private LevelOptimizerSettings m_settings = LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.HighDensity2D);
		private LevelAnalysisReport m_lastReport;
		private Vector2 m_scroll;
		private string m_statusMessage = "就绪。请选择一个场景对象或切换到 Active Scene 后点击 Scan。";

		[MenuItem("Tools/Bpsim/Level Optimizer")]
		public static void ShowWindow()
		{
			var window = GetWindow<BpsimLevelOptimizerWindow>("Bpsim Level Optimizer");
			window.minSize = new Vector2(540f, 520f);
			window.Show();
		}

		private void OnGUI()
		{
			DrawHeader();
			DrawTargetBar();
			EditorGUILayout.Space(4f);

			m_tab = (Tab)GUILayout.Toolbar((int)m_tab, new[]
			{
				"1. Analyzer (PGO)",
				"2. Optimize & GPU Batch",
				$"3. History ({s_history.Count})"
			}, GUILayout.Height(26f));

			EditorGUILayout.Space(6f);
			m_scroll = EditorGUILayout.BeginScrollView(m_scroll);
			switch (m_tab)
			{
				case Tab.Analyzer:
					DrawAnalyzerTab();
					break;
				case Tab.Optimize:
					DrawOptimizeTab();
					break;
				case Tab.History:
					DrawHistoryTab();
					break;
			}
			EditorGUILayout.EndScrollView();

			EditorGUILayout.Space(4f);
			EditorGUILayout.HelpBox(m_statusMessage, MessageType.Info);
		}

		private void DrawHeader()
		{
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			GUILayout.Label("Bpsim Level Optimizer", EditorStyles.boldLabel);
			GUILayout.Label("自研关卡/场景合批与 GPU 实例化优化套件（支持空间分块合并、顶点色材质折叠、纹理合图、属性瘦身与非破坏式回滚）", EditorStyles.wordWrappedMiniLabel);
			EditorGUILayout.EndVertical();
		}

		private void DrawTargetBar()
		{
			EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);
			m_targetMode = (TargetMode)EditorGUILayout.EnumPopup("目标范围", m_targetMode, GUILayout.Width(280f));
			if (m_targetMode == TargetMode.SelectedGameObject)
			{
				GameObject candidate = m_customTarget != null ? m_customTarget : Selection.activeGameObject;
				m_customTarget = (GameObject)EditorGUILayout.ObjectField(candidate, typeof(GameObject), true);
			}
			else
			{
				Scene scene = SceneManager.GetActiveScene();
				EditorGUILayout.LabelField(scene.IsValid() ? $"Scene: {scene.name}" : "No Active Scene");
			}
			EditorGUILayout.EndHorizontal();
		}

		private void DrawAnalyzerTab()
		{
			EditorGUILayout.BeginHorizontal();
			if (GUILayout.Button("Scan Target (分析场景瓶颈)", GUILayout.Height(28f)))
			{
				RunAnalysis();
			}
			if (m_lastReport != null && GUILayout.Button("Apply Recommended Preset", GUILayout.Height(28f), GUILayout.Width(200f)))
			{
				m_settings = LevelOptimizerSettings.CreatePreset(m_lastReport.RecommendedPreset);
				m_tab = Tab.Optimize;
				m_statusMessage = $"已根据分析结果切换为推荐预设：{m_lastReport.RecommendedPreset}";
			}
			EditorGUILayout.EndHorizontal();

			if (m_lastReport == null)
			{
				EditorGUILayout.HelpBox("点击 'Scan Target' 扫描当前目标的 Draw Calls、SetPass Calls、材质碎片、可合图纹理及重复网格分布。", MessageType.None);
				return;
			}

			EditorGUILayout.Space(6f);
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			GUILayout.Label($"分析对象：{m_lastReport.TargetName}", EditorStyles.boldLabel);
			DrawMetricRow("总 GameObject 数", m_lastReport.TotalGameObjects.ToString("N0"), "静态 MeshRenderer", m_lastReport.ActiveMeshRenderers.ToString("N0"));
			DrawMetricRow("估算 Draw Calls", m_lastReport.EstimatedDrawCalls.ToString("N0"), "估算 SetPass Calls", m_lastReport.EstimatedSetPassCalls.ToString("N0"));
			DrawMetricRow("优化后预估 Draw Calls", m_lastReport.EstimatedDrawCallsAfterOptimize.ToString("N0"), "独立材质 / 独立网格", $"{m_lastReport.UniqueMaterialCount} / {m_lastReport.UniqueMeshCount}");
			DrawMetricRow("总顶点数 / 三角面", $"{m_lastReport.TotalVertices:N0} / {m_lastReport.TotalTriangles:N0}", "网格内存估算", $"{m_lastReport.EstimatedMeshMemoryBytes / (1024f * 1024f):F2} MB");
			DrawMetricRow("仅 _Color 差异材质", m_lastReport.ColorOnlyMergeableMaterials.ToString("N0"), "未开 Instancing 材质", m_lastReport.NonInstancedMaterialCount.ToString("N0"));
			DrawMetricRow("GPU Indirect 批次", $"{m_lastReport.IndirectBatchRenderers} ({m_lastReport.IndirectTotalInstances} inst)", "可合图纹理候选", m_lastReport.AtlasableTextureCount.ToString("N0"));
			EditorGUILayout.EndVertical();

			EditorGUILayout.Space(4f);
			GUILayout.Label("瓶颈诊断与建议 (PGO)", EditorStyles.boldLabel);
			for (int i = 0; i < m_lastReport.Findings.Count; i++)
			{
				EditorGUILayout.HelpBox(m_lastReport.Findings[i], MessageType.None);
			}

			if (m_lastReport.MaterialGroups.Count > 0)
			{
				EditorGUILayout.Space(4f);
				GUILayout.Label($"Top 材质分组（前 {Mathf.Min(10, m_lastReport.MaterialGroups.Count)} 项）", EditorStyles.boldLabel);
				for (int i = 0; i < Mathf.Min(10, m_lastReport.MaterialGroups.Count); i++)
				{
					var mg = m_lastReport.MaterialGroups[i];
					EditorGUILayout.LabelField(
						$"{mg.MaterialName}  [{mg.ShaderName}]",
						$"Renderers={mg.RendererCount}  Verts={mg.VertexCount:N0}  Inst={mg.InstancingEnabled}");
				}
			}

			if (m_lastReport.RepeatedMeshes.Count > 0)
			{
				EditorGUILayout.Space(4f);
				GUILayout.Label($"高重复网格候选（前 {Mathf.Min(8, m_lastReport.RepeatedMeshes.Count)} 项）", EditorStyles.boldLabel);
				for (int i = 0; i < Mathf.Min(8, m_lastReport.RepeatedMeshes.Count); i++)
				{
					var rm = m_lastReport.RepeatedMeshes[i];
					EditorGUILayout.LabelField(
						$"{rm.MeshName} ({rm.MaterialName})",
						$"Instances={rm.InstanceCount}  Verts/Inst={rm.VerticesPerInstance}");
				}
			}
		}

		private void DrawOptimizeTab()
		{
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			GUILayout.Label("平台预设 (Presets)", EditorStyles.boldLabel);
			EditorGUILayout.BeginHorizontal();
			if (GUILayout.Button("Mobile / Android"))
			{
				m_settings = LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.MobileAndroid);
			}
			if (GUILayout.Button("Balanced PC"))
			{
				m_settings = LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.BalancedPC);
			}
			if (GUILayout.Button("High-Density 2D"))
			{
				m_settings = LevelOptimizerSettings.CreatePreset(LevelOptimizerPreset.HighDensity2D);
			}
			EditorGUILayout.EndHorizontal();
			EditorGUILayout.EndVertical();

			EditorGUILayout.Space(4f);
			EditorGUILayout.BeginVertical(EditorStyles.helpBox);
			GUILayout.Label("核心优化选项", EditorStyles.boldLabel);
			m_settings.CombineStaticMeshes = EditorGUILayout.Toggle("静态网格合并 (Combine Static Meshes)", m_settings.CombineStaticMeshes);
			m_settings.EnableSpatialChunking = EditorGUILayout.Toggle("空间分块 (保持视锥剔除)", m_settings.EnableSpatialChunking);
			if (m_settings.EnableSpatialChunking)
			{
				m_settings.ChunkSize = EditorGUILayout.Slider("分块尺寸 (世界单位)", m_settings.ChunkSize, 16f, 256f);
			}
			m_settings.MaxVerticesPerMesh = EditorGUILayout.IntSlider("单块最大顶点数 (16-bit 上限 65535)", m_settings.MaxVerticesPerMesh, 4096, 65000);
			m_settings.MergeColorOnlyMaterials = EditorGUILayout.Toggle("顶点色材质折叠 (合并同纹理不同 _Color)", m_settings.MergeColorOnlyMaterials);
			m_settings.EnableTextureAtlasing = EditorGUILayout.Toggle("自动纹理合图 (仅非平铺 UV [0,1])", m_settings.EnableTextureAtlasing);
			if (m_settings.EnableTextureAtlasing)
			{
				m_settings.MaxAtlasSize = EditorGUILayout.IntPopup("最大图集尺寸", m_settings.MaxAtlasSize, new[] { "1024", "2048", "4096" }, new[] { 1024, 2048, 4096 });
				m_settings.AtlasPadding = EditorGUILayout.IntSlider("图集边距 (px)", m_settings.AtlasPadding, 0, 8);
			}
			m_settings.StripUnusedVertexAttributes = EditorGUILayout.Toggle("轻量化顶点布局 (Unlit 去法线/用 Color32)", m_settings.StripUnusedVertexAttributes);
			m_settings.EnableGpuInstancing = EditorGUILayout.Toggle("自动开启材质 GPU Instancing", m_settings.EnableGpuInstancing);
			m_settings.EnableGpuIndirectBatching = EditorGUILayout.Toggle("高重复道具走 GPU Indirect 视锥剔除", m_settings.EnableGpuIndirectBatching);
			if (m_settings.EnableGpuIndirectBatching)
			{
				m_settings.MinIndirectInstances = EditorGUILayout.IntSlider("触发 Indirect 最小实例数", m_settings.MinIndirectInstances, 4, 128);
			}
			m_settings.PreserveOriginals = EditorGUILayout.Toggle("非破坏模式 (保留原始对象支持回滚)", m_settings.PreserveOriginals);
			m_settings.IncludeInactive = EditorGUILayout.Toggle("包含未激活对象", m_settings.IncludeInactive);
			EditorGUILayout.EndVertical();

			EditorGUILayout.Space(6f);
			GUI.backgroundColor = new Color(0.55f, 0.9f, 0.6f);
			if (GUILayout.Button("Optimize Target Now (立即优化)", GUILayout.Height(34f)))
			{
				RunOptimize();
			}
			GUI.backgroundColor = Color.white;

			EditorGUILayout.Space(4f);
			if (s_history.Count > 0 && !s_history[s_history.Count - 1].Reverted)
			{
				if (GUILayout.Button("Export Latest Combined Meshes to Assets/Generated/LevelOptimizer", GUILayout.Height(24f)))
				{
					ExportLatestAssets(s_history[s_history.Count - 1]);
				}
			}
		}

		private void DrawHistoryTab()
		{
			if (s_history.Count == 0)
			{
				EditorGUILayout.HelpBox("尚无优化记录。在 Optimize 页执行优化后，这里会记录每次操作的前后数据并支持一键回滚。", MessageType.None);
				return;
			}

			if (GUILayout.Button("Revert All Active Optimizations (全部回滚)", GUILayout.Height(26f)))
			{
				for (int i = s_history.Count - 1; i >= 0; i--)
				{
					s_history[i].Revert();
				}
				m_statusMessage = "已回滚全部优化记录。";
			}

			EditorGUILayout.Space(4f);
			for (int i = s_history.Count - 1; i >= 0; i--)
			{
				LevelOptimizationHandle h = s_history[i];
				EditorGUILayout.BeginVertical(EditorStyles.helpBox);
				EditorGUILayout.BeginHorizontal();
				string state = h.Reverted ? "[已回滚]" : "[生效中]";
				GUILayout.Label($"{state} {h.TargetName}  ({h.Timestamp:HH:mm:ss}, {h.ElapsedMs:F1} ms)", EditorStyles.boldLabel);
				GUI.enabled = !h.Reverted;
				if (GUILayout.Button("Revert", GUILayout.Width(72f)))
				{
					h.Revert();
					m_statusMessage = $"已回滚 '{h.TargetName}'。";
				}
				GUI.enabled = true;
				EditorGUILayout.EndHorizontal();

				int dcBefore = h.BeforeReport != null ? h.BeforeReport.EstimatedDrawCalls : 0;
				int dcAfter = h.AfterReport != null ? h.AfterReport.EstimatedDrawCalls : 0;
				int spBefore = h.BeforeReport != null ? h.BeforeReport.EstimatedSetPassCalls : 0;
				int spAfter = h.AfterReport != null ? h.AfterReport.EstimatedSetPassCalls : 0;
				float dcPct = dcBefore > 0 ? (1f - (float)dcAfter / dcBefore) * 100f : 0f;

				EditorGUILayout.LabelField(
					$"Draw Calls: {dcBefore} -> {dcAfter} (-{dcPct:F1}%)   SetPass: {spBefore} -> {spAfter}");
				EditorGUILayout.LabelField(
					$"合并源渲染器: {h.CombinedSourceRendererCount} -> {h.CombinedChunkCount} 块   图集: {h.AtlasCount}   Indirect 批次: {h.IndirectBatchCount} ({h.IndirectInstanceCount} inst)");
				EditorGUILayout.EndVertical();
			}
		}

		private void RunAnalysis()
		{
			if (m_targetMode == TargetMode.ActiveScene)
			{
				m_lastReport = LevelSceneAnalyzer.AnalyzeActiveScene(m_settings.IncludeInactive);
			}
			else
			{
				GameObject target = m_customTarget != null ? m_customTarget : Selection.activeGameObject;
				if (target == null)
				{
					m_statusMessage = "请先在 Hierarchy 中选择一个 GameObject，或切换到 Active Scene 模式。";
					return;
				}
				m_customTarget = target;
				m_lastReport = LevelSceneAnalyzer.Analyze(target, m_settings.IncludeInactive);
			}
			m_statusMessage = m_lastReport.ToSummaryString();
		}

		private void RunOptimize()
		{
			var settingsCopy = m_settings.Clone();
			if (!Application.isPlaying)
			{
				settingsCopy.MarkMeshesNoLongerReadable = false;
			}

			if (m_targetMode == TargetMode.ActiveScene)
			{
				Scene scene = SceneManager.GetActiveScene();
				if (!scene.IsValid())
				{
					m_statusMessage = "没有有效的活动场景。";
					return;
				}
				GameObject[] roots = scene.GetRootGameObjects();
				int optimizedRoots = 0;
				for (int i = 0; i < roots.Length; i++)
				{
					if (roots[i] == null || (!settingsCopy.IncludeInactive && !roots[i].activeInHierarchy)) continue;
					LevelOptimizationHandle handle = LevelMeshCombiner.Optimize(roots[i], settingsCopy);
					if (handle.CombinedChunkCount > 0 || handle.IndirectBatchCount > 0)
					{
						s_history.Add(handle);
						optimizedRoots++;
					}
				}
				m_lastReport = LevelSceneAnalyzer.AnalyzeActiveScene(settingsCopy.IncludeInactive);
				m_statusMessage = $"场景 '{scene.name}' 优化完成：共优化 {optimizedRoots} 个根对象，当前 {m_lastReport.ToSummaryString()}";
			}
			else
			{
				GameObject target = m_customTarget != null ? m_customTarget : Selection.activeGameObject;
				if (target == null)
				{
					m_statusMessage = "请先选择一个目标 GameObject。";
					return;
				}
				m_customTarget = target;
				LevelOptimizationHandle handle = LevelMeshCombiner.Optimize(target, settingsCopy);
				s_history.Add(handle);
				m_lastReport = handle.AfterReport;
				m_statusMessage = $"优化完成 ({handle.ElapsedMs:F1} ms): Draw Calls {handle.BeforeReport.EstimatedDrawCalls} -> {handle.AfterReport.EstimatedDrawCalls}, "
					+ $"SetPass {handle.BeforeReport.EstimatedSetPassCalls} -> {handle.AfterReport.EstimatedSetPassCalls}, Chunks={handle.CombinedChunkCount}, Atlases={handle.AtlasCount}";
			}
			m_tab = Tab.History;
		}

		private void ExportLatestAssets(LevelOptimizationHandle handle)
		{
			const string outDir = "Assets/Generated/LevelOptimizer";
			Directory.CreateDirectory(outDir);
			int saved = 0;
			for (int i = 0; i < handle.GeneratedMeshes.Count; i++)
			{
				Mesh mesh = handle.GeneratedMeshes[i];
				if (mesh == null) continue;
				string safeName = SanitizeFileName(mesh.name);
				string path = AssetDatabase.GenerateUniqueAssetPath($"{outDir}/{safeName}.asset");
				AssetDatabase.CreateAsset(UnityEngine.Object.Instantiate(mesh), path);
				saved++;
			}
			AssetDatabase.SaveAssets();
			AssetDatabase.Refresh();
			m_statusMessage = $"已导出 {saved} 个合并网格资产到 {outDir}。";
		}

		private static string SanitizeFileName(string name)
		{
			if (string.IsNullOrEmpty(name)) return "CombinedMesh";
			char[] invalid = Path.GetInvalidFileNameChars();
			for (int i = 0; i < invalid.Length; i++)
			{
				name = name.Replace(invalid[i], '_');
			}
			return name;
		}

		private static void DrawMetricRow(string labelA, string valueA, string labelB, string valueB)
		{
			EditorGUILayout.BeginHorizontal();
			EditorGUILayout.LabelField(labelA, valueA, GUILayout.MinWidth(220f));
			EditorGUILayout.LabelField(labelB, valueB, GUILayout.MinWidth(220f));
			EditorGUILayout.EndHorizontal();
		}
	}
}

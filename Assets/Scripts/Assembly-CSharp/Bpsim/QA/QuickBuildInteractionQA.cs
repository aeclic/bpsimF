#if UNITY_EDITOR
using System.Collections;
using System.IO;
using System.Reflection;
using System.Text;
using Bpsim.Parts;
using Bpsim.UI;
using Unity.Entities;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace Bpsim.QA
{
	/// <summary>
	/// quickbuild 三项建造交互（点按旋转 / 长按拖动 / 落位自动对齐）的 Play 模式验收探针。
	///
	///   invoke_static type=Bpsim.QA.QuickBuildInteractionQA method=Run    args=[]
	///   invoke_static type=Bpsim.QA.QuickBuildInteractionQA method=Status args=[]
	///
	/// 覆盖五层：
	/// 1. <see cref="PartAutoAlign" /> 的策略表与朝向求解（纯函数，含八向件）；
	/// 2. <see cref="PartCreationRequest.AutoAlign" /> 的默认值、<c>WithAutoAlign</c> 与链式保持；
	/// 3. <see cref="PartSceneUnmanaged.PlacePartAt" /> 的落位自动对齐（Rotate 与 FlipVertically）；
	/// 4. <see cref="PartSceneUnmanaged.TryStepPartRotation" /> 的点按旋转（普通件前进一格、可翻转件镜像）；
	/// 5. 拖动落位（<see cref="PartSceneUnmanaged.TryMovePartContent" />）后重新对齐。
	///
	/// 断言写的是「端子现在指向邻居」这个不变式（即
	/// <see cref="Bpsim.Parts.Simulation.PartSimulator.CanConnectTo" /> 的 target 侧条件），
	/// 而不是求解器自己的中间结果，所以换了搜索顺序也不会自证通过。
	/// 报告写到 &lt;project&gt;/Logs/bpsim-quickbuildqa.log。
	/// </summary>
	public sealed class QuickBuildInteractionQA : MonoBehaviour
	{
		private static QuickBuildInteractionQA s_instance;

		private static readonly StringBuilder s_report = new StringBuilder();

		private static string s_status = "idle";

		private static int s_passed;

		private static int s_failed;

		public static string Run()
		{
			QuickBuildInteractionQA runner = Ensure();
			s_report.Length = 0;
			s_passed = 0;
			s_failed = 0;
			s_status = "running";
			runner.StartCoroutine(runner.RunChecks());
			return "started";
		}

		public static string Status()
		{
			return s_status + " | pass=" + s_passed + " fail=" + s_failed + "\n" + s_report;
		}

		private static QuickBuildInteractionQA Ensure()
		{
			if (s_instance != null)
			{
				return s_instance;
			}
			GameObject gameObject = new GameObject("[QuickBuildInteractionQA]");
			gameObject.hideFlags = HideFlags.DontSave;
			Object.DontDestroyOnLoad(gameObject);
			s_instance = gameObject.AddComponent<QuickBuildInteractionQA>();
			return s_instance;
		}

		private static void Check(string name, bool ok, string detail = "")
		{
			if (ok)
			{
				s_passed++;
			}
			else
			{
				s_failed++;
			}
			s_report.Append(ok ? "PASS " : "FAIL ").Append(name);
			if (!string.IsNullOrEmpty(detail))
			{
				s_report.Append(" | ").Append(detail);
			}
			s_report.Append('\n');
		}

		private IEnumerator RunChecks()
		{
			for (int i = 0; i < 600 && PartManager.Instance == null; i++)
			{
				yield return null;
			}
			PartManager manager = PartManager.Instance;
			if (manager == null)
			{
				Check("PartManager", false, "未就绪");
				Finish();
				yield break;
			}
			Check("PartManager", true);

			CheckAutoAlignTable();
			CheckSolver();
			CheckRequestFlags(manager);
			CheckPressDecision();

			manager.LoadEmptyScene("QuickBuildInteractionQA");
			yield return null;
			yield return null;
			PartScene scene = manager.HasActiveScene() ? manager.ActiveScene : null;
			Check("active scene", scene != null);
			if (scene == null)
			{
				Finish();
				yield break;
			}

			yield return CheckAutoAlignRotate(scene, manager);
			yield return CheckAutoAlignFlip(scene, manager);
			yield return CheckStepRotation(scene, manager);
			yield return CheckDragAndRealign(scene, manager);
			yield return CheckStackedDrag(scene, manager);
			yield return ClearScene(scene);
			CheckGridPointerInteractions(scene, manager);
			yield return CheckPaletteToolSwitch();
			CheckPaletteSelectionState();
			yield return CheckPaletteDragFeedback(scene);

			Finish();
		}

		// ---------------------------------------------------------------- 纯函数

		private static void CheckAutoAlignTable()
		{
			Check("mode wings flip", PartAutoAlign.GetMode(new PartTypeInfo(PartType.Wings, 0)) == PartAutoAlignMode.FlipVertically);
			Check("mode metal tail flip", PartAutoAlign.GetMode(new PartTypeInfo(PartType.MetalTail, 0)) == PartAutoAlignMode.FlipVertically);
			Check("mode bellows rotate", PartAutoAlign.GetMode(new PartTypeInfo(PartType.Bellows, 0)) == PartAutoAlignMode.Rotate);
			Check("mode cart wheel rotate", PartAutoAlign.GetMode(new PartTypeInfo(PartType.CartWheel, 0)) == PartAutoAlignMode.Rotate);
			Check("mode metal frame none", PartAutoAlign.GetMode(new PartTypeInfo(PartType.MetalFrame, 0)) == PartAutoAlignMode.None);
			Check("mode pig none", PartAutoAlign.GetMode(new PartTypeInfo(PartType.Pig, 0)) == PartAutoAlignMode.None);
			Check("chassis", PartAutoAlign.IsChassis(new PartTypeInfo(PartType.MetalFrame, 0)) && PartAutoAlign.IsChassis(new PartTypeInfo(PartType.WoodenFrame, 0)) && !PartAutoAlign.IsChassis(new PartTypeInfo(PartType.Wings, 0)));
		}

		private static void CheckSolver()
		{
			Check("solver none terminals", !PartAutoAlign.TrySolveRotation(BitDirection.None, 0, BitDirection.Left, false, out int noneTerminals));
			Check("solver none target", !PartAutoAlign.TrySolveRotation(BitDirection.Right, 0, BitDirection.None, false, out int noneTarget));
			Check("solver any stays", PartAutoAlign.TrySolveRotation(BitDirection.Any, 2, BitDirection.Left, false, out int anyRotation) && anyRotation == 2, "r=" + anyRotation);
			Check("solver rotates toward target", PartAutoAlign.TrySolveRotation(BitDirection.Right, 0, BitDirection.Left, false, out int leftRotation) && leftRotation == 2, "r=" + leftRotation);
			Check("solver keeps matching", PartAutoAlign.TrySolveRotation(BitDirection.Right, 2, BitDirection.Left, false, out int keepRotation) && keepRotation == 2, "r=" + keepRotation);
			Check("solver prefers nearest step", PartAutoAlign.TrySolveRotation(BitDirection.Right | BitDirection.Up, 0, BitDirection.Up, false, out int nearestRotation) && nearestRotation == 0, "r=" + nearestRotation);
			Check("solver eight way", PartAutoAlign.TrySolveRotation(BitDirection.Right, 0, BitDirection.Left, true, out int eightRotation) && eightRotation == 2, "r=" + eightRotation);
			Check("solver normalizes negative", PartAutoAlign.TrySolveRotation(BitDirection.Right, -2, BitDirection.Left, false, out int normalizedRotation) && normalizedRotation == 2, "r=" + normalizedRotation);
		}

		private static void CheckRequestFlags(PartManager manager)
		{
			PartTypeInfo info = new PartTypeInfo(PartType.MetalFrame, 0);
			Entity prefab = manager.EntitySpawner.FindPrefab(info);
			PartCreationRequest plain = new PartCreationRequest(prefab, 1, info, 0, 0, 0, false);
			Check("request autoalign defaults off", !plain.AutoAlign);
			Check("request with autoalign", plain.WithAutoAlign(true).AutoAlign);
			PartCreationRequest chained = plain.WithAutoAlign(true).WithPosition(2, 3).WithRotation(1, true).WithLayer(2);
			Check("request keeps autoalign through chain", chained.AutoAlign && chained.CoordX == 2 && chained.CoordY == 3 && chained.Rotation == 1 && chained.Flipped && chained.Layer == 2);
			PartCreationRequest schematic = new PartCreationRequest(prefab, 1, default(Schematics.Unit));
			Check("request schematic path never autoaligns", !schematic.AutoAlign);
		}

		/// <summary>
		/// quickbuild 里「按在已有部件上」之后这一下归谁：长按拖动搬走，还是把点击还给笔刷接着画。
		/// 这是三项交互里唯一一条纯策略，也是最容易改出手感问题的地方，所以逐分支断言。
		/// </summary>
		private static void CheckPressDecision()
		{
			Check("press | idle while still undecided", PartDrawer.DecidePartPress(false, false, false) == PartDrawer.PartPressAction.None);
			Check("press | idle even when paintable", PartDrawer.DecidePartPress(false, false, true) == PartDrawer.PartPressAction.None);
			Check("press | hold grabs unpaintable", PartDrawer.DecidePartPress(false, true, false) == PartDrawer.PartPressAction.Drag);
			Check("press | hold grabs paintable", PartDrawer.DecidePartPress(false, true, true) == PartDrawer.PartPressAction.Drag);
			Check("press | move on free cell grabs", PartDrawer.DecidePartPress(true, false, false) == PartDrawer.PartPressAction.Drag);
			Check("press | move on paintable cell paints", PartDrawer.DecidePartPress(true, false, true) == PartDrawer.PartPressAction.Paint);
			// 手柄（手里选着轮子）压在已有部件上：放不下，移动即搬运。
			Check("press | wheel brush on frame grabs", PartDrawer.DecidePartPress(true, false, BasePart.IsStructural(new PartTypeInfo(PartType.NormalWheel, 0))) == PartDrawer.PartPressAction.Drag);
			// 手里选着铁框压在同一格上：放得下，移动即接着画。
		}

		// ---------------------------------------------------------------- 场景内
		private IEnumerator CheckAutoAlignRotate(PartScene scene, PartManager manager)
		{
			yield return ClearScene(scene);
			PartTypeInfo frameInfo = new PartTypeInfo(PartType.MetalFrame, 0);
			Entity frame = Place(scene, manager, frameInfo, 0, 0, 0, false, false);
			Check("autoalign rotate | frame seed", frame != Entity.Null);
			if (frame == Entity.Null)
			{
				yield break;
			}

			PartTypeInfo? candidate = FindRotateCandidate(manager);
			Check("autoalign rotate | candidate part", candidate.HasValue, candidate.HasValue ? candidate.Value.PartType + "/" + candidate.Value.PartIndex : "none");
			if (!candidate.HasValue)
			{
				yield break;
			}
			PartTypeInfo info = candidate.Value;
			if (!manager.Factory.PartExtensionMap.TryGetValue(info, out PartExtensionData extension))
			{
				Check("autoalign rotate | extension data", false, info.PartType.ToString());
				yield break;
			}

			int startRotation = -1;
			for (int r = 0; r < 4; r++)
			{
				if ((extension.ConnectionDirection.Rotate(r) & BitDirection.Left) == 0)
				{
					startRotation = r;
					break;
				}
			}
			Check("autoalign rotate | start rotation", startRotation >= 0, "r=" + startRotation);
			if (startRotation < 0)
			{
				yield break;
			}

			// 关掉自动对齐：朝向必须原样保留（读档路径就靠这个不被改写）。
			Entity raw = Place(scene, manager, info, 1, 0, startRotation, false, false);
			EntityManager entityManager = manager.System.EntityManager;
			Check("autoalign rotate | placed without autoalign", raw != Entity.Null && entityManager.GetComponentData<PartTransform>(raw).Rotation == startRotation, "r=" + startRotation);
			yield return ClearScene(scene);

			// 重新摆一次，这次带自动对齐。
			frame = Place(scene, manager, frameInfo, 0, 0, 0, false, false);
			Entity aligned = Place(scene, manager, info, 1, 0, startRotation, false, true);
			Check("autoalign rotate | placed with autoalign", aligned != Entity.Null);
			if (aligned == Entity.Null)
			{
				yield break;
			}
			PartTransform alignedTransform = entityManager.GetComponentData<PartTransform>(aligned);
			Check("autoalign rotate | terminals face neighbour", (extension.ConnectionDirection.Rotate(alignedTransform.Rotation) & BitDirection.Left) != 0, "terminals=" + extension.ConnectionDirection + " " + startRotation + " -> " + alignedTransform.Rotation);

			// 已经对齐的部件再对齐一次不应产生变化（避免每帧抖动）。
			bool realigned = scene.Unmanaged.TryAutoAlignPart(aligned);
			PartTransform afterSecond = entityManager.GetComponentData<PartTransform>(aligned);
			Check("autoalign rotate | idempotent", !realigned && afterSecond.Rotation == alignedTransform.Rotation, "r=" + afterSecond.Rotation);

			// 没有邻居时保持原朝向。
			yield return ClearScene(scene);
			Entity lonely = Place(scene, manager, info, 8, 0, startRotation, false, true);
			Check("autoalign rotate | lonely part keeps rotation", lonely != Entity.Null && entityManager.GetComponentData<PartTransform>(lonely).Rotation == startRotation, "r=" + startRotation);
		}

		private IEnumerator CheckAutoAlignFlip(PartScene scene, PartManager manager)
		{
			yield return ClearScene(scene);
			PartTypeInfo wingInfo = new PartTypeInfo(PartType.Wings, 0);
			Entity wingPrefab = manager.EntitySpawner.FindPrefab(wingInfo);
			Check("autoalign flip | wings prefab", wingPrefab != Entity.Null);
			if (wingPrefab == Entity.Null)
			{
				yield break;
			}
			PartTypeInfo frameInfo = new PartTypeInfo(PartType.MetalFrame, 0);
			EntityManager entityManager = manager.System.EntityManager;

			// 右侧是机架 -> 不镜像（机翼在 x=1，机架必须放在它右边的 x=2）。
			Place(scene, manager, frameInfo, 2, 0, 0, false, false);
			Entity right = Place(scene, manager, wingInfo, 1, 0, 0, true, true);
			Check("autoalign flip | right chassis unflips", right != Entity.Null && !entityManager.GetComponentData<PartTransform>(right).Flipped, "flipped=" + (right != Entity.Null && entityManager.GetComponentData<PartTransform>(right).Flipped));

			// 左侧是机架 -> 镜像。
			yield return ClearScene(scene);
			Place(scene, manager, frameInfo, -1, 0, 0, false, false);
			Entity left = Place(scene, manager, wingInfo, 0, 0, 0, false, true);
			Check("autoalign flip | left chassis flips", left != Entity.Null && entityManager.GetComponentData<PartTransform>(left).Flipped);

			// 两侧都没有机架 -> 保持玩家选择。
			yield return ClearScene(scene);
			Entity alone = Place(scene, manager, wingInfo, 0, 0, 0, true, true);
			Check("autoalign flip | no chassis keeps flip", alone != Entity.Null && entityManager.GetComponentData<PartTransform>(alone).Flipped);
		}

		private IEnumerator CheckStepRotation(PartScene scene, PartManager manager)
		{
			yield return ClearScene(scene);
			EntityManager entityManager = manager.System.EntityManager;
			PartTypeInfo frameInfo = new PartTypeInfo(PartType.MetalFrame, 0);
			Entity frame = Place(scene, manager, frameInfo, 0, 0, 0, false, false);
			Check("step rotation | frame seed", frame != Entity.Null);
			if (frame == Entity.Null)
			{
				yield break;
			}
			int before = entityManager.GetComponentData<PartTransform>(frame).Rotation;
			bool stepped = scene.Unmanaged.TryStepPartRotation(frame);
			int after = entityManager.GetComponentData<PartTransform>(frame).Rotation;
			Check("step rotation | advances one step", stepped && after == before + 1, before + " -> " + after);

			PartTypeInfo wingInfo = new PartTypeInfo(PartType.Wings, 0);
			if (manager.EntitySpawner.FindPrefab(wingInfo) != Entity.Null)
			{
				Entity wing = Place(scene, manager, wingInfo, 3, 0, 0, false, false);
				PartTransform wingBefore = entityManager.GetComponentData<PartTransform>(wing);
				bool wingStepped = scene.Unmanaged.TryStepPartRotation(wing);
				PartTransform wingAfter = entityManager.GetComponentData<PartTransform>(wing);
				Check("step rotation | flippable part flips", wingStepped && wingAfter.Flipped == !wingBefore.Flipped && wingAfter.Rotation == wingBefore.Rotation, "flip=" + wingBefore.Flipped + " -> " + wingAfter.Flipped + " r=" + wingAfter.Rotation);
			}

			Check("step rotation | rejects null", !scene.Unmanaged.TryStepPartRotation(Entity.Null));
		}

		private IEnumerator CheckDragAndRealign(PartScene scene, PartManager manager)
		{
			yield return ClearScene(scene);
			PartTypeInfo frameInfo = new PartTypeInfo(PartType.MetalFrame, 0);
			Place(scene, manager, frameInfo, 0, 0, 0, false, false);
			PartTypeInfo? candidate = FindRotateCandidate(manager);
			Check("drag | candidate part", candidate.HasValue);
			if (!candidate.HasValue)
			{
				yield break;
			}
			PartTypeInfo info = candidate.Value;
			if (!manager.Factory.PartExtensionMap.TryGetValue(info, out PartExtensionData extension))
			{
				Check("drag | extension data", false, info.PartType.ToString());
				yield break;
			}
			int startRotation = -1;
			for (int r = 0; r < 4; r++)
			{
				if ((extension.ConnectionDirection.Rotate(r) & BitDirection.Left) == 0)
				{
					startRotation = r;
					break;
				}
			}
			if (startRotation < 0)
			{
				Check("drag | start rotation", false);
				yield break;
			}

			Entity part = Place(scene, manager, info, 5, 0, startRotation, false, false);
			Check("drag | part seed", part != Entity.Null);
			if (part == Entity.Null)
			{
				yield break;
			}
			EntityManager entityManager = manager.System.EntityManager;

			bool moved = scene.Unmanaged.TryMovePartContent(5, 0, 1, 0);
			bool found = scene.Unmanaged.FindPartAt(1, 0, out Entity movedPart) && movedPart == part;
			Check("drag | moves content and keeps entity", moved && found);
			Check("drag | grid updated", !scene.Unmanaged.FindPartGridAt(5, 0, out var sourceGrid) || !(sourceGrid.HasPart || sourceGrid.HasPartContainer), "source still occupied");
			PartTransform movedTransform = entityManager.GetComponentData<PartTransform>(part);
			Check("drag | move keeps rotation", movedTransform.X == 1 && movedTransform.Y == 0 && movedTransform.Rotation == startRotation, "(" + movedTransform.X + "," + movedTransform.Y + ") r=" + movedTransform.Rotation);

			bool realigned = scene.Unmanaged.TryAutoAlignPart(part);
			PartTransform realignedTransform = entityManager.GetComponentData<PartTransform>(part);
			Check("drag | realigns after drop", realigned && (extension.ConnectionDirection.Rotate(realignedTransform.Rotation) & BitDirection.Left) != 0, "terminals=" + extension.ConnectionDirection + " " + startRotation + " -> " + realignedTransform.Rotation);

			// 目标格被占用时拒绝移动。
			Place(scene, manager, frameInfo, 1, 3, 0, false, false);
			Check("drag | rejects occupied destination", !scene.Unmanaged.TryMovePartContent(1, 0, 1, 3));

			// 结构件可以叠到有占用的格上（木框/铁框是 structural）。
			Entity extraFrame = Place(scene, manager, frameInfo, 3, 3, 0, false, false);
			Check("drag | structural part places on occupied cell", extraFrame != Entity.Null, "frame=" + extraFrame);
		}

		// ---------------------------------------------------------------- 工具

		private IEnumerator CheckStackedDrag(PartScene scene, PartManager manager)
		{
			yield return ClearScene(scene);
			var frameInfo = new PartTypeInfo(PartType.MetalFrame, 0);
			var cargoInfo = new PartTypeInfo(PartType.Pig, 0);
			Entity sourceFrame = Place(scene, manager, frameInfo, 0, 0, 0, false, false);
			Entity cargo = Place(scene, manager, cargoInfo, 0, 0, 0, false, false);
			Entity targetFrame = Place(scene, manager, frameInfo, 2, 0, 0, false, false);
			Entity occupied = Place(scene, manager, cargoInfo, 4, 0, 0, false, false);
			Check("stacked drag creates both slots", sourceFrame != Entity.Null && cargo != Entity.Null && targetFrame != Entity.Null && occupied != Entity.Null);
			if (sourceFrame == Entity.Null || cargo == Entity.Null || targetFrame == Entity.Null || occupied == Entity.Null) yield break;

			Check("stacked drag picks cargo first", scene.Unmanaged.TryPickPartForDrag(default, out Entity picked) && picked == cargo);
			bool recorded = false;
			Check("stacked drag rejects no-op without recording", !scene.Unmanaged.TryMovePart(cargo, 0, 0, () => recorded = true) && !recorded);
			EntityManager em = manager.System.EntityManager;
			Check("invalid drop preserves original containment", em.GetComponentData<ContainedPart>(sourceFrame).Value == cargo);
			Check("stacked drag moves the selected entity into a compatible frame", scene.Unmanaged.TryMovePart(picked, 2, 0, () => recorded = true) && recorded);
			Check("stacked drag leaves source frame registered", scene.Unmanaged.FindPartGridAt(0, 0, out PartGridInfo source) && source.PartContainer == sourceFrame && !source.HasPart);
			Check("stacked drag refreshes both containment links", em.GetComponentData<ContainedPart>(sourceFrame).Value == Entity.Null
				&& em.GetComponentData<ContainedPart>(targetFrame).Value == cargo && em.GetComponentData<PartContainerValue>(cargo).Value == targetFrame);
			Check("stacked drag replaces occupied cargo", scene.Unmanaged.TryMovePart(cargo, 4, 0, () => recorded = true) && recorded
				&& scene.Unmanaged.FindPartAt(4, 0, out Entity droppedCargo) && droppedCargo == cargo);
			Entity replacementCargo = Place(scene, manager, cargoInfo, 6, 0, 0, false, false);
			Entity replacementFrame = Place(scene, manager, frameInfo, 6, 0, 0, false, false);
			Check("stacked drag replaces frame and keeps its compatible cargo", replacementCargo != Entity.Null && replacementFrame != Entity.Null
				&& scene.Unmanaged.TryMovePart(sourceFrame, 6, 0)
				&& scene.Unmanaged.FindPartGridAt(6, 0, out PartGridInfo finalGrid)
				&& finalGrid.PartContainer == sourceFrame && finalGrid.Part == replacementCargo
				&& em.GetComponentData<PartContainerValue>(replacementCargo).Value == sourceFrame);
		}

		private static void CheckGridPointerInteractions(PartScene scene, PartManager manager)
		{
			UserInterface ui = UserInterface.Instance;
			SceneScreen screen = ui.SceneScreen;
			const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
			FieldInfo previousField = typeof(SceneScreen).GetField("m_previousPointer", privateInstance);
			FieldInfo pointerField = typeof(SceneScreen).GetField("m_pointer", privateInstance);
			MethodInfo updateTool = typeof(BuildToolController).GetMethod("Update", privateInstance);
			SceneScreen.PointerData original = screen.Pointer;
			SceneScreen.PointerData previous = screen.PreviousPointer;
			bool oldOverlay = manager.PartDrawer.Settings.Overlay;
			bool oldGridless = scene.GridlessEnabled;
			bool oldQuickBuild = UserSettings.Instance.InteractionSettings.QuickBuild;
			bool oldContinuousPlacement = UserSettings.Instance.InteractionSettings.ContinuousPlacement;
			float pointerClock = Time.unscaledTime + 10f;
			var frame = new PartTypeInfo(PartType.MetalFrame, 0);
			var pig = new PartTypeInfo(PartType.Pig, 0);
			EntityManager em = manager.System.EntityManager;
			try
			{
				scene.GridlessEnabled = false;
				manager.PartDrawer.Settings.Overlay = false;
				UserSettings.Instance.InteractionSettings.QuickBuild = true;
				ui.PartSelector.SelectForPlacement(frame, 0, false);
				Entity sourceFrame = Place(scene, manager, frame, -3, 0, 0, false, false);
				Entity sourcePart = Place(scene, manager, pig, -3, 0, 0, false, false);
				Entity targetFrame = Place(scene, manager, frame, 0, 0, 0, false, false);
				Entity targetPart = Place(scene, manager, pig, 0, 0, 0, false, false);
				int before = ui.BuildTool.History.Count;
				Step(-3);
				Step(-3, left: true);
				Step(0.2f, left: true);
				Check("quickbuild drag | hold preserves both cells", Grid(-3).Part == sourcePart && Grid(0).Part == targetPart);
				Step(0.2f);
				Check("quickbuild drag | selected frame brush allows moving cargo", Grid(-3).PartContainer == sourceFrame && !Grid(-3).HasPart
					&& Grid(0).PartContainer == targetFrame && Grid(0).Part == sourcePart && !em.Exists(targetPart));
				Check("quickbuild drag | one undo and snapped offset", ui.BuildTool.History.Count == before + 1
					&& Unity.Mathematics.math.lengthsq(scene.Unmanaged.GetPartFreeTransform(sourcePart).Offset) < 1e-8f);

				before = ui.BuildTool.History.Count;
				Step(0, right: true);
				Check("right click | removes cargo and clears containment", Grid(0).PartContainer == targetFrame && !Grid(0).HasPart
					&& em.GetComponentData<ContainedPart>(targetFrame).Value == Entity.Null);
				Step(0.2f, right: true);
				Check("right click | hold and same-cell motion preserve frame", Grid(0).PartContainer == targetFrame);
				Step(-3, right: true);
				Check("right click | entering another cell deletes one part", !Grid(-3).HasPartContainer && Grid(0).PartContainer == targetFrame
					&& ui.BuildTool.History.Count == before + 1);
				Step(0);
				Step(0, right: true);
				Check("right click | second click deletes frame", !Grid(0).HasPartContainer && ui.BuildTool.History.Count == before + 2);
				Step(0);
				ui.BuildTool.Undo();
				Check("right click | undo restores the last removed frame", Grid(0).HasPartContainer && !Grid(0).HasPart && !Grid(-3).HasPartContainer);

				ui.PartSelector.SelectForPlacement(pig, 0, false);
				Step(0, left: true);
				Check("empty frame | press waits to fill", !Grid(0).HasPart);
				Step(0);
				Check("empty frame | click fills", Grid(0).HasPart);
				Entity emptyFrame = Place(scene, manager, frame, 3, 0, 0, false, false);
				Entity cargo = Grid(0).Part;
				Step(3, left: true);
				Step(0, left: true);
				Step(0);
				Check("empty frame | drag replaces frame and preserves cargo", !Grid(3).HasPartContainer
					&& Grid(0).PartContainer == emptyFrame && Grid(0).Part == cargo);

				Entity toolbarSource = Place(scene, manager, frame, -3, 0, 0, false, false);
				Entity toolbarTarget = Place(scene, manager, frame, 3, 0, 0, false, false);
				ui.BuildTool.SetTool(BuildTool.Move);
				Step(-2.6f, left: true);
				Step(0, left: true);
				Check("move tool | passes over occupied cell without replacement", Grid(-3).PartContainer == toolbarSource
					&& Grid(0).PartContainer == emptyFrame && Grid(0).Part == cargo);
				Check("move tool | keeps the off-center grab point", Mathf.Abs(scene.Unmanaged.GetPartFreeTransform(toolbarSource).Offset.x - 2.6f) < 0.001f);
				Step(2.6f);
				Check("move tool | off-center release replaces the pointer cell", !Grid(-3).HasPartContainer
					&& Grid(0).PartContainer == emptyFrame && Grid(3).PartContainer == toolbarSource && !em.Exists(toolbarTarget));

				ui.BuildTool.SetTool(BuildTool.Move);
				before = ui.BuildTool.History.Count;
				Step(3, left: true);
				Step(0, left: true);
				previousField.SetValue(screen, screen.Pointer);
				pointerField.SetValue(screen, SceneScreen.PointerData.Empty);
				updateTool.Invoke(ui.BuildTool, null);
				Check("move tool | leaving canvas restores preview and retains both cells", Grid(0).PartContainer == emptyFrame
					&& Grid(3).PartContainer == toolbarSource && ui.BuildTool.History.Count == before
					&& Unity.Mathematics.math.lengthsq(scene.Unmanaged.GetPartFreeTransform(toolbarSource).Offset) < 1e-8f);

				ui.BuildTool.SetTool(BuildTool.None);
				scene.Unmanaged.ClearParts();
				var wings = new PartTypeInfo(PartType.Wings, 1);
				Entity dragged = Place(scene, manager, wings, -3, 0, 2, false, false);
				Entity displaced = Place(scene, manager, new PartTypeInfo(PartType.Wings, 0), 1, 0, 0, true, false);
				Entity neighbor = Place(scene, manager, frame, 0, 0, 0, false, false);
				Check("grid drag | variant and occupied destination are available", dragged != Entity.Null && displaced != Entity.Null && neighbor != Entity.Null);
				if (dragged == Entity.Null || displaced == Entity.Null || neighbor == Entity.Null) return;

				var originalPose = PartFreeTransform.Identity;
				originalPose.Offset.x = 0.35f;
				originalPose.RotationDegrees = 12f;
				originalPose.DrawLayer = 2;
				scene.Unmanaged.TrySetPartFree(dragged, originalPose);
				ui.PartSelector.SelectForPlacement(frame, 0, false);
				manager.PartDrawer.Settings.Overlay = true;
				Step(-2.65f, touch: true);
				Step(-2.65f, left: true, touch: true);
				Step(0.6f, left: true, touch: true);
				Check("grid drag | touch preview follows the pointer without changing occupancy", Grid(-3).Part == dragged
					&& Grid(1).Part == displaced && Mathf.Abs(scene.Unmanaged.GetPartFreeTransform(dragged).Offset.x - 3.6f) < 0.001f);
				Step(0.85f, left: true, touch: true);
				Check("grid drag | preview continues moving within the same cell", Grid(1).Part == displaced
					&& Mathf.Abs(scene.Unmanaged.GetPartFreeTransform(dragged).Offset.x - 3.85f) < 0.001f);
				Step(0.6f, touch: true);
				Check("grid drag | overlay does not take over a drag from a part", Grid(-3).IsEmpty
					&& Grid(1).Part == dragged && !em.Exists(displaced) && Grid(0).PartContainer == neighbor);

				PartTransform landed = em.Exists(dragged) ? em.GetComponentData<PartTransform>(dragged) : default;
				PartFreeTransform landedFree = scene.Unmanaged.GetPartFreeTransform(dragged);
				Check("grid drag | snaps offset and keeps original rotation, flip and draw layer", landed.X == 1 && landed.Rotation == 2
					&& !landed.Flipped && landedFree.RotationDegrees == 12f && landedFree.DrawLayer == 2
					&& Unity.Mathematics.math.lengthsq(landedFree.Offset) < 1e-8f);
				Toggle selected = System.Array.Find(ui.PartSelector.GetComponentsInChildren<Toggle>(true),
					toggle => toggle.name == $"Item_{(int)wings.PartType}");
				Check("grid drag | dropped part selects its palette row and variant", selected != null && selected.isOn
					&& ui.PartSelector.PartType == wings.PartType && ui.PartSelector.PartIndex == wings.PartIndex
					&& ui.PartSelector.Rotation == 2 && !ui.PartSelector.Flipped);

				manager.PartDrawer.Settings.Overlay = false;
				Place(scene, manager, frame, 3, 0, 0, false, false);
				Step(4, left: true);
				Step(4);
				Check("grid drag | mouse placement copies the variant and heading beside a frame", MatchesDraggedPart(Grid(4).Part));
				Place(scene, manager, frame, 5, 0, 0, false, false);
				ui.PartSelector.SelectForPlacement(frame.PartType);
				ui.PartSelector.SelectForPlacement(wings.PartType);
				Step(6, left: true, touch: true);
				Step(6, touch: true);
				Check("grid drag | touch placement copies the variant and heading beside a frame", MatchesDraggedPart(Grid(6).Part));

				var tail = new PartTypeInfo(PartType.MetalTail, 0);
				Place(scene, manager, frame, -7, 0, 0, false, false);
				Vector2 tailDrop = SceneCamera.Instance.Camera.WorldToScreenPoint(new Vector3(-6, 0));
				bool tailPlaced = QuickBuildDrag.PlaceFromPalette(tail, 0, false, tailDrop);
				Check("palette drag | remembers the actual auto-aligned heading", tailPlaced && Grid(-6).HasPart
					&& em.GetComponentData<PartTransform>(Grid(-6).Part).Flipped && ui.PartSelector.PartType == tail.PartType
					&& ui.PartSelector.Flipped);
				Place(scene, manager, frame, -3, 0, 0, false, false);
				Step(-4, left: true);
				Step(-4);
				Check("palette drag | next click retains remembered flip beside an opposite neighbor", Grid(-4).HasPart
					&& em.GetComponentData<PartTypeValue>(Grid(-4).Part).Value == tail && em.GetComponentData<PartTransform>(Grid(-4).Part).Flipped);

				// ---- 长按连续放置（默认开启）----
				Check("continuous placement | default setting is enabled", new InteractionSettings().ContinuousPlacement);
				scene.Unmanaged.ClearParts();
				ui.PartSelector.SelectForPlacement(frame, 0, false);
				UserSettings.Instance.InteractionSettings.ContinuousPlacement = true;
				before = ui.BuildTool.History.Count;
				Step(-5, touch: true);
				Step(-5, left: true, touch: true);
				Step(-5, left: true, touch: true, dt: 0.2f);
				Check("continuous placement | touch below threshold waits", !Grid(-5).HasPartContainer);
				Step(-5, left: true, touch: true, dt: 0.25f);
				Check("continuous placement | touch hold activates at 0.4s", Grid(-5).HasPartContainer && ui.BuildTool.History.Count == before + 1);
				Step(-2, left: true, touch: true, dt: 0.05f);
				Check("continuous placement | touch drag fills segment with one undo", Grid(-5).HasPartContainer
					&& Grid(-4).HasPartContainer && Grid(-3).HasPartContainer && Grid(-2).HasPartContainer
					&& ui.BuildTool.History.Count == before + 1);
				Step(-2, touch: true, dt: 0.05f);
				ui.BuildTool.Undo();
				Check("continuous placement | single undo reverts entire touch stroke", !Grid(-5).HasPartContainer
					&& !Grid(-4).HasPartContainer && !Grid(-3).HasPartContainer && !Grid(-2).HasPartContainer);

				// 触屏关闭连续放置后，长按拖动不再连续铺件。
				UserSettings.Instance.InteractionSettings.ContinuousPlacement = false;
				Step(2, touch: true);
				Step(2, left: true, touch: true);
				Step(2, left: true, touch: true, dt: 0.45f);
				Step(4, left: true, touch: true, dt: 0.05f);
				Step(4, touch: true, dt: 0.05f);
				Check("continuous placement | disabled blocks touch drag placement", !Grid(2).HasPartContainer
					&& !Grid(3).HasPartContainer && !Grid(4).HasPartContainer);

				// 鼠标关闭连续放置后，点击只放 1 格，拖动不连放；开启后拖动连放。
				Step(2, left: true);
				Step(4, left: true);
				Step(4);
				Check("continuous placement | disabled limits mouse to click cell", Grid(2).HasPartContainer
					&& !Grid(3).HasPartContainer && !Grid(4).HasPartContainer);

				UserSettings.Instance.InteractionSettings.ContinuousPlacement = true;
				Step(5, left: true);
				Step(7, left: true);
				Step(7);
				Check("continuous placement | enabled allows mouse drag placement", Grid(5).HasPartContainer
					&& Grid(6).HasPartContainer && Grid(7).HasPartContainer);

				bool MatchesDraggedPart(Entity entity)
				{
					if (entity == Entity.Null) return false;
					PartTransform transform = em.GetComponentData<PartTransform>(entity);
					return em.GetComponentData<PartTypeValue>(entity).Value == wings && transform.Rotation == 2 && !transform.Flipped
						&& scene.Unmanaged.GetPartFreeTransform(entity).RotationDegrees == 12f;
				}
			}
			finally
			{
				if (ui.BuildTool.CurrentTool != BuildTool.None) ui.BuildTool.SetTool(BuildTool.None);
				pointerField.SetValue(screen, original);
				previousField.SetValue(screen, previous);
				manager.PartDrawer.Settings.Overlay = oldOverlay;
				scene.GridlessEnabled = oldGridless;
				UserSettings.Instance.InteractionSettings.QuickBuild = oldQuickBuild;
				UserSettings.Instance.InteractionSettings.ContinuousPlacement = oldContinuousPlacement;
			}

			PartGridInfo Grid(int x)
			{
				scene.Unmanaged.FindPartGridAt(x, 0, out PartGridInfo grid);
				return grid;
			}

			void Step(float x, bool left = false, bool right = false, bool touch = false, float dt = 0f)
			{
				if (dt > 0f) pointerClock += dt;
				Vector2 point = SceneCamera.Instance.Camera.WorldToScreenPoint(new Vector3(x, 0f));
				previousField.SetValue(screen, screen.Pointer);
				pointerField.SetValue(screen, new SceneScreen.PointerData(left, right, false, point, Vector2.zero, 0f, pointerClock, isTouch: touch));
				updateTool.Invoke(ui.BuildTool, null);
				manager.PartDrawer.Update(manager);
			}
		}

		private static IEnumerator CheckPaletteToolSwitch()
		{
			UserInterface ui = UserInterface.Instance;
			var rows = ui.PartSelector.GetComponentsInChildren<PartPaletteDragSource>(true);
			Check("palette drag rows exist", rows.Length > 1);
			if (rows.Length < 2) yield break;
			var click = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
			ui.BuildTool.SetTool(BuildTool.TransformMachine);
			ExecuteEvents.Execute(rows[0].gameObject, click, ExecuteEvents.pointerClickHandler);
			Check("palette click exits machine transform", ui.BuildTool.CurrentTool == BuildTool.None && ui.PartOperator.Mode == PartOperationMode.Place);
			yield return new WaitForSecondsRealtime(0.35f);
			ui.BuildTool.SetTool(BuildTool.TransformPart);
			ExecuteEvents.Execute(rows[0].gameObject, click, ExecuteEvents.pointerClickHandler);
			Check("click on existing selection exits part transform", rows[0].GetComponent<Toggle>().isOn && ui.BuildTool.CurrentTool == BuildTool.None && ui.PartOperator.Mode == PartOperationMode.Place);
			ui.BuildTool.SetTool(BuildTool.Move);
			ExecuteEvents.Execute(rows[1].gameObject, click, ExecuteEvents.pointerClickHandler);
			Check("new palette selection exits move", rows[1].GetComponent<Toggle>().isOn && ui.BuildTool.CurrentTool == BuildTool.None && ui.PartOperator.Mode == PartOperationMode.Place);
		}

		private static IEnumerator CheckPaletteDragFeedback(PartScene scene)
		{
			UserInterface ui = UserInterface.Instance;
			var row = System.Array.Find(ui.PartSelector.GetComponentsInChildren<PartPaletteDragSource>(),
				item => item.name == $"Item_{(int)PartType.MetalFrame}");
			Check("palette frame row available for drag feedback", row != null);
			if (row == null) yield break;

			var pointer = new PointerEventData(EventSystem.current)
			{
				button = PointerEventData.InputButton.Left,
				position = new Vector2(-100, -100),
				eligibleForClick = true
			};
			int undoCount = ui.BuildTool.History.Count;
			ui.BuildTool.SetTool(BuildTool.TransformPart);
			ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.beginDragHandler);
			Transform preview = ui.Canvas.transform.Find("PaletteDragPreview");
			Check("palette drag shows a nonblocking preview and exits transform", preview != null && !preview.GetComponent<CanvasGroup>().blocksRaycasts
				&& ui.BuildTool.CurrentTool == BuildTool.None && !pointer.eligibleForClick);
			if (preview == null) yield break;
			var sourceIcon = (RectTransform)row.transform.Find("PartIcon");
			var previewIcon = (RectTransform)preview.Find("PartIcon");
			Check("palette preview has no background graphic", preview.GetComponent<Image>() == null);
			Check("palette preview icon preserves source size", previewIcon != null && sourceIcon.rect.size == previewIcon.rect.size
				&& sourceIcon.localScale == previewIcon.localScale);
			var canvasRect = (RectTransform)ui.Canvas.transform;
			RectTransformUtility.ScreenPointToLocalPointInRectangle(canvasRect, pointer.position, ui.Canvas.worldCamera, out Vector2 expectedLocal);
			Check("palette preview is centered at pointer", Vector2.Distance(((RectTransform)preview).anchoredPosition, expectedLocal) < 0.1f);
			float invalidAlpha = preview.GetComponent<CanvasGroup>().alpha;
			Check("palette preview shows invalid off-canvas drop", invalidAlpha < 1f);
			yield return null;

			var camera = SceneCamera.Instance.Camera;
			Vector2Int cell = new Vector2Int(0, -2);
			PartManager manager = PartManager.Instance;
			Entity oldFrame = Place(scene, manager, new PartTypeInfo(PartType.MetalFrame, 0), cell.x, cell.y, 0, false, false);
			Entity cargo = Place(scene, manager, new PartTypeInfo(PartType.Pig, 0), cell.x, cell.y, 0, false, false);
			pointer.position = camera.WorldToScreenPoint(new Vector3(cell.x, cell.y));
			ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.dragHandler);
			float validAlpha = preview.GetComponent<CanvasGroup>().alpha;
			Check("palette preview shows valid canvas drop", validAlpha > invalidAlpha, "point=" + pointer.position);
			ExecuteEvents.Execute(row.gameObject, pointer, ExecuteEvents.endDragHandler);
			Check("palette drop replaces frame and keeps cargo with one undo", oldFrame != Entity.Null && cargo != Entity.Null
				&& scene.Unmanaged.FindPartGridAt(cell.x, cell.y, out PartGridInfo grid) && grid.HasPartContainer
				&& grid.PartContainer != oldFrame && grid.Part == cargo && !scene.Unmanaged.EntityManager.Exists(oldFrame)
				&& ui.BuildTool.History.Count == undoCount + 1);
			yield return null;
			Check("palette preview is cleared on release", preview == null);
		}

		private static void CheckPaletteSelectionState()
		{
			PartSelector selector = UserInterface.Instance.PartSelector;
			var info = new PartTypeInfo(PartType.Wings, 0);
			selector.SelectForPlacement(info, 3, true);
			Check("part selection syncs type, variant, rotation and flip", selector.PartType == info.PartType && selector.PartIndex == info.PartIndex
				&& selector.Rotation == 3 && selector.Flipped);
			ScrollRect scroll = selector.GetComponentInChildren<ScrollRect>(true);
			Check("part list has increased wheel and drag momentum", scroll != null && scroll.scrollSensitivity == 35f && scroll.decelerationRate == 0.35f);
		}

		private static PartTypeInfo? FindRotateCandidate(PartManager manager)
		{
			PartType[] candidates =
			{
				PartType.Bellows,
				PartType.Fan,
				PartType.Propeller,
				PartType.Rotor,
				PartType.Umbrella,
				PartType.PoweredUmbrella,
				PartType.TimeBomb,
				PartType.CartWheel,
				PartType.NormalWheel,
				PartType.SmallWheel,
				PartType.MotorWheel,
				PartType.StickyWheel
			};
			for (int c = 0; c < candidates.Length; c++)
			{
				for (int index = 0; index < 12; index++)
				{
					PartTypeInfo info = new PartTypeInfo(candidates[c], index);
					if (PartAutoAlign.GetMode(info) != PartAutoAlignMode.Rotate)
					{
						continue;
					}
					if (!manager.Factory.PartExtensionMap.TryGetValue(info, out PartExtensionData extension))
					{
						continue;
					}
					// 只挑「自己不作为连接源、且只有一个固定端子」的件：
					// 这样朝向是否对齐完全由它的端子掩码决定，断言才不依赖邻居的朝向。
					if (extension.IsConnectionSource || extension.ConnectionDirection.BitCount() != 1)
					{
						continue;
					}
					if (manager.EntitySpawner.FindPrefab(info) == Entity.Null)
					{
						continue;
					}
					return info;
				}
			}
			return null;
		}

		private static Entity Place(PartScene scene, PartManager manager, PartTypeInfo info, int x, int y, int rotation, bool flipped, bool autoAlign)
		{
			Entity prefab = manager.EntitySpawner.FindPrefab(info);
			if (prefab == Entity.Null)
			{
				return Entity.Null;
			}
			PartCreationRequest request = new PartCreationRequest(prefab, scene.SceneID, info, x, y, rotation, flipped);
			if (autoAlign)
			{
				request = request.WithAutoAlign(true);
			}
			if (!scene.Unmanaged.PlacePartAt(in request, false))
			{
				return Entity.Null;
			}
			if (!scene.Unmanaged.FindPartGridAt(x, y, out PartGridInfo grid)) return Entity.Null;
			return BasePart.IsContainer(info) ? grid.PartContainer : grid.Part;
		}

		private static IEnumerator ClearScene(PartScene scene)
		{
			for (int i = 0; i < 60 && scene.Unmanaged.Parts.Length != 0; i++)
			{
				scene.Unmanaged.ClearParts();
				yield return null;
			}
		}

		private void Finish()
		{
			s_status = ((s_failed == 0) ? "done:PASS" : "done:FAIL") + " pass=" + s_passed + " fail=" + s_failed;
			string logPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "Logs", "bpsim-quickbuildqa.log"));
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(logPath));
				File.WriteAllText(logPath, Status());
			}
			catch (System.Exception exception)
			{
				Debug.LogWarning("[QuickBuildInteractionQA] 写报告失败: " + exception.Message);
			}
			Debug.Log("[QuickBuildInteractionQA] " + Status());
		}
	}
}
#endif

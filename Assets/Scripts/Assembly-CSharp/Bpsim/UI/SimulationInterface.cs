using Bpsim.Parts;
using Bpsim.Parts.Simulation;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.UI;

namespace Bpsim.UI
{
	internal class SimulationInterface : UnitySingleton<SimulationInterface>
	{
		public readonly struct PointerData
		{
			public readonly bool HasValue;

			public readonly bool IsPressed;

			public readonly Vector2 Point;

			public readonly Vector2 Delta;

			public readonly float Scroll;

			public readonly float Time;

			public static PointerData Empty => default(PointerData);

			public PointerData(bool pressed, Vector2 point, Vector2 delta, float scroll, float time)
			{
				HasValue = true;
				IsPressed = pressed;
				Point = point;
				Delta = delta;
				Scroll = scroll;
				Time = time;
			}
		}

		[SerializeField]
		private GameObject m_panel;

		[SerializeField]
		private SceneScreen m_sceneScreen;

		[SerializeField]
		private GameObject m_expander;

		[SerializeField]
		private Text m_text;

		[SerializeField]
		private Button m_backButton;

		[SerializeField]
		private Button m_expandButton;

		[SerializeField]
		private PartButtonList m_partButtonListPrefab;

		private bool m_expanding;

		private UserInterface.FPSCounter m_fpsCounter;

		private float m_displayedFps = float.NaN;

		private int m_displayedParts;

		private int m_displayedJoints;

		private PartButtonList m_partButtonList;

		/// <summary>
		/// 上一帧指针（鼠标左键 / 手指）是不是按着的，用来把触摸做成「按下边缘」触发。
		/// </summary>
		/// <remarks>
		/// 注意记录的是<b>原始</b>按压状态，而不是 <see cref="PointerData.IsPressed" />：
		/// 后者在指针压到 UI 上时会被 <see cref="GetPointer" /> 清成 <c>false</c>，
		/// 若用它做 latch，从 UI 上拖到画布上会被误判成一次新按下。
		/// </remarks>
		private bool m_pointerDown;

		public SceneScreen SceneScreen => m_sceneScreen;

		public new static SimulationInterface Instance => UnitySingleton<SimulationInterface>.Instance;

		protected override void Awake()
		{
			base.Awake();
			m_backButton.onClick.AddListener(EndSimulation);
			m_expandButton.onClick.AddListener(Expand);
			m_expanding = false;
			m_fpsCounter = new UserInterface.FPSCounter(0.5f);
			m_fpsCounter.Start();
			EnsureEnhancedTouch();
		}

		private void Update()
		{
			PartManager manager = PartManager.Instance;
			bool simulating = manager.IsSimulating;
			m_panel.gameObject.SetActive(simulating);
			m_fpsCounter.Tick();
			if (m_expanding && simulating)
			{
				Reference<PartSimulatorUnmanaged> simulation = manager.PartSimulator.UnmanagedRef;
				float fps = m_fpsCounter.FPS;
				int parts = simulation.Value.Parts.Length;
				int joints = simulation.Value.Joints.Length;
				if (fps != m_displayedFps || parts != m_displayedParts || joints != m_displayedJoints)
				{
					m_displayedFps = fps;
					m_displayedParts = parts;
					m_displayedJoints = joints;
					m_text.text = $"Fps: {fps}\nParts: {parts}\nJoints: {joints}\n";
				}
			}
			if (simulating)
			{
				if (m_partButtonList == null)
				{
					m_partButtonList = Object.Instantiate(m_partButtonListPrefab);
					m_partButtonList.transform.SetParent(m_panel.transform, worldPositionStays: false);
					m_partButtonList.Initialize();
				}
				ProcessTouch();
			}
			else
			{
				// 模拟已经结束：把按压状态清掉，否则下一次模拟的第一帧会被当成「按住中」，
				// 把玩家的第一次点击吞掉。
				m_pointerDown = false;
			}
		}

		/// <summary>
		/// 结束模拟。HUD 的停止键也走这里（而不是直接 <c>PartManager.EndSimulation</c>），
		/// 否则模拟里那张部件按钮列表不会被销毁，下一次模拟会叠出第二份。
		/// </summary>
		internal void EndSimulation()
		{
			PartManager.Instance.EndSimulation();
			if (m_partButtonList != null)
			{
				Object.Destroy(m_partButtonList.gameObject);
				m_partButtonList = null;
			}
		}

		private void Expand()
		{
			m_expanding = !m_expanding;
			m_expander.SetActive(m_expanding);
		}

		/// <summary>
		/// 把当前指针状态交给模拟层（<see cref="PartSimulation.ProcessTouch(Reference{PartSimulatorUnmanaged}, Vector2)" />）。
		/// </summary>
		/// <remarks>
		/// <para>
		/// <b>只在按下的那一帧转发一次。</b> 原版 <c>GuiManager.PointerInput</c> 传的是
		/// <c>Input.GetMouseButtonDown(0)</c> / <c>TouchPhase.Began</c>（按下边缘），
		/// 部件拿到的是 Press 事件，按住不放不会重复触发。
		/// </para>
		/// <para>
		/// 以前这里是每帧转发 <c>pointer.IsPressed</c>：按住机炮
		/// （<see cref="Bpsim.Parts.Gameplay.AutoGunBehavior" />）时会每帧
		/// <c>Trigger()</c> 一次 —— 开关来回翻转、开火计时器每帧被清零，
		/// 结果<b>一发子弹都打不出来</b>；而且每次触发都写两条 <c>Debug.Log</c>，
		/// 按住期间持续掉帧。风扇等其它触摸部件同样会被按一次翻好几次。
		/// </para>
		/// </remarks>
		public void ProcessTouch()
		{
			if (Touchscreen.current != null)
			{
				EnsureEnhancedTouch();
				var touches = UnityEngine.InputSystem.EnhancedTouch.Touch.activeTouches;
				for (int i = 0; i < touches.Count; ++i)
				{
					var touch = touches[i];
					if (touch.phase == UnityEngine.InputSystem.TouchPhase.Began)
						TriggerAt(touch.screenPosition);
				}
				if (touches.Count > 0) return;
			}
			if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
				TriggerAt(Mouse.current.position.ReadValue());
		}

		/// <summary>
		/// 用给定的指针状态驱动触摸分发（QA 用它复现「按住不放」的情形）。
		/// </summary>
		internal void ProcessTouch(PointerData pointer)
		{
			bool pressedThisFrame = pointer.IsPressed && !m_pointerDown;
			m_pointerDown = pointer.IsPressed;
			if (!pressedThisFrame)
			{
				return;
			}
			TriggerAt(pointer.Point);
		}

		private void TriggerAt(Vector2 point)
		{
			GameObject surface = m_sceneScreen != null ? m_sceneScreen.gameObject : null;
			if (EventSystem.current == null || !EventSystem.current.IsPointerOverUIObject(point, out _, surface))
				PartSimulation.ProcessTouch(PartManager.Instance.PartSimulator.UnmanagedRef, point);
		}

		/// <summary>
		/// <c>Touch.activeTouches</c> 只在 EnhancedTouch 打开时才有内容。这里用它判断
		/// 「这一帧手指是不是按着」，所以每次读之前补开一次（已开时只是一次 bool 检查）。
		/// </summary>
		private static void EnsureEnhancedTouch()
		{
			if (!EnhancedTouchSupport.enabled)
			{
				EnhancedTouchSupport.Enable();
			}
		}

	}
}

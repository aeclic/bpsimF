namespace Bpsim
{
	public class InteractionSettings : SettingsBase
	{
		private bool m_quickBuild;

		private bool m_continuousPlacement = true;

		private bool m_middleButtonPan;

		private float m_levelGridSize = 1f;

		private int m_targetFrameRate = 60;

		private bool m_bpleStyleStartButton;

		public static bool GetDefaultBpleStyleStartButton() =>
			UnityEngine.Application.platform == UnityEngine.RuntimePlatform.Android;

		public bool QuickBuild
		{
			get
			{
				return m_quickBuild;
			}
			set
			{
				SetProperty(ref m_quickBuild, value, "QuickBuild");
			}
		}

		public bool ContinuousPlacement
		{
			get
			{
				return m_continuousPlacement;
			}
			set
			{
				SetProperty(ref m_continuousPlacement, value, "ContinuousPlacement");
			}
		}

		public bool MiddleButtonPan
		{
			get
			{
				return m_middleButtonPan;
			}
			set
			{
				SetProperty(ref m_middleButtonPan, value, "MiddleButtonPan");
			}
		}

		public InteractionSettings()
		{
			QuickBuild = true;
			ContinuousPlacement = true;
			MiddleButtonPan = true;
			m_targetFrameRate = 60;
			m_bpleStyleStartButton = GetDefaultBpleStyleStartButton();
		}

		/// <summary>
		/// 是否在建造界面右侧额外显示 BPLE/BPRC 风格圆形开始模拟按钮（安卓端默认开启）。
		/// </summary>
		public bool BpleStyleStartButton
		{
			get => m_bpleStyleStartButton;
			set => SetProperty(ref m_bpleStyleStartButton, value, nameof(BpleStyleStartButton));
		}

		public float LevelGridSize
		{
			get => m_levelGridSize;
			set => SetProperty(ref m_levelGridSize, float.IsNaN(value) || float.IsInfinity(value) || value <= 0f
				? 1f : UnityEngine.Mathf.Clamp(value, .25f, 4f), nameof(LevelGridSize));
		}

		/// <summary>
		/// 渲染帧率上限（参考 BPLE 的 TargetFrameRate）：0 表示不设限制（无上限），
		/// 正整数表示自定义帧率上限（不设最高上限，最低 10 防止误输导致界面卡死）。
		/// </summary>
		public int TargetFrameRate
		{
			get => m_targetFrameRate;
			set
			{
				int normalized = value <= 0 ? 0 : UnityEngine.Mathf.Max(10, value);
				int prev = m_targetFrameRate;
				SetProperty(ref m_targetFrameRate, normalized, nameof(TargetFrameRate));
				if (prev != normalized && ReferenceEquals(this, UserSettings.Instance?.InteractionSettings))
				{
					ApplyTargetFrameRate(normalized);
				}
			}
		}

		public static void ApplyTargetFrameRate()
		{
			int target = UserSettings.Instance?.InteractionSettings?.TargetFrameRate ?? 60;
			ApplyTargetFrameRate(target);
		}

		public static void ApplyTargetFrameRate(int targetFrameRate)
		{
			// 禁用 v-sync，保证自定义帧率上限或无上限设置在不同刷新率显示器上准确生效。
			UnityEngine.QualitySettings.vSyncCount = 0;
			if (targetFrameRate <= 0)
			{
				// 桌面端 -1 为不设限制；移动端 -1 会落回 30 FPS，使用高数值解除上限。
				UnityEngine.Application.targetFrameRate = UnityEngine.Application.isMobilePlatform ? 9999 : -1;
			}
			else
			{
				UnityEngine.Application.targetFrameRate = UnityEngine.Mathf.Max(10, targetFrameRate);
			}
		}

		public static float GetLevelMapScale() => 1f / (UserSettings.Instance?.InteractionSettings?.LevelGridSize ?? 1f);

		public void Update(InteractionSettings settings)
		{
			if (settings != null)
			{
				QuickBuild = settings.QuickBuild;
				ContinuousPlacement = settings.ContinuousPlacement;
				MiddleButtonPan = settings.MiddleButtonPan;
				LevelGridSize = settings.LevelGridSize;
				TargetFrameRate = settings.TargetFrameRate;
				BpleStyleStartButton = settings.BpleStyleStartButton;
			}
		}
	}
}

namespace Bpsim
{
	public class ButtonSettings : SettingsBase
	{
		private float m_buttonScale = 1f;

		private float m_scrollViewHeightScale = 1f;

		private int m_layoutMode;

		private bool m_highPartTypePriority;

		private int m_maxSeparationCount = 64;

		private bool m_displayButtonIndex;

		private bool m_buttonIndexQwerty;

		private bool m_switchColorSeparate = true;

		public float ButtonScale
		{
			get
			{
				return m_buttonScale;
			}
			set
			{
				if (float.IsFinite(value) && value >= 0.2f && value <= 4f)
				{
					SetProperty(ref m_buttonScale, value, "ButtonScale");
				}
			}
		}

		public float ScrollViewHeightScale
		{
			get
			{
				return m_scrollViewHeightScale;
			}
			set
			{
				if (float.IsFinite(value) && value >= 0.2f && value <= 4f)
				{
					SetProperty(ref m_scrollViewHeightScale, value, "ScrollViewHeightScale");
				}
			}
		}

		public int LayoutMode
		{
			get
			{
				return m_layoutMode;
			}
			set
			{
				if (value == 0 || value == 1)
				{
					SetProperty(ref m_layoutMode, value, "LayoutMode");
				}
			}
		}

		public bool HighPartTypePriority
		{
			get
			{
				return m_highPartTypePriority;
			}
			set
			{
				SetProperty(ref m_highPartTypePriority, value, "HighPartTypePriority");
			}
		}

		public int MaxSeparationCount
		{
			get
			{
				return m_maxSeparationCount;
			}
			set
			{
				if (value >= 0)
				{
					SetProperty(ref m_maxSeparationCount, value, "MaxSeparationCount");
				}
			}
		}

		public bool DisplayButtonIndex
		{
			get
			{
				return m_displayButtonIndex;
			}
			set
			{
				SetProperty(ref m_displayButtonIndex, value, "DisplayButtonIndex");
			}
		}

		public bool ButtonIndexQwerty
		{
			get
			{
				return m_buttonIndexQwerty;
			}
			set
			{
				SetProperty(ref m_buttonIndexQwerty, value, "ButtonIndexQwerty");
			}
		}

		public bool SwitchColorSeparate
		{
			get
			{
				return m_switchColorSeparate;
			}
			set
			{
				SetProperty(ref m_switchColorSeparate, value, "SwitchColorSeparate");
			}
		}

		public ButtonSettings()
		{
			ButtonScale = 1f;
			ScrollViewHeightScale = 1f;
			LayoutMode = 0;
			HighPartTypePriority = false;
			MaxSeparationCount = 64;
			DisplayButtonIndex = false;
			ButtonIndexQwerty = false;
			SwitchColorSeparate = true;
		}

		public void Update(ButtonSettings settings)
		{
			if (settings != null)
			{
				ButtonScale = settings.ButtonScale;
				ScrollViewHeightScale = settings.ScrollViewHeightScale;
				LayoutMode = settings.LayoutMode;
				HighPartTypePriority = settings.HighPartTypePriority;
				MaxSeparationCount = settings.MaxSeparationCount;
				DisplayButtonIndex = settings.DisplayButtonIndex;
				ButtonIndexQwerty = settings.ButtonIndexQwerty;
				SwitchColorSeparate = settings.SwitchColorSeparate;
			}
		}
	}
}

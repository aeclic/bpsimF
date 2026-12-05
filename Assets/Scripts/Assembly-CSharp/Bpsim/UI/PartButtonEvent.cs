using Unity.Entities;

namespace Bpsim.UI
{
	public readonly struct PartButtonEvent
	{
		public readonly Entity Part;

		public readonly PartButtonType PartButtonType;

		public readonly float SliderValue;
		public readonly int ButtonIndex;

		private PartButtonEvent(Entity part, PartButtonType partButtonType, float sliderValue, int buttonIndex = 0)
		{
			Part = part;
			PartButtonType = partButtonType;
			SliderValue = sliderValue;
			ButtonIndex = buttonIndex;
		}

		/// <summary>单参二进制兼容重载：兼容旧外置 Mod（如 BpsimAgent）直接调用 CreateTriggerEvent(Entity)。</summary>
		public static PartButtonEvent CreateTriggerEvent(Entity part)
		{
			return CreateTriggerEvent(part, 0);
		}

		public static PartButtonEvent CreateTriggerEvent(Entity part, int buttonIndex)
		{
			return new PartButtonEvent(part, PartButtonType.Trigger, 0f, buttonIndex);
		}

		/// <summary>两参二进制兼容重载：兼容旧外置 Mod 直接调用 CreateSliderEvent(Entity, float)。</summary>
		public static PartButtonEvent CreateSliderEvent(Entity part, float value)
		{
			return CreateSliderEvent(part, value, 0);
		}

		public static PartButtonEvent CreateSliderEvent(Entity part, float value, int buttonIndex)
		{
			return new PartButtonEvent(part, PartButtonType.Slider, value, buttonIndex);
		}
	}
}

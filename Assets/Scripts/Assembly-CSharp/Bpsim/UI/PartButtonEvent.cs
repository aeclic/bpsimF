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

		public static PartButtonEvent CreateTriggerEvent(Entity part, int buttonIndex = 0)
		{
			return new PartButtonEvent(part, PartButtonType.Trigger, 0f, buttonIndex);
		}

		public static PartButtonEvent CreateSliderEvent(Entity part, float value, int buttonIndex = 0)
		{
			return new PartButtonEvent(part, PartButtonType.Slider, value, buttonIndex);
		}
	}
}

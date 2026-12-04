using Bpsim.Mods;

namespace Bpsim.Parts.Gameplay
{
	internal static class BplePartAudio
	{
		public static void Play(string name)
		{
			if (string.IsNullOrEmpty(name) || PartGameplayManager.Instance == null) return;
			string clipId = "bple/" + name;
			if (!ModAudio.HasClip(clipId) && !ModAudio.TryRegisterResourceClip(clipId, "Bpsim/" + name, out string _))
			{
				return;
			}
			ModAudio.Play(clipId, 1f, 1f, ModAudioBus.Sfx);
		}
	}
}

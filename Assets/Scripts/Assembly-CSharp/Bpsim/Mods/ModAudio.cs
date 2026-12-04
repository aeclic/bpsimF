using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Bpsim.Modding;
using UnityEngine;
using UnityEngine.Networking;

namespace Bpsim.Mods
{
	/// <summary>音频总线分类（用于统一音量控制与静音）。</summary>
	public enum ModAudioBus : byte
	{
		Master = 0,
		Sfx = 1,
		Ui = 2,
		Music = 3,
		Ambience = 4
	}

	/// <summary>
	/// 播放句柄（轻量值类型，零 GC）。用于追踪、更新、淡出或停止正在播放的声道。
	/// </summary>
	public readonly struct ModAudioHandle : IEquatable<ModAudioHandle>
	{
		public static readonly ModAudioHandle Invalid = new ModAudioHandle(-1, 0u);

		public readonly int SlotIndex;
		public readonly uint Generation;

		public bool IsValid => SlotIndex >= 0 && Generation != 0u;

		internal ModAudioHandle(int slotIndex, uint generation)
		{
			SlotIndex = slotIndex;
			Generation = generation;
		}

		public bool Equals(ModAudioHandle other) => SlotIndex == other.SlotIndex && Generation == other.Generation;
		public override bool Equals(object obj) => obj is ModAudioHandle other && Equals(other);
		public override int GetHashCode() => HashCode.Combine(SlotIndex, Generation);
		public static bool operator ==(ModAudioHandle a, ModAudioHandle b) => a.Equals(b);
		public static bool operator !=(ModAudioHandle a, ModAudioHandle b) => !a.Equals(b);
	}

	/// <summary>单次播放或循环播放的参数包（值类型，零分配传入）。</summary>
	public struct ModAudioPlayOptions
	{
		public float Volume;
		public float Pitch;
		public float SpatialBlend;
		public Vector3 Position;
		public float MinDistance;
		public float MaxDistance;
		/// <summary>0 = 最高优先级，255 = 最低优先级（与 Unity AudioSource.priority 一致）。</summary>
		public byte Priority;
		public bool Loop;
		public ModAudioBus Bus;
		/// <summary>同 clip 最小重触发间隔（秒）；&lt; 0 使用 clip 默认值，0 关闭冷却。</summary>
		public float CooldownSeconds;
		/// <summary>同 clip 最大同时发声数；&lt;= 0 使用 clip 默认值。</summary>
		public int MaxConcurrent;
		/// <summary>true 时音高随 <see cref="Time.timeScale"/> 缩放，倍速为 0 时自动暂停。</summary>
		public bool FollowTimeScale;

		public static ModAudioPlayOptions Default2D(float volume = 1f, float pitch = 1f, ModAudioBus bus = ModAudioBus.Sfx)
		{
			return new ModAudioPlayOptions
			{
				Volume = volume,
				Pitch = pitch,
				SpatialBlend = 0f,
				Position = Vector3.zero,
				MinDistance = 4f,
				MaxDistance = 45f,
				Priority = 128,
				Loop = false,
				Bus = bus,
				CooldownSeconds = -1f,
				MaxConcurrent = 0,
				FollowTimeScale = false
			};
		}

		public static ModAudioPlayOptions Default3D(Vector3 position, float volume = 1f, float pitch = 1f,
			float minDistance = 4f, float maxDistance = 45f, ModAudioBus bus = ModAudioBus.Sfx)
		{
			return new ModAudioPlayOptions
			{
				Volume = volume,
				Pitch = pitch,
				SpatialBlend = 0.85f,
				Position = position,
				MinDistance = minDistance,
				MaxDistance = maxDistance,
				Priority = 128,
				Loop = false,
				Bus = bus,
				CooldownSeconds = -1f,
				MaxConcurrent = 0,
				FollowTimeScale = true
			};
		}
	}

	/// <summary>音频池运行统计（供性能分析与 QA 核查）。</summary>
	public struct ModAudioStats
	{
		public int TotalVoices;
		public int ActiveVoices;
		public int CachedClips;
		public long PlayedCount;
		public long ThrottledCount;
		public long StolenCount;
	}

	/// <summary>
	/// 高性能 Unity 音频 API（面向 Mod 与宿主部件）：
	/// <list type="bullet">
	/// <item>固定上限的 <see cref="AudioSource"/> 对象池，播放路径零 GC、零运行时 AddComponent/Destroy；</item>
	/// <item>内置优先级与声道抢占（voice stealing）、同音色冷却节流与并发上限，防止大载具批量触发爆音；</item>
	/// <item>支持剪辑缓存、同步纯 C# WAV 解码（8/16/24/32-bit PCM &amp; Float）、异步 OGG/MP3/WAV 加载、程序化 PCM 合成；</item>
	/// <item>支持 2D/3D 空间音效、循环声道句柄实时更新、无协程平滑淡出、分类总线音量及倍速音高同步。</item>
	/// </list>
	/// </summary>
	public static class ModAudio
	{
		public const int DefaultMaxVoices = 28;
		public const float DefaultClipCooldown = 0.035f;
		public const int DefaultClipMaxConcurrent = 4;

		private static ModAudioService s_service;

		private static ModAudioService EnsureService()
		{
			if (s_service != null)
			{
				return s_service;
			}
			GameObject go = new GameObject("[ModAudioService]");
			go.hideFlags = HideFlags.DontSave;
			UnityEngine.Object.DontDestroyOnLoad(go);
			s_service = go.AddComponent<ModAudioService>();
			s_service.Initialize(DefaultMaxVoices);
			return s_service;
		}

		// ───────────────────────── 剪辑注册与加载 ─────────────────────────

		public static bool HasClip(string clipId)
		{
			return !string.IsNullOrEmpty(clipId) && s_service != null && s_service.HasClip(clipId);
		}

		public static bool TryGetClip(string clipId, out AudioClip clip)
		{
			clip = null;
			return !string.IsNullOrEmpty(clipId) && s_service != null && s_service.TryGetClip(clipId, out clip);
		}

		/// <summary>直接注册一个已创建的 <see cref="AudioClip"/> 到缓存。</summary>
		public static bool TryRegisterClip(string clipId, AudioClip clip, out string error,
			string ownerId = null, bool takeOwnership = false,
			float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			error = null;
			if (string.IsNullOrEmpty(clipId))
			{
				error = "clipId 不能为空";
				return false;
			}
			if (clip == null)
			{
				error = "AudioClip 为空";
				return false;
			}
			EnsureService().RegisterClip(clipId, clip, ownerId, takeOwnership, defaultCooldown, defaultMaxConcurrent);
			return true;
		}

		/// <summary>从 <see cref="Resources"/> 路径加载并缓存 <see cref="AudioClip"/>。</summary>
		public static bool TryRegisterResourceClip(string clipId, string resourcePath, out string error,
			string ownerId = null, float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			error = null;
			if (string.IsNullOrEmpty(clipId) || string.IsNullOrEmpty(resourcePath))
			{
				error = "clipId 或 resourcePath 不能为空";
				return false;
			}
			ModAudioService service = EnsureService();
			if (service.HasClip(clipId))
			{
				return true;
			}
			AudioClip clip = Resources.Load<AudioClip>(resourcePath);
			if (clip == null)
			{
				error = "Resources 中找不到音频：" + resourcePath;
				return false;
			}
			service.RegisterClip(clipId, clip, ownerId, takeOwnership: false, defaultCooldown, defaultMaxConcurrent);
			return true;
		}

		/// <summary>从浮点 PCM 样本数组创建并缓存 <see cref="AudioClip"/>（零外部文件依赖）。</summary>
		public static bool TryRegisterPcmClip(string clipId, float[] samples, int channels, int frequency,
			out string error, string ownerId = null,
			float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			error = null;
			if (string.IsNullOrEmpty(clipId))
			{
				error = "clipId 不能为空";
				return false;
			}
			if (samples == null || samples.Length == 0 || channels <= 0 || frequency <= 0)
			{
				error = "PCM 参数无效";
				return false;
			}
			int sampleFrames = samples.Length / channels;
			if (sampleFrames <= 0)
			{
				error = "PCM 样本帧数为 0";
				return false;
			}
			AudioClip clip = AudioClip.Create(clipId, sampleFrames, channels, frequency, stream: false);
			if (clip == null || !clip.SetData(samples, 0))
			{
				if (clip != null) UnityEngine.Object.Destroy(clip);
				error = "AudioClip.Create/SetData 失败";
				return false;
			}
			EnsureService().RegisterClip(clipId, clip, ownerId, takeOwnership: true, defaultCooldown, defaultMaxConcurrent);
			return true;
		}

		/// <summary>同步从 Mod 目录加载 WAV 文件（8/16/24/32-bit PCM 或 32-bit IEEE Float）并缓存。</summary>
		public static bool TryLoadWavFromFile(string clipId, string modDirectory, string relativePath,
			out string error, string ownerId = null,
			float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			error = null;
			if (string.IsNullOrEmpty(clipId))
			{
				error = "clipId 不能为空";
				return false;
			}
			byte[] data = ModAssets.ReadBytes(modDirectory, relativePath);
			if (data == null || data.Length == 0)
			{
				error = "无法读取音频文件：" + relativePath;
				return false;
			}
			return TryLoadWavBytes(clipId, data, out error, ownerId, defaultCooldown, defaultMaxConcurrent);
		}

		/// <summary>同步解码 WAV 字节数组并缓存。</summary>
		public static bool TryLoadWavBytes(string clipId, byte[] wavBytes, out string error,
			string ownerId = null, float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			if (!TryDecodeWav(wavBytes, out float[] samples, out int channels, out int frequency, out error))
			{
				return false;
			}
			return TryRegisterPcmClip(clipId, samples, channels, frequency, out error, ownerId, defaultCooldown, defaultMaxConcurrent);
		}

		/// <summary>异步加载本地音频文件（支持 OGG / MP3 / WAV / AIFF）并缓存。</summary>
		public static void LoadClipAsync(string clipId, string modDirectory, string relativePath,
			Action<string, AudioClip, string> onComplete = null, string ownerId = null,
			float defaultCooldown = DefaultClipCooldown, int defaultMaxConcurrent = DefaultClipMaxConcurrent)
		{
			if (string.IsNullOrEmpty(clipId))
			{
				onComplete?.Invoke(clipId, null, "clipId 不能为空");
				return;
			}
			ModAudioService service = EnsureService();
			if (service.TryGetClip(clipId, out AudioClip cached))
			{
				onComplete?.Invoke(clipId, cached, null);
				return;
			}
			string fullPath = Path.IsPathRooted(relativePath ?? string.Empty)
				? relativePath
				: Path.Combine(modDirectory ?? string.Empty, relativePath ?? string.Empty);
			if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
			{
				onComplete?.Invoke(clipId, null, "文件不存在：" + fullPath);
				return;
			}
			// WAV 直接同步解码，避免 UnityWebRequest 延迟与协程开销。
			if (fullPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
			{
				if (TryLoadWavBytes(clipId, File.ReadAllBytes(fullPath), out string wavErr, ownerId, defaultCooldown, defaultMaxConcurrent))
				{
					service.TryGetClip(clipId, out AudioClip wavClip);
					onComplete?.Invoke(clipId, wavClip, null);
					return;
				}
				// 回退到 UnityWebRequest（处理非标准压缩 WAV）。
			}
			service.StartAsyncLoad(clipId, fullPath, ownerId, defaultCooldown, defaultMaxConcurrent, onComplete);
		}

		/// <summary>卸载指定 clipId：停止正在使用它的声道并释放由系统持有的 <see cref="AudioClip"/>。</summary>
		public static bool UnloadClip(string clipId)
		{
			return s_service != null && s_service.UnloadClip(clipId);
		}

		/// <summary>卸载指定 Mod（ownerId）注册的全部剪辑并停止其关联声道（Mod 卸载时调用）。</summary>
		public static int UnloadOwner(string ownerId)
		{
			return s_service != null ? s_service.UnloadOwner(ownerId) : 0;
		}

		// ───────────────────────── 播放与控制 ─────────────────────────

		/// <summary>播放 2D 一次性音效。</summary>
		public static ModAudioHandle Play(string clipId, float volume = 1f, float pitch = 1f, ModAudioBus bus = ModAudioBus.Sfx)
		{
			ModAudioPlayOptions opts = ModAudioPlayOptions.Default2D(volume, pitch, bus);
			return Play(clipId, in opts);
		}

		/// <summary>在世界坐标播放 3D 空间音效。</summary>
		public static ModAudioHandle PlayAt(string clipId, Vector3 worldPosition, float volume = 1f, float pitch = 1f,
			float minDistance = 4f, float maxDistance = 45f, ModAudioBus bus = ModAudioBus.Sfx)
		{
			ModAudioPlayOptions opts = ModAudioPlayOptions.Default3D(worldPosition, volume, pitch, minDistance, maxDistance, bus);
			return Play(clipId, in opts);
		}

		/// <summary>按完整选项播放一次性或循环音效。</summary>
		public static ModAudioHandle Play(string clipId, in ModAudioPlayOptions options)
		{
			if (string.IsNullOrEmpty(clipId) || s_service == null)
			{
				return ModAudioHandle.Invalid;
			}
			return s_service.Play(clipId, in options);
		}

		/// <summary>启动循环音效，返回句柄以便每帧更新位置/音量/音高或在结束时停止。</summary>
		public static ModAudioHandle StartLoop(string clipId, in ModAudioPlayOptions options)
		{
			if (string.IsNullOrEmpty(clipId) || s_service == null)
			{
				return ModAudioHandle.Invalid;
			}
			ModAudioPlayOptions loopOpts = options;
			loopOpts.Loop = true;
			return s_service.Play(clipId, in loopOpts);
		}

		/// <summary>零分配更新运行中声道的世界坐标、音量与音高。</summary>
		public static bool UpdateHandle(ModAudioHandle handle, Vector3 position, float volume, float pitch)
		{
			return s_service != null && s_service.UpdateHandle(handle, position, volume, pitch);
		}

		/// <summary>无协程平滑淡出并停止指定声道。</summary>
		public static bool FadeOutAndStop(ModAudioHandle handle, float fadeSeconds = 0.08f)
		{
			return s_service != null && s_service.FadeOutAndStop(handle, fadeSeconds);
		}

		/// <summary>立即停止指定声道。</summary>
		public static bool Stop(ModAudioHandle handle)
		{
			return s_service != null && s_service.Stop(handle);
		}

		/// <summary>判断句柄对应的声道是否仍在播放。</summary>
		public static bool IsPlaying(ModAudioHandle handle)
		{
			return s_service != null && s_service.IsPlaying(handle);
		}

		/// <summary>停止全部活跃声道（或指定总线下的声道）。</summary>
		public static void StopAll(ModAudioBus? bus = null)
		{
			s_service?.StopAll(bus);
		}

		// ───────────────────────── 总线音量与统计 ─────────────────────────

		public static float GetBusVolume(ModAudioBus bus) => EnsureService().GetBusVolume(bus);
		public static void SetBusVolume(ModAudioBus bus, float volume) => EnsureService().SetBusVolume(bus, volume);
		public static bool IsBusMuted(ModAudioBus bus) => EnsureService().IsBusMuted(bus);
		public static void SetBusMuted(ModAudioBus bus, bool muted) => EnsureService().SetBusMuted(bus, muted);

		/// <summary>配置声道池最大声道数（范围 4..64）。</summary>
		public static void ConfigureMaxVoices(int maxVoices) => EnsureService().ConfigureMaxVoices(maxVoices);

		/// <summary>获取音频池实时统计数据。</summary>
		public static ModAudioStats GetStats()
		{
			return s_service != null ? s_service.GetStats() : default(ModAudioStats);
		}

		// ───────────────────────── 纯 C# RIFF/WAVE 解码器 ─────────────────────────

		internal static bool TryDecodeWav(byte[] data, out float[] samples, out int channels, out int frequency, out string error)
		{
			samples = null;
			channels = 0;
			frequency = 0;
			error = null;
			if (data == null || data.Length < 44)
			{
				error = "WAV 数据过短";
				return false;
			}
			if (data[0] != 'R' || data[1] != 'I' || data[2] != 'F' || data[3] != 'F'
				|| data[8] != 'W' || data[9] != 'A' || data[10] != 'V' || data[11] != 'E')
			{
				error = "不是有效的 RIFF/WAVE 文件头";
				return false;
			}

			int audioFormat = -1;
			int bitsPerSample = 0;
			int dataOffset = -1;
			int dataSize = 0;
			int pos = 12;

			while (pos + 8 <= data.Length)
			{
				uint chunkId = BitConverter.ToUInt32(data, pos);
				int chunkSize = BitConverter.ToInt32(data, pos + 4);
				pos += 8;
				if (chunkSize < 0 || pos + chunkSize > data.Length)
				{
					chunkSize = Math.Max(0, data.Length - pos);
				}

				// "fmt " = 0x20746D66, "data" = 0x61746164
				if (chunkId == 0x20746D66u && chunkSize >= 16)
				{
					audioFormat = BitConverter.ToUInt16(data, pos);
					channels = BitConverter.ToUInt16(data, pos + 2);
					frequency = BitConverter.ToInt32(data, pos + 4);
					bitsPerSample = BitConverter.ToUInt16(data, pos + 14);
					if (audioFormat == 0xFFFE && chunkSize >= 40)
					{
						// WAVE_FORMAT_EXTENSIBLE: SubFormat 前两字节即实际格式码（1=PCM, 3=IEEE Float）
						audioFormat = BitConverter.ToUInt16(data, pos + 24);
					}
				}
				else if (chunkId == 0x61746164u)
				{
					dataOffset = pos;
					dataSize = chunkSize;
					break;
				}

				pos += chunkSize + (chunkSize & 1); // RIFF 块按偶数字节对齐
			}

			if (audioFormat != 1 && audioFormat != 3)
			{
				error = "不支持的 WAV 编码格式：" + audioFormat + "（仅支持 PCM=1 与 IEEE Float=3）";
				return false;
			}
			if (channels <= 0 || frequency <= 0 || dataOffset < 0 || dataSize <= 0)
			{
				error = "WAV 缺少有效的 fmt 或 data 块";
				return false;
			}

			int bytesPerSample = bitsPerSample / 8;
			if (bytesPerSample <= 0)
			{
				error = "WAV 位深无效：" + bitsPerSample;
				return false;
			}
			int totalSamples = dataSize / bytesPerSample;
			if (totalSamples <= 0)
			{
				error = "WAV 样本数为 0";
				return false;
			}

			samples = new float[totalSamples];
			if (audioFormat == 3 && bitsPerSample == 32)
			{
				Buffer.BlockCopy(data, dataOffset, samples, 0, totalSamples * 4);
			}
			else if (audioFormat == 1 && bitsPerSample == 16)
			{
				const float inv = 1f / 32768f;
				int src = dataOffset;
				for (int i = 0; i < totalSamples; i++)
				{
					short v = (short)(data[src] | (data[src + 1] << 8));
					samples[i] = v * inv;
					src += 2;
				}
			}
			else if (audioFormat == 1 && bitsPerSample == 8)
			{
				const float inv = 1f / 128f;
				int src = dataOffset;
				for (int i = 0; i < totalSamples; i++)
				{
					samples[i] = (data[src++] - 128) * inv;
				}
			}
			else if (audioFormat == 1 && bitsPerSample == 24)
			{
				const float inv = 1f / 8388608f;
				int src = dataOffset;
				for (int i = 0; i < totalSamples; i++)
				{
					int v = data[src] | (data[src + 1] << 8) | (data[src + 2] << 16);
					if ((v & 0x800000) != 0) v |= unchecked((int)0xFF000000);
					samples[i] = v * inv;
					src += 3;
				}
			}
			else if (audioFormat == 1 && bitsPerSample == 32)
			{
				const float inv = 1f / 2147483648f;
				int src = dataOffset;
				for (int i = 0; i < totalSamples; i++)
				{
					int v = BitConverter.ToInt32(data, src);
					samples[i] = v * inv;
					src += 4;
				}
			}
			else
			{
				samples = null;
				error = "不支持的 WAV 位深：" + bitsPerSample;
				return false;
			}
			return true;
		}
	}

	/// <summary>
	/// <see cref="ModAudio"/> 的常驻宿主服务：维护声道池、剪辑缓存、总线混音与无协程淡出。
	/// </summary>
	internal sealed class ModAudioService : MonoBehaviour
	{
		private sealed class CachedClip
		{
			public string Id;
			public AudioClip Clip;
			public string OwnerId;
			public bool Owned;
			public float DefaultCooldown;
			public int DefaultMaxConcurrent;
			public float LastPlayedUnscaledTime;
		}

		private struct VoiceSlot
		{
			public AudioSource Source;
			public Transform Transform;
			public uint Generation;
			public string ClipId;
			public ModAudioBus Bus;
			public byte Priority;
			public float BaseVolume;
			public float BasePitch;
			public float StartUnscaledTime;
			public bool Active;
			public bool Loop;
			public bool FollowTimeScale;
			public bool PausedForTimeScale;
			public bool FadingOut;
			public float FadeRate;
			public float FadeFactor;
		}

		private readonly Dictionary<string, CachedClip> m_clips = new Dictionary<string, CachedClip>(StringComparer.OrdinalIgnoreCase);
		private readonly float[] m_busVolumes = { 1f, 1f, 1f, 1f, 1f };
		private readonly bool[] m_busMuted = new bool[5];
		private VoiceSlot[] m_voices = Array.Empty<VoiceSlot>();
		private int m_maxVoices = ModAudio.DefaultMaxVoices;
		private int m_createdVoices;
		private int m_activeCount;
		private uint m_nextGeneration = 1u;
		private long m_playedCount;
		private long m_throttledCount;
		private long m_stolenCount;
		private float m_lastTimeScale = 1f;

		internal void Initialize(int maxVoices)
		{
			m_maxVoices = Mathf.Clamp(maxVoices, 4, 64);
			m_voices = new VoiceSlot[m_maxVoices];
			// 预热 8 个声道，避免首次批量播放产生首帧卡顿。
			int prewarm = Mathf.Min(8, m_maxVoices);
			for (int i = 0; i < prewarm; i++)
			{
				CreateVoice(i);
			}
			m_createdVoices = prewarm;
		}

		internal void ConfigureMaxVoices(int maxVoices)
		{
			int clamped = Mathf.Clamp(maxVoices, 4, 64);
			if (clamped == m_maxVoices) return;
			if (clamped < m_createdVoices)
			{
				for (int i = clamped; i < m_createdVoices; i++)
				{
					ReleaseSlot(i);
					if (m_voices[i].Transform != null)
					{
						Destroy(m_voices[i].Transform.gameObject);
					}
				}
				m_createdVoices = clamped;
			}
			Array.Resize(ref m_voices, clamped);
			m_maxVoices = clamped;
		}

		private void CreateVoice(int index)
		{
			GameObject child = new GameObject("Voice_" + index);
			child.transform.SetParent(transform, worldPositionStays: false);
			AudioSource source = child.AddComponent<AudioSource>();
			source.playOnAwake = false;
			source.loop = false;
			source.rolloffMode = AudioRolloffMode.Logarithmic;
			source.dopplerLevel = 0f;
			source.spatialBlend = 0f;
			m_voices[index].Source = source;
			m_voices[index].Transform = child.transform;
		}

		internal bool HasClip(string clipId) => m_clips.ContainsKey(clipId);

		internal bool TryGetClip(string clipId, out AudioClip clip)
		{
			if (m_clips.TryGetValue(clipId, out CachedClip entry) && entry.Clip != null)
			{
				clip = entry.Clip;
				return true;
			}
			clip = null;
			return false;
		}

		internal void RegisterClip(string clipId, AudioClip clip, string ownerId, bool takeOwnership, float defaultCooldown, int defaultMaxConcurrent)
		{
			if (m_clips.TryGetValue(clipId, out CachedClip existing))
			{
				StopClipVoices(clipId);
				if (existing.Owned && existing.Clip != null && existing.Clip != clip)
				{
					Destroy(existing.Clip);
				}
			}
			m_clips[clipId] = new CachedClip
			{
				Id = clipId,
				Clip = clip,
				OwnerId = ownerId ?? string.Empty,
				Owned = takeOwnership,
				DefaultCooldown = Mathf.Max(0f, defaultCooldown),
				DefaultMaxConcurrent = defaultMaxConcurrent > 0 ? defaultMaxConcurrent : ModAudio.DefaultClipMaxConcurrent,
				LastPlayedUnscaledTime = -999f
			};
		}

		internal bool UnloadClip(string clipId)
		{
			if (string.IsNullOrEmpty(clipId) || !m_clips.TryGetValue(clipId, out CachedClip entry))
			{
				return false;
			}
			StopClipVoices(clipId);
			m_clips.Remove(clipId);
			if (entry.Owned && entry.Clip != null)
			{
				Destroy(entry.Clip);
			}
			return true;
		}

		internal int UnloadOwner(string ownerId)
		{
			if (string.IsNullOrEmpty(ownerId)) return 0;
			List<string> toRemove = null;
			foreach (KeyValuePair<string, CachedClip> kv in m_clips)
			{
				if (string.Equals(kv.Value.OwnerId, ownerId, StringComparison.OrdinalIgnoreCase))
				{
					toRemove ??= new List<string>();
					toRemove.Add(kv.Key);
				}
			}
			if (toRemove == null) return 0;
			for (int i = 0; i < toRemove.Count; i++)
			{
				UnloadClip(toRemove[i]);
			}
			return toRemove.Count;
		}

		internal void StartAsyncLoad(string clipId, string fullPath, string ownerId,
			float defaultCooldown, int defaultMaxConcurrent, Action<string, AudioClip, string> onComplete)
		{
			StartCoroutine(LoadClipRoutine(clipId, fullPath, ownerId, defaultCooldown, defaultMaxConcurrent, onComplete));
		}

		private IEnumerator LoadClipRoutine(string clipId, string fullPath, string ownerId,
			float defaultCooldown, int defaultMaxConcurrent, Action<string, AudioClip, string> onComplete)
		{
			string uri;
			try
			{
				uri = new Uri(Path.GetFullPath(fullPath)).AbsoluteUri;
			}
			catch (Exception ex)
			{
				onComplete?.Invoke(clipId, null, "路径无效：" + ex.Message);
				yield break;
			}

			AudioType type = GuessAudioType(fullPath);
			using (UnityWebRequest request = UnityWebRequestMultimedia.GetAudioClip(uri, type))
			{
				request.timeout = 15;
				yield return request.SendWebRequest();
				if (request.result != UnityWebRequest.Result.Success)
				{
					onComplete?.Invoke(clipId, null, "加载失败：" + request.error);
					yield break;
				}
				AudioClip clip = DownloadHandlerAudioClip.GetContent(request);
				if (clip == null)
				{
					onComplete?.Invoke(clipId, null, "音频解码失败");
					yield break;
				}
				clip.name = clipId;
				RegisterClip(clipId, clip, ownerId, takeOwnership: true, defaultCooldown, defaultMaxConcurrent);
				onComplete?.Invoke(clipId, clip, null);
			}
		}

		internal ModAudioHandle Play(string clipId, in ModAudioPlayOptions options)
		{
			if (!m_clips.TryGetValue(clipId, out CachedClip cached) || cached.Clip == null)
			{
				return ModAudioHandle.Invalid;
			}

			float now = Time.unscaledTime;
			float cooldown = options.CooldownSeconds < 0f ? cached.DefaultCooldown : options.CooldownSeconds;
			if (!options.Loop && cooldown > 0f && (now - cached.LastPlayedUnscaledTime) < cooldown)
			{
				m_throttledCount++;
				return ModAudioHandle.Invalid;
			}

			int maxConcurrent = options.MaxConcurrent > 0 ? options.MaxConcurrent : cached.DefaultMaxConcurrent;
			int sameClipCount = 0;
			int oldestSameSlot = -1;
			float oldestSameTime = float.PositiveInfinity;
			int freeSlot = -1;
			int stealSlot = -1;
			int stealScore = int.MinValue;

			for (int i = 0; i < m_createdVoices; i++)
			{
				ref VoiceSlot slot = ref m_voices[i];
				if (slot.Active)
				{
					// 先懒清理已自然播完的声道，减少误抢占。
					if (!slot.Loop && !slot.PausedForTimeScale && (slot.Source == null || !slot.Source.isPlaying))
					{
						ReleaseSlot(i);
					}
				}
				if (!slot.Active)
				{
					if (freeSlot < 0) freeSlot = i;
					continue;
				}
				if (string.Equals(slot.ClipId, clipId, StringComparison.OrdinalIgnoreCase))
				{
					sameClipCount++;
					if (!slot.Loop && slot.StartUnscaledTime < oldestSameTime)
					{
						oldestSameTime = slot.StartUnscaledTime;
						oldestSameSlot = i;
					}
				}
				// 优先级越低（数值越大）越容易被抢占；不抢占优先级更高的循环声道。
				if (slot.Priority >= options.Priority && (!slot.Loop || slot.Priority > options.Priority))
				{
					int score = (slot.Priority - options.Priority) * 1000
						+ (slot.Loop ? -500 : 0)
						+ (slot.FadingOut ? 400 : 0)
						+ (int)((now - slot.StartUnscaledTime) * 100f);
					if (score > stealScore)
					{
						stealScore = score;
						stealSlot = i;
					}
				}
			}

			int chosen = -1;
			if (sameClipCount >= maxConcurrent)
			{
				if (oldestSameSlot >= 0)
				{
					chosen = oldestSameSlot;
					m_stolenCount++;
				}
				else
				{
					m_throttledCount++;
					return ModAudioHandle.Invalid;
				}
			}
			else if (freeSlot >= 0)
			{
				chosen = freeSlot;
			}
			else if (m_createdVoices < m_maxVoices)
			{
				chosen = m_createdVoices++;
				CreateVoice(chosen);
			}
			else if (stealSlot >= 0)
			{
				chosen = stealSlot;
				m_stolenCount++;
			}
			else
			{
				m_throttledCount++;
				return ModAudioHandle.Invalid;
			}

			if (m_voices[chosen].Active)
			{
				ReleaseSlot(chosen);
			}

			uint generation = m_nextGeneration++;
			if (m_nextGeneration == 0u) m_nextGeneration = 1u;

			ref VoiceSlot target = ref m_voices[chosen];
			AudioSource src = target.Source;
			target.Generation = generation;
			target.ClipId = clipId;
			target.Bus = options.Bus;
			target.Priority = options.Priority;
			target.BaseVolume = Mathf.Clamp01(options.Volume);
			target.BasePitch = Mathf.Clamp(options.Pitch == 0f ? 1f : options.Pitch, -3f, 3f);
			target.StartUnscaledTime = now;
			target.Active = true;
			target.Loop = options.Loop;
			target.FollowTimeScale = options.FollowTimeScale;
			target.PausedForTimeScale = false;
			target.FadingOut = false;
			target.FadeRate = 0f;
			target.FadeFactor = 1f;

			target.Transform.position = options.Position;
			src.clip = cached.Clip;
			src.loop = options.Loop;
			src.priority = options.Priority;
			src.spatialBlend = Mathf.Clamp01(options.SpatialBlend);
			src.minDistance = Mathf.Max(0.1f, options.MinDistance);
			src.maxDistance = Mathf.Max(src.minDistance + 0.1f, options.MaxDistance);
			src.volume = ComputeEffectiveVolume(in target);

			float pitchScale = options.FollowTimeScale ? Mathf.Clamp(Time.timeScale, 0f, 3f) : 1f;
			src.pitch = target.BasePitch * (pitchScale > 0.001f ? pitchScale : 1f);
			src.time = 0f;
			if (options.FollowTimeScale && pitchScale <= 0.001f)
			{
				target.PausedForTimeScale = true;
			}
			else
			{
				src.Play();
			}

			m_activeCount++;
			m_playedCount++;
			cached.LastPlayedUnscaledTime = now;
			return new ModAudioHandle(chosen, generation);
		}

		internal bool UpdateHandle(ModAudioHandle handle, Vector3 position, float volume, float pitch)
		{
			if (!TryGetActiveSlot(handle, out int idx)) return false;
			ref VoiceSlot slot = ref m_voices[idx];
			slot.Transform.position = position;
			slot.BaseVolume = Mathf.Clamp01(volume);
			slot.BasePitch = Mathf.Clamp(pitch == 0f ? 1f : pitch, -3f, 3f);
			slot.Source.volume = ComputeEffectiveVolume(in slot);
			float pitchScale = slot.FollowTimeScale ? Mathf.Clamp(Time.timeScale, 0.01f, 3f) : 1f;
			slot.Source.pitch = slot.BasePitch * pitchScale;
			return true;
		}

		internal bool FadeOutAndStop(ModAudioHandle handle, float fadeSeconds)
		{
			if (!TryGetActiveSlot(handle, out int idx)) return false;
			if (fadeSeconds <= 1E-4f)
			{
				ReleaseSlot(idx);
				return true;
			}
			ref VoiceSlot slot = ref m_voices[idx];
			slot.FadingOut = true;
			slot.FadeRate = 1f / fadeSeconds;
			return true;
		}

		internal bool Stop(ModAudioHandle handle)
		{
			if (!TryGetActiveSlot(handle, out int idx)) return false;
			ReleaseSlot(idx);
			return true;
		}

		internal bool IsPlaying(ModAudioHandle handle)
		{
			if (!TryGetActiveSlot(handle, out int idx)) return false;
			ref VoiceSlot slot = ref m_voices[idx];
			return slot.PausedForTimeScale || (slot.Source != null && slot.Source.isPlaying);
		}

		internal void StopAll(ModAudioBus? bus)
		{
			for (int i = 0; i < m_createdVoices; i++)
			{
				if (!m_voices[i].Active) continue;
				if (bus.HasValue && m_voices[i].Bus != bus.Value) continue;
				ReleaseSlot(i);
			}
		}

		internal float GetBusVolume(ModAudioBus bus) => m_busVolumes[(int)bus];

		internal void SetBusVolume(ModAudioBus bus, float volume)
		{
			m_busVolumes[(int)bus] = Mathf.Clamp01(volume);
			RefreshActiveVolumes();
		}

		internal bool IsBusMuted(ModAudioBus bus) => m_busMuted[(int)bus];

		internal void SetBusMuted(ModAudioBus bus, bool muted)
		{
			m_busMuted[(int)bus] = muted;
			RefreshActiveVolumes();
		}

		internal ModAudioStats GetStats()
		{
			return new ModAudioStats
			{
				TotalVoices = m_createdVoices,
				ActiveVoices = m_activeCount,
				CachedClips = m_clips.Count,
				PlayedCount = m_playedCount,
				ThrottledCount = m_throttledCount,
				StolenCount = m_stolenCount
			};
		}

		private void LateUpdate()
		{
			if (m_activeCount <= 0)
			{
				return;
			}
			float dt = Time.unscaledDeltaTime;
			float timeScale = Time.timeScale;
			bool timeScaleChanged = Mathf.Abs(timeScale - m_lastTimeScale) > 1E-4f;
			m_lastTimeScale = timeScale;

			for (int i = 0; i < m_createdVoices; i++)
			{
				ref VoiceSlot slot = ref m_voices[i];
				if (!slot.Active) continue;
				if (slot.Source == null)
				{
					ReleaseSlot(i);
					continue;
				}

				if (slot.FollowTimeScale)
				{
					if (timeScale <= 0.001f)
					{
						if (!slot.PausedForTimeScale && slot.Source.isPlaying)
						{
							slot.Source.Pause();
							slot.PausedForTimeScale = true;
						}
					}
					else
					{
						if (slot.PausedForTimeScale)
						{
							slot.PausedForTimeScale = false;
							slot.Source.pitch = slot.BasePitch * Mathf.Clamp(timeScale, 0.01f, 3f);
							if (slot.Source.time > 0f) slot.Source.UnPause();
							else slot.Source.Play();
						}
						else if (timeScaleChanged)
						{
							slot.Source.pitch = slot.BasePitch * Mathf.Clamp(timeScale, 0.01f, 3f);
						}
					}
				}

				if (slot.FadingOut)
				{
					slot.FadeFactor -= slot.FadeRate * dt;
					if (slot.FadeFactor <= 0f)
					{
						ReleaseSlot(i);
						continue;
					}
					slot.Source.volume = ComputeEffectiveVolume(in slot);
				}

				if (!slot.Loop && !slot.PausedForTimeScale && !slot.Source.isPlaying)
				{
					ReleaseSlot(i);
				}
			}
		}

		private bool TryGetActiveSlot(ModAudioHandle handle, out int idx)
		{
			idx = handle.SlotIndex;
			if (!handle.IsValid || idx < 0 || idx >= m_createdVoices) return false;
			return m_voices[idx].Active && m_voices[idx].Generation == handle.Generation;
		}

		private float ComputeEffectiveVolume(in VoiceSlot slot)
		{
			if (m_busMuted[(int)ModAudioBus.Master] || m_busMuted[(int)slot.Bus]) return 0f;
			float busScale = slot.Bus == ModAudioBus.Master ? 1f : m_busVolumes[(int)slot.Bus];
			return Mathf.Clamp01(slot.BaseVolume * slot.FadeFactor * m_busVolumes[(int)ModAudioBus.Master] * busScale);
		}

		private void RefreshActiveVolumes()
		{
			for (int i = 0; i < m_createdVoices; i++)
			{
				if (m_voices[i].Active && m_voices[i].Source != null)
				{
					m_voices[i].Source.volume = ComputeEffectiveVolume(in m_voices[i]);
				}
			}
		}

		private void StopClipVoices(string clipId)
		{
			for (int i = 0; i < m_createdVoices; i++)
			{
				if (m_voices[i].Active && string.Equals(m_voices[i].ClipId, clipId, StringComparison.OrdinalIgnoreCase))
				{
					ReleaseSlot(i);
				}
			}
		}

		private void ReleaseSlot(int index)
		{
			ref VoiceSlot slot = ref m_voices[index];
			if (!slot.Active) return;
			if (slot.Source != null)
			{
				slot.Source.Stop();
				slot.Source.clip = null;
			}
			slot.Active = false;
			slot.ClipId = null;
			slot.Generation = 0u;
			slot.FadingOut = false;
			slot.PausedForTimeScale = false;
			m_activeCount = Mathf.Max(0, m_activeCount - 1);
		}

		private static AudioType GuessAudioType(string path)
		{
			if (path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) return AudioType.OGGVORBIS;
			if (path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) return AudioType.WAV;
			if (path.EndsWith(".aif", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".aiff", StringComparison.OrdinalIgnoreCase)) return AudioType.AIFF;
			return AudioType.MPEG;
		}

		private void OnDestroy()
		{
			StopAll(null);
			foreach (KeyValuePair<string, CachedClip> kv in m_clips)
			{
				if (kv.Value.Owned && kv.Value.Clip != null)
				{
					Destroy(kv.Value.Clip);
				}
			}
			m_clips.Clear();
		}
	}
}

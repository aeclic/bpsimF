using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace Bpsim.Workshop
{
	/// <summary>
	/// 工坊服务：常驻单例，负责跑协程、拉取索引、缓存。
	/// 屏上页面（WorkshopInterface）只消费它的 Index / IndexChanged。
	/// </summary>
	public sealed class WorkshopService : MonoBehaviour
	{
		public static WorkshopService Instance { get; private set; }

		/// <summary>当前索引（可能来自本地缓存或远端）。</summary>
		public WorkshopIndex Index { get; private set; }

		public bool Loading { get; private set; }

		/// <summary>上次失败的原因（逐端点记录，便于排查）。</summary>
		public string LastError { get; private set; }

		/// <summary>是否来自本地缓存（true=离线数据）。</summary>
		public bool FromCache { get; private set; }

		private WorkshopIndex m_simIndex;
		private WorkshopIndex m_bpleIndex;
		private bool m_simFromCache;
		private bool m_bpleFromCache;
		private string m_simError;
		private string m_bpleError;
		private bool m_refreshPending;

		internal WorkshopIndex GetCatalog(bool sim, out bool fromCache, out string error)
		{
			fromCache = sim ? m_simFromCache : m_bpleFromCache;
			error = sim ? m_simError : m_bpleError;
			return sim ? m_simIndex : m_bpleIndex;
		}

		public event Action IndexChanged;

		public static WorkshopService Ensure()
		{
			if (Instance != null) return Instance;
			GameObject go = new GameObject("WorkshopService");
			UnityEngine.Object.DontDestroyOnLoad(go);
			return go.AddComponent<WorkshopService>();
		}

		private void Awake()
		{
			Instance = this;
		}

		/// <summary>
		/// 在**常驻对象**上跑协程。
		/// 上传 / 下载 / 删除这类长流程**不能**用页面的 StartCoroutine —— 页面一旦被隐藏或关闭
		/// （`INAppInterface` 会把整个面板 `SetActive(false)`），挂在页面上的协程会被**静默掐断**：
		/// 已经推到仓库的文件留着，后面的"写索引"却没跑完，表现就是"上传了却一直看不到"
		/// （2026-10-06 的 aicpu0516_9225 就是这样丢掉索引条目的）。
		/// </summary>
		public Coroutine Run(IEnumerator routine)
		{
			if (routine == null) return null;
			return StartCoroutine(routine);
		}

		private void OnDestroy()
		{
			if (Instance == this) Instance = null;
		}

		/// <summary>拉取索引；forceRemote=true 时忽略本地缓存。</summary>
		public void LoadIndex(bool forceRemote)
		{
			if (Loading)
			{
				m_refreshPending |= forceRemote;
				return;
			}
			StartCoroutine(LoadRoutine(forceRemote));
		}

		private IEnumerator LoadRoutine(bool forceRemote)
		{
			Loading = true;
			LastError = null;
			m_simError = m_bpleError = null;
			WorkshopPaths.EnsureDirs();

			WorkshopMirrorConfig config = WorkshopMirrorConfig.Load();
			WorkshopIndex nativeCache = ReadCache(WorkshopPaths.IndexCachePath, WorkshopEndpoints.GiteeDefaultRoot);
			WorkshopIndex bpssCache = config.disableGitee ? null
				: ReadCache(WorkshopPaths.BpssIndexCachePath, WorkshopEndpoints.BpssCatalogRoot);
			WorkshopIndex githubCache = config.disableGitHub ? null
				: ReadCache(WorkshopPaths.GitHubIndexCachePath, WorkshopEndpoints.GitHubDefaultRoot);
			if (Index == null && (nativeCache != null || bpssCache != null || githubCache != null))
			{
				SetCatalogs(nativeCache, bpssCache, githubCache);
				m_simFromCache = m_simIndex != null;
				m_bpleFromCache = m_bpleIndex != null;
				FromCache = true;
				if (!forceRemote && (config.disableGitee || bpssCache != null)
					&& (config.disableGitHub || githubCache != null)) Loading = false;
				Raise();
				if (!Loading) yield break;
			}

			var simErrors = new List<string>();
			var bpleErrors = new List<string>();
			WorkshopIndex native = null;
			WorkshopIndex bpss = null;
			WorkshopIndex github = null;
			bool nativeDone = false;
			bool bpssDone = config.disableGitee;
			bool githubDone = config.disableGitHub;
			StartCoroutine(FetchSimCatalog(WorkshopPublishTarget.Bpsim, !config.disableGitee,
				WorkshopEndpoints.Build(config, includeGitHub: false), WorkshopPaths.IndexCachePath, simErrors,
				result => { native = result; nativeDone = true; }));
			if (!githubDone)
			{
				var githubPlan = new WorkshopEndpointPlan();
				WorkshopEndpoints.AddGitHub(githubPlan, config);
				StartCoroutine(FetchSimCatalog(WorkshopPublishTarget.SimGitHub, true, githubPlan, WorkshopPaths.GitHubIndexCachePath, simErrors,
					result => { github = result; githubDone = true; }));
			}
			if (!bpssDone)
			{
				var bpssPlan = new WorkshopEndpointPlan();
				bpssPlan.Add(WorkshopEndpoints.BpssCatalogRoot + "index.json", WorkshopEndpoints.BpssCatalogRoot);
				StartCoroutine(FetchCatalog(bpssPlan, WorkshopPaths.BpssIndexCachePath, bpleErrors,
					result => { bpss = result; bpssDone = true; }));
			}
			yield return new WaitUntil(() => nativeDone && bpssDone && githubDone);

			SetCatalogs(native ?? nativeCache, bpss ?? bpssCache, github ?? githubCache);
			m_simFromCache = native == null && nativeCache != null || github == null && githubCache != null;
			m_bpleFromCache = bpss == null && bpssCache != null;
			m_simError = simErrors.Count > 0 ? string.Join("\n", simErrors) : null;
			m_bpleError = bpleErrors.Count > 0 ? string.Join("\n", bpleErrors) : null;
			FromCache = m_simFromCache || m_bpleFromCache;
			LastError = m_simError ?? m_bpleError;
			bool refreshPending = m_refreshPending;
			m_refreshPending = false;
			Loading = false;
			Raise();
			if (refreshPending) LoadIndex(forceRemote: true);
		}

		private static IEnumerator FetchSimCatalog(WorkshopPublishTarget target, bool readRepositoryApi,
			WorkshopEndpointPlan plan, string cachePath, List<string> errors, Action<WorkshopIndex> done)
		{
			if (readRepositoryApi)
			{
				string text = null;
				yield return WorkshopGiteeApi.ReadIndex((content, sha) => text = content, target);
				WorkshopIndex catalog = string.IsNullOrWhiteSpace(text) ? null : TryParse(text);
				if (catalog != null)
				{
					ApplyBaseRoot(catalog, WorkshopEndpoints.PublishRoot(target));
					TryWriteText(cachePath, JsonConvert.SerializeObject(catalog));
					done(catalog);
					yield break;
				}
			}
			yield return FetchCatalog(plan, cachePath, errors, done);
		}

		private void SetCatalogs(WorkshopIndex native, WorkshopIndex bple, WorkshopIndex github)
		{
			m_simIndex = CombineCatalogs(native, null, github);
			m_bpleIndex = bple;
			Index = CombineCatalogs(native, bple, github);
		}

		private static WorkshopIndex ReadCache(string path, string fallbackRoot)
		{
			string text = TryReadText(path);
			if (string.IsNullOrEmpty(text)) return null;
			WorkshopIndex index = TryParse(text);
			ApplyBaseRoot(index, fallbackRoot);
			return index;
		}

		private static IEnumerator FetchCatalog(WorkshopEndpointPlan plan, string cachePath, List<string> errors,
			Action<WorkshopIndex> done)
		{
			for (int i = 0; i < plan.Count; i++)
			{
				string url = plan.IndexUrls[i];
				string fetchUrl = url + (url.IndexOf('?') >= 0 ? "&" : "?") + "t=" + DateTime.UtcNow.Ticks;
				string text = null;
				yield return Fetch(fetchUrl, result => text = result, errors.Add);
				if (string.IsNullOrEmpty(text)) continue;
				WorkshopIndex index = TryParse(text);
				if (index == null)
				{
					errors.Add(url + " → JSON 解析失败");
					continue;
				}

				ApplyBaseRoot(index, plan.DownloadRoots[i]);
				TryWriteText(cachePath, JsonConvert.SerializeObject(index));
				done(index);
				yield break;
			}
			done(null);
		}

		private static WorkshopIndex CombineCatalogs(WorkshopIndex native, WorkshopIndex bpss, WorkshopIndex github)
		{
			if (native == null && bpss == null && github == null) return null;
			WorkshopIndex first = native ?? github ?? bpss;
			var index = new WorkshopIndex
			{
				schema = first.schema,
				generator = first.generator,
				baseUrl = native?.baseUrl ?? WorkshopEndpoints.GiteeDefaultRoot,
				generatedAt = first.generatedAt
			};
			var simPacks = new Dictionary<string, WorkshopPack>(StringComparer.OrdinalIgnoreCase);
			if (native != null)
			{
				foreach (WorkshopPack pack in native.packs)
				{
					if (pack == null || string.IsNullOrEmpty(pack.id)) continue;
					index.packs.Add(pack);
					simPacks[pack.id] = pack;
				}
			}
			if (github != null)
			{
				foreach (WorkshopPack pack in github.packs)
				{
					if (pack == null || string.IsNullOrEmpty(pack.id)) continue;
					if (simPacks.TryGetValue(pack.id, out WorkshopPack primary))
					{
						if (primary.version == pack.version && !string.IsNullOrEmpty(primary.sha256)
							&& string.Equals(primary.sha256, pack.sha256, StringComparison.OrdinalIgnoreCase)
							&& !string.IsNullOrEmpty(pack.url))
						{
							primary.mirrors ??= new List<string>();
							if (!primary.mirrors.Contains(pack.url)) primary.mirrors.Add(pack.url);
						}
						continue;
					}
					simPacks.Add(pack.id, pack);
					pack.FromSimGitHub = true;
					index.packs.Add(pack);
				}
			}
			if (bpss != null)
			{
				foreach (WorkshopPack pack in bpss.packs)
				{
					if (pack == null || string.IsNullOrEmpty(pack.id)) continue;
					pack.FromBpssCatalog = true;
					index.packs.Add(pack);
				}
			}
			return index;
		}

		private void Raise()
		{
			Action handler = IndexChanged;
			if (handler != null) handler();
		}

		/// <summary>
		/// 把某个包从**当前索引**里摘掉（内存 + 本地缓存），并立即通知界面重画。
		/// 删除内容后调用：即使远端索引还没更新（CDN 缓存 / 限流），列表里也会立刻消失。
		/// </summary>
		public void RemovePack(string id)
		{
			if (string.IsNullOrEmpty(id) || Index == null || Index.packs == null) return;
			int removed = Index.packs.RemoveAll(p => p != null && !p.FromBpssCatalog && p.id == id);
			m_simIndex?.packs.RemoveAll(p => p != null && p.id == id);
			if (removed <= 0) return;
			// 本地缓存也同步一份，免得离线启动时又看到它
			try
			{
				string path = WorkshopPaths.IndexCachePath;
				WorkshopIndex native = ReadCache(path, WorkshopEndpoints.GiteeDefaultRoot);
				if (native != null)
				{
					native.packs.RemoveAll(p => p != null && p.id == id);
					TryWriteText(path, JsonConvert.SerializeObject(native));
				}
			}
			catch { }
			Raise();
		}

		/// <summary>把索引里的相对地址（相对 url、相对 mirrors、封面/头像）补成绝对地址。</summary>
		public static void ApplyBaseRoot(WorkshopIndex idx, string endpointRoot)
		{
			if (idx == null) return;
			string root = !string.IsNullOrEmpty(idx.baseUrl) ? idx.baseUrl : endpointRoot;
			if (string.IsNullOrEmpty(root)) return;
			root = WorkshopEndpoints.Normalize(root);
			idx.baseUrl = root;

			if (idx.packs == null) idx.packs = new List<WorkshopPack>();
			for (int i = 0; i < idx.packs.Count; i++)
			{
				WorkshopPack p = idx.packs[i];
				if (p == null) continue;
				p.CatalogRoot = root;
				p.url = Absolutize(root, p.url);
				if (p.mirrors != null)
				{
					for (int m = 0; m < p.mirrors.Count; m++) p.mirrors[m] = Absolutize(root, p.mirrors[m]);
				}
				p.coverUrl = Absolutize(root, string.IsNullOrEmpty(p.coverUrl) ? p.cover : p.coverUrl);
				p.avatarUrl = Absolutize(root, p.avatarUrl);
			}
		}

		public static string Absolutize(string root, string url)
		{
			if (string.IsNullOrEmpty(url)) return url;
			if (url.StartsWith("http://") || url.StartsWith("https://")) return url;
			return root + url;
		}

		public static WorkshopIndex TryParse(string text)
		{
			try
			{
				WorkshopIndex idx = Newtonsoft.Json.JsonConvert.DeserializeObject<WorkshopIndex>(text);
				if (idx == null) return null;
				if (idx.packs == null) idx.packs = new List<WorkshopPack>();
				return idx;
			}
			catch (Exception e)
			{
				Debug.LogWarning("[Workshop] index.json 解析失败: " + e.Message);
				return null;
			}
		}

		/// <summary>简单的 GET 协程（onOk 拿到正文，onErr 拿到错误文本）。</summary>
		public static IEnumerator Fetch(string url, Action<string> onOk, Action<string> onErr)
		{
			using (UnityWebRequest req = UnityWebRequest.Get(url))
			{
				req.timeout = 20;
				yield return req.SendWebRequest();
				if (req.result == UnityWebRequest.Result.Success)
				{
					if (onOk != null) onOk(req.downloadHandler != null ? req.downloadHandler.text : null);
				}
				else
				{
					if (onErr != null) onErr(url + " → " + req.error);
				}
			}
		}

		/// <summary>GET 二进制（下载包体算 sha256 用；也可当普通 GET 用）。</summary>
		public static IEnumerator FetchBytes(string url, Action<byte[]> onOk, Action<string> onErr)
		{
			using (UnityWebRequest req = UnityWebRequest.Get(url))
			{
				req.timeout = 120;
				using (DownloadHandlerBuffer handler = new DownloadHandlerBuffer())
				{
					req.downloadHandler = handler;
					yield return req.SendWebRequest();
					if (req.result == UnityWebRequest.Result.Success)
					{
						if (onOk != null) onOk(handler.data);
					}
					else
					{
						if (onErr != null) onErr(url + " → " + req.error);
					}
				}
			}
		}

		private static string TryReadText(string path)
		{
			try { return File.Exists(path) ? File.ReadAllText(path) : null; }
			catch { return null; }
		}

		private static void TryWriteText(string path, string text)
		{
			try
			{
				string dir = Path.GetDirectoryName(path);
				if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
				File.WriteAllText(path, text);
			}
			catch
			{
			}
		}
	}
}

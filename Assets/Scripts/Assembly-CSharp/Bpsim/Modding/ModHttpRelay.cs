using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Bpsim.Modding
{
	/// <summary>外置 Mod 通过宿主发起的出站 HTTP 请求。</summary>
	public sealed class ModHttpRequest
	{
		public string Method = "GET";
		public string Url;
		public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		public string ContentType = "application/json";
		public string Body;
		public int TimeoutSeconds = 120;
	}

	/// <summary>外置 Mod 收到的出站 HTTP 响应。</summary>
	public sealed class ModHttpResponse
	{
		public int StatusCode;
		public bool IsSuccess => StatusCode >= 200 && StatusCode < 300;
		public string ContentType;
		public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		public string Body;
		public string Error;
	}

	/// <summary>
	/// 供外置 Mod 使用的宿主受控 HTTP 客户端门面（与 <see cref="ModWebService"/> / <see cref="ModAgentServer"/> 对称）。
	/// 把 <c>System.Net.Http</c> 留在宿主内，从而在不削弱 <c>ModAssemblyScanner</c> 的前提下，
	/// 让 Cowork / Agent 类 Mod 在 PC 与 Android 发行版上都能无 CORS 地访问本地 MCP 服务与 LLM API（含 SSE 流式输出）。
	/// </summary>
	public static class ModHttpRelay
	{
		private const int MaxResponseChars = 8 * 1024 * 1024;

		private static readonly HttpClient s_loopbackClient = CreateClient(useProxy: false);
		private static readonly HttpClient s_externalClient = CreateClient(useProxy: true);

		private static HttpClient CreateClient(bool useProxy)
		{
			HttpClientHandler handler = new HttpClientHandler
			{
				UseProxy = useProxy,
				AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
			};
			return new HttpClient(handler)
			{
				Timeout = Timeout.InfiniteTimeSpan
			};
		}

		/// <summary>发起一次完整 HTTP 请求并返回文本响应（支持 MCP JSON-RPC、REST 与非流式 LLM 调用）。</summary>
		public static async Task<ModHttpResponse> SendAsync(ModEntryPoint owner, ModHttpRequest request, CancellationToken ct = default)
		{
			ModHostResources.CheckOwner(owner);
			if (request == null || string.IsNullOrWhiteSpace(request.Url))
			{
				return new ModHttpResponse { StatusCode = 0, Error = "URL is empty." };
			}
			if (!TryValidateUri(request.Url, out Uri uri, out string err))
			{
				return new ModHttpResponse { StatusCode = 0, Error = err };
			}

			HttpClient client = IsLoopback(uri) ? s_loopbackClient : s_externalClient;
			using (CancellationTokenSource timeoutCts = CreateLinkedTimeout(ct, request.TimeoutSeconds))
			using (HttpRequestMessage msg = BuildMessage(request, uri))
			{
				try
				{
					using (HttpResponseMessage resp = await client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false))
					{
						ModHttpResponse result = ExtractMeta(resp);
						result.Body = await ReadBoundedStringAsync(resp.Content, MaxResponseChars, timeoutCts.Token).ConfigureAwait(false);
						return result;
					}
				}
				catch (OperationCanceledException)
				{
					return new ModHttpResponse { StatusCode = 0, Error = ct.IsCancellationRequested ? "Request cancelled." : "Request timed out." };
				}
				catch (Exception ex)
				{
					return new ModHttpResponse { StatusCode = 0, Error = ex.Message };
				}
			}
		}

		/// <summary>
		/// 发起流式 HTTP 请求（SSE / NDJSON），每读到一行立即回调 <paramref name="onLine"/>。
		/// 非 2xx 响应会读回完整错误体放入 <see cref="ModHttpResponse.Body"/>。
		/// </summary>
		public static async Task<ModHttpResponse> StreamLinesAsync(
			ModEntryPoint owner,
			ModHttpRequest request,
			Action<string> onLine,
			CancellationToken ct = default)
		{
			ModHostResources.CheckOwner(owner);
			if (request == null || string.IsNullOrWhiteSpace(request.Url))
			{
				return new ModHttpResponse { StatusCode = 0, Error = "URL is empty." };
			}
			if (!TryValidateUri(request.Url, out Uri uri, out string err))
			{
				return new ModHttpResponse { StatusCode = 0, Error = err };
			}

			HttpClient client = IsLoopback(uri) ? s_loopbackClient : s_externalClient;
			using (CancellationTokenSource timeoutCts = CreateLinkedTimeout(ct, Math.Max(request.TimeoutSeconds, 180)))
			using (HttpRequestMessage msg = BuildMessage(request, uri))
			{
				try
				{
					using (HttpResponseMessage resp = await client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false))
					{
						ModHttpResponse result = ExtractMeta(resp);
						if (!resp.IsSuccessStatusCode)
						{
							result.Body = await ReadBoundedStringAsync(resp.Content, 256 * 1024, timeoutCts.Token).ConfigureAwait(false);
							return result;
						}

						using (Stream stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
						using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
						using (timeoutCts.Token.Register(() => { try { stream.Dispose(); } catch { } }))
						{
							while (!timeoutCts.IsCancellationRequested)
							{
								string line = await reader.ReadLineAsync().ConfigureAwait(false);
								if (line == null) break;
								try { onLine?.Invoke(line); } catch { }
							}
						}
						return result;
					}
				}
				catch (OperationCanceledException)
				{
					return new ModHttpResponse { StatusCode = 0, Error = ct.IsCancellationRequested ? "Request cancelled." : "Stream timed out." };
				}
				catch (ObjectDisposedException) when (ct.IsCancellationRequested)
				{
					return new ModHttpResponse { StatusCode = 0, Error = "Request cancelled." };
				}
				catch (Exception ex)
				{
					return new ModHttpResponse { StatusCode = 0, Error = ex.Message };
				}
			}
		}

		private static bool TryValidateUri(string url, out Uri uri, out string error)
		{
			error = null;
			if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
			{
				error = "Invalid URL: " + url;
				return false;
			}
			if (!string.Equals(uri.Scheme, "http", StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
			{
				error = "Only http:// and https:// URLs are supported.";
				return false;
			}
			return true;
		}

		private static bool IsLoopback(Uri uri)
		{
			string h = uri.Host;
			return string.Equals(h, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(h, "::1", StringComparison.OrdinalIgnoreCase);
		}

		private static CancellationTokenSource CreateLinkedTimeout(CancellationToken ct, int timeoutSeconds)
		{
			CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
			int sec = timeoutSeconds <= 0 ? 120 : Math.Min(timeoutSeconds, 600);
			cts.CancelAfter(TimeSpan.FromSeconds(sec));
			return cts;
		}

		private static HttpRequestMessage BuildMessage(ModHttpRequest req, Uri uri)
		{
			HttpMethod method = new HttpMethod(string.IsNullOrWhiteSpace(req.Method) ? "GET" : req.Method.Trim().ToUpperInvariant());
			HttpRequestMessage msg = new HttpRequestMessage(method, uri);
			if (req.Body != null && method != HttpMethod.Get && method != HttpMethod.Head)
			{
				string mediaType = string.IsNullOrWhiteSpace(req.ContentType) ? "application/json" : req.ContentType;
				int semi = mediaType.IndexOf(';');
				if (semi > 0) mediaType = mediaType.Substring(0, semi).Trim();
				msg.Content = new StringContent(req.Body, Encoding.UTF8, mediaType);
			}
			if (req.Headers != null)
			{
				foreach (KeyValuePair<string, string> kv in req.Headers)
				{
					if (string.IsNullOrWhiteSpace(kv.Key) || kv.Value == null) continue;
					if (string.Equals(kv.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
					if (!msg.Headers.TryAddWithoutValidation(kv.Key, kv.Value) && msg.Content != null)
					{
						msg.Content.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
					}
				}
			}
			return msg;
		}

		private static ModHttpResponse ExtractMeta(HttpResponseMessage resp)
		{
			ModHttpResponse r = new ModHttpResponse
			{
				StatusCode = (int)resp.StatusCode,
				ContentType = resp.Content?.Headers?.ContentType?.ToString()
			};
			foreach (KeyValuePair<string, IEnumerable<string>> h in resp.Headers)
			{
				r.Headers[h.Key] = string.Join(", ", h.Value);
			}
			if (resp.Content != null)
			{
				foreach (KeyValuePair<string, IEnumerable<string>> h in resp.Content.Headers)
				{
					r.Headers[h.Key] = string.Join(", ", h.Value);
				}
			}
			return r;
		}

		private static async Task<string> ReadBoundedStringAsync(HttpContent content, int maxChars, CancellationToken ct)
		{
			if (content == null) return string.Empty;
			using (Stream stream = await content.ReadAsStreamAsync().ConfigureAwait(false))
			using (StreamReader reader = new StreamReader(stream, Encoding.UTF8))
			using (ct.Register(() => { try { stream.Dispose(); } catch { } }))
			{
				StringBuilder sb = new StringBuilder();
				char[] buf = new char[4096];
				int read;
				while ((read = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0)
				{
					int take = Math.Min(read, maxChars - sb.Length);
					if (take > 0) sb.Append(buf, 0, take);
					if (sb.Length >= maxChars) break;
				}
				return sb.ToString();
			}
		}
	}
}

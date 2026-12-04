using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Bpsim.Modding
{
	/// <summary>
	/// 传给外置 Agent Mod 的标准化 HTTP 请求（由宿主网络层解码后派发到 Unity 主线程）。
	/// </summary>
	public sealed class ModAgentRequest
	{
		public string Method;
		public string RawTarget;
		public string Path;
		public Dictionary<string, string> Query;
		public Dictionary<string, string> Headers;
		public byte[] Body;
		public bool IsLoopbackClient;
		public string Text => Encoding.UTF8.GetString(Body ?? Array.Empty<byte>());
	}

	/// <summary>
	/// 外置 Agent Mod 返回给宿主的 HTTP 响应。
	/// </summary>
	public sealed class ModAgentResponse
	{
		public int Status = 200;
		public string ContentType = "application/json; charset=utf-8";
		public byte[] Body = Array.Empty<byte>();
		public Dictionary<string, string> ExtraHeaders;

		public static ModAgentResponse Json(string json, int status = 200, Dictionary<string, string> extraHeaders = null)
		{
			return new ModAgentResponse
			{
				Status = status,
				ContentType = "application/json; charset=utf-8",
				Body = Encoding.UTF8.GetBytes(json ?? "{}"),
				ExtraHeaders = extraHeaders
			};
		}

		public static ModAgentResponse Empty(int status = 204, Dictionary<string, string> extraHeaders = null)
		{
			return new ModAgentResponse
			{
				Status = status,
				ContentType = "text/plain; charset=utf-8",
				Body = Array.Empty<byte>(),
				ExtraHeaders = extraHeaders
			};
		}
	}

	/// <summary>
	/// 供外置 Agent/MCP Mod 使用的宿主受控 HTTP 传输层（类似 <see cref="ModWebService"/>）。
	/// Socket、鉴权、防跨站与主线程派发留在宿主内，从而无需削弱 <c>ModAssemblyScanner</c>，
	/// 而所有 MCP 协议、工具实现与指令逻辑都留在外置 Mod 中独立更新。
	/// </summary>
	public sealed class ModAgentServer : IDisposable
	{
		private const int MaximumBody = 16 * 1024 * 1024;

		private readonly Func<ModAgentRequest, Task<ModAgentResponse>> m_handler;
		private readonly TcpListener m_listener;
		private readonly CancellationTokenSource m_cancel = new CancellationTokenSource();
		private readonly ConcurrentQueue<Action> m_mainThread = new ConcurrentQueue<Action>();
		private readonly SemaphoreSlim m_connections = new SemaphoreSlim(16);
		private readonly GameObject m_runner;
		private readonly ModAgentDispatcher m_dispatcher;
		private readonly bool m_allowLan;
		private readonly bool m_requireTokenOnLoopback;
		private readonly string m_token;
		private int m_disposed;

		public int Port { get; }
		public bool AllowLan => m_allowLan;
		public bool RequireTokenOnLoopback => m_requireTokenOnLoopback;
		public string Token => m_token;
		public bool IsRunning => Volatile.Read(ref m_disposed) == 0;
		public string LocalOrigin => "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);

		/// <summary>
		/// 为已加载 Mod 启动受控 HTTP/MCP 传输服务，并托管到 <c>ModHostResources</c>（Mod 卸载时自动停止释放）。
		/// </summary>
		public static ModAgentServer Start(
			ModEntryPoint owner,
			int port,
			bool allowLan,
			bool requireTokenOnLoopback,
			string authToken,
			Func<ModAgentRequest, Task<ModAgentResponse>> mainThreadHandler)
		{
			ModHostResources.CheckOwner(owner);
			if (mainThreadHandler == null) throw new ArgumentNullException(nameof(mainThreadHandler));
			int clampedPort = port == 0 ? 0 : Mathf.Clamp(port, 1024, 65535);
			string effectiveToken = string.IsNullOrWhiteSpace(authToken) ? GenerateToken() : authToken.Trim();
			ModAgentServer server = new ModAgentServer(owner.Id, clampedPort, allowLan, requireTokenOnLoopback, effectiveToken, mainThreadHandler);
			return ModHostResources.Own(owner, server);
		}

		public static string GenerateToken()
		{
			byte[] bytes = new byte[24];
			using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
			{
				rng.GetBytes(bytes);
			}
			return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
		}

		public static List<string> GetLanIPv4Addresses()
		{
			List<string> results = new List<string>();
			try
			{
				foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
				{
					if (ni.OperationalStatus != OperationalStatus.Up
						|| ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
					{
						continue;
					}
					foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
					{
						if (addr.Address.AddressFamily == AddressFamily.InterNetwork
							&& !IPAddress.IsLoopback(addr.Address))
						{
							results.Add(addr.Address.ToString());
						}
					}
				}
			}
			catch (Exception)
			{
			}
			return results;
		}

		public void RunCoroutine(IEnumerator routine)
		{
			if (m_dispatcher == null || !IsRunning)
			{
				throw new ObjectDisposedException(nameof(ModAgentServer));
			}
			m_dispatcher.StartCoroutine(routine);
		}

		private ModAgentServer(
			Guid owner,
			int port,
			bool allowLan,
			bool requireTokenOnLoopback,
			string token,
			Func<ModAgentRequest, Task<ModAgentResponse>> handler)
		{
			m_allowLan = allowLan;
			m_requireTokenOnLoopback = requireTokenOnLoopback;
			m_token = token;
			m_handler = handler;

			IPAddress bindAddress = allowLan ? IPAddress.Any : IPAddress.Loopback;
			m_listener = new TcpListener(bindAddress, port);
			if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
			{
				m_listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
			}
			m_listener.Start(32);
			Port = ((IPEndPoint)m_listener.LocalEndpoint).Port;

			m_runner = new GameObject("ModAgentServer_" + owner.ToString("N"));
			UnityEngine.Object.DontDestroyOnLoad(m_runner);
			m_dispatcher = m_runner.AddComponent<ModAgentDispatcher>();
			m_dispatcher.Server = this;
			_ = AcceptLoop();
		}

		internal void Pump()
		{
			for (int i = 0; i < 32 && m_mainThread.TryDequeue(out Action action); i++)
			{
				try
				{
					action();
				}
				catch (Exception ex)
				{
					Debug.LogWarning("[ModAgent] Main-thread action failed: " + ex.Message);
				}
			}
		}

		private Task<ModAgentResponse> DispatchOnMainThread(ModAgentRequest request)
		{
			TaskCompletionSource<ModAgentResponse> tcs = new TaskCompletionSource<ModAgentResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
			m_mainThread.Enqueue(async () =>
			{
				if (!IsRunning)
				{
					tcs.TrySetResult(ModAgentResponse.Json("{\"error\":\"Mod agent server stopped\"}", 503));
					return;
				}
				try
				{
					ModAgentResponse resp = await m_handler(request);
					tcs.TrySetResult(resp ?? ModAgentResponse.Json("{}"));
				}
				catch (Exception ex)
				{
					Debug.LogWarning("[ModAgent] Handler error on " + request.Path + ": " + ex.Message);
					string escaped = ex.Message.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
					tcs.TrySetResult(ModAgentResponse.Json("{\"error\":\"" + escaped + "\"}", 500));
				}
			});
			return WaitWithTimeout(tcs.Task, 120000);
		}

		private async Task<ModAgentResponse> WaitWithTimeout(Task<ModAgentResponse> task, int timeoutMs)
		{
			Task completed = await Task.WhenAny(task, Task.Delay(timeoutMs, m_cancel.Token)).ConfigureAwait(false);
			if (completed != task)
			{
				return ModAgentResponse.Json("{\"error\":\"Main-thread execution timed out\"}", 504);
			}
			return await task.ConfigureAwait(false);
		}

		private async Task AcceptLoop()
		{
			try
			{
				while (IsRunning)
				{
					TcpClient client = await m_listener.AcceptTcpClientAsync().ConfigureAwait(false);
					_ = ServeClient(client);
				}
			}
			catch (ObjectDisposedException)
			{
			}
			catch (SocketException)
			{
			}
			catch (Exception ex)
			{
				if (IsRunning) Debug.LogWarning("[ModAgent] Listener stopped: " + ex.Message);
			}
		}

		private async Task ServeClient(TcpClient client)
		{
			bool admitted = false;
			try
			{
				await m_connections.WaitAsync(m_cancel.Token).ConfigureAwait(false);
				admitted = true;
				using (client)
				using (NetworkStream stream = client.GetStream())
				{
					client.ReceiveTimeout = 30000;
					client.SendTimeout = 30000;
					bool isLoopback = client.Client.RemoteEndPoint is IPEndPoint ep && IPAddress.IsLoopback(ep.Address);
					ModAgentRequest req = await ReadRequest(stream, isLoopback).ConfigureAwait(false);
					if (req == null) return;
					ModAgentResponse resp = await HandleRequest(req).ConfigureAwait(false);
					await WriteResponse(stream, resp).ConfigureAwait(false);
				}
			}
			catch (Exception)
			{
				try { client.Dispose(); } catch { }
			}
			finally
			{
				if (admitted) m_connections.Release();
			}
		}

		private async Task<ModAgentResponse> HandleRequest(ModAgentRequest req)
		{
			if (req.Headers.TryGetValue("Origin", out string origin) && !string.IsNullOrEmpty(origin) && !IsLocalOrigin(origin))
			{
				return ModAgentResponse.Json("{\"error\":\"Cross-origin browser requests are blocked.\"}", 403);
			}
			if (req.IsLoopbackClient && !m_allowLan && req.Headers.TryGetValue("Host", out string hostHeader)
				&& !string.IsNullOrEmpty(hostHeader) && !IsLoopbackHostHeader(hostHeader))
			{
				return ModAgentResponse.Json("{\"error\":\"Invalid Host header for loopback listener.\"}", 403);
			}

			bool isHealth = req.Method == "GET" && (req.Path == "/health" || req.Path == "/");
			if (!isHealth && RequiresAuth(req) && !IsAuthorized(req))
			{
				return ModAgentResponse.Json("{\"error\":\"Authorization required. Pass Authorization: Bearer <token> or X-Agent-Token.\"}", 401);
			}

			return await DispatchOnMainThread(req).ConfigureAwait(false);
		}

		private bool RequiresAuth(ModAgentRequest req)
		{
			if (!req.IsLoopbackClient) return true;
			return m_requireTokenOnLoopback;
		}

		private bool IsAuthorized(ModAgentRequest req)
		{
			if (string.IsNullOrEmpty(m_token)) return false;
			if (req.Headers.TryGetValue("Authorization", out string auth)
				&& auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
				&& ConstantTimeEquals(auth.Substring(7).Trim(), m_token))
			{
				return true;
			}
			if (req.Headers.TryGetValue("X-Agent-Token", out string headerTok)
				&& ConstantTimeEquals(headerTok.Trim(), m_token))
			{
				return true;
			}
			if (req.Query.TryGetValue("token", out string queryTok)
				&& ConstantTimeEquals(queryTok.Trim(), m_token))
			{
				return true;
			}
			return false;
		}

		private static bool ConstantTimeEquals(string a, string b)
		{
			if (a == null || b == null || a.Length != b.Length) return false;
			int diff = 0;
			for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
			return diff == 0;
		}

		private static bool IsLocalOrigin(string origin)
		{
			if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri uri)) return false;
			string host = uri.Host;
			return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
		}

		private static bool IsLoopbackHostHeader(string hostHeader)
		{
			string host = hostHeader;
			int colon = host.LastIndexOf(':');
			if (colon > 0 && !host.EndsWith("]", StringComparison.Ordinal)) host = host.Substring(0, colon);
			host = host.Trim('[', ']');
			return string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
				|| string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);
		}

		private static async Task<ModAgentRequest> ReadRequest(NetworkStream stream, bool isLoopback)
		{
			byte[] headerBytes = await ReadHeaderBytes(stream).ConfigureAwait(false);
			if (headerBytes == null || headerBytes.Length == 0) return null;

			string[] lines = Encoding.ASCII.GetString(headerBytes).Split(new[] { "\r\n" }, StringSplitOptions.None);
			if (lines.Length == 0) return null;
			string[] requestLine = lines[0].Split(' ');
			if (requestLine.Length < 3 || !requestLine[1].StartsWith("/", StringComparison.Ordinal))
			{
				throw new IOException("Invalid HTTP request line.");
			}

			Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			for (int i = 1; i < lines.Length; i++)
			{
				if (string.IsNullOrEmpty(lines[i])) continue;
				int sep = lines[i].IndexOf(':');
				if (sep > 0) headers[lines[i].Substring(0, sep).Trim()] = lines[i].Substring(sep + 1).Trim();
			}

			int contentLength = 0;
			if (headers.TryGetValue("Content-Length", out string lenText)
				&& (!int.TryParse(lenText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength)
					|| contentLength < 0 || contentLength > MaximumBody))
			{
				throw new IOException("Invalid or oversized Content-Length.");
			}

			byte[] body = contentLength > 0 ? new byte[contentLength] : Array.Empty<byte>();
			if (contentLength > 0) await ReadExact(stream, body).ConfigureAwait(false);

			string rawTarget = requestLine[1];
			string path = rawTarget;
			Dictionary<string, string> query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
			int qIdx = rawTarget.IndexOf('?');
			if (qIdx >= 0)
			{
				path = rawTarget.Substring(0, qIdx);
				foreach (string pair in rawTarget.Substring(qIdx + 1).Split('&'))
				{
					if (string.IsNullOrEmpty(pair)) continue;
					int eq = pair.IndexOf('=');
					if (eq >= 0) query[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1));
					else query[Uri.UnescapeDataString(pair)] = string.Empty;
				}
			}

			return new ModAgentRequest
			{
				Method = requestLine[0].ToUpperInvariant(),
				RawTarget = rawTarget,
				Path = path,
				Query = query,
				Headers = headers,
				Body = body,
				IsLoopbackClient = isLoopback
			};
		}

		private static async Task<byte[]> ReadHeaderBytes(NetworkStream stream)
		{
			using (MemoryStream ms = new MemoryStream())
			{
				byte[] buf = new byte[1];
				int state = 0;
				while (ms.Length < 65536)
				{
					int read = await stream.ReadAsync(buf, 0, 1).ConfigureAwait(false);
					if (read <= 0) return ms.Length == 0 ? null : ms.ToArray();
					byte b = buf[0];
					ms.WriteByte(b);
					if (state == 0 && b == '\r') state = 1;
					else if (state == 1 && b == '\n') state = 2;
					else if (state == 2 && b == '\r') state = 3;
					else if (state == 3 && b == '\n') return ms.ToArray();
					else state = (b == '\r') ? 1 : 0;
				}
				throw new IOException("HTTP header too large.");
			}
		}

		private static async Task ReadExact(NetworkStream stream, byte[] buffer)
		{
			int offset = 0;
			while (offset < buffer.Length)
			{
				int read = await stream.ReadAsync(buffer, offset, buffer.Length - offset).ConfigureAwait(false);
				if (read <= 0) throw new EndOfStreamException("Unexpected end of HTTP body.");
				offset += read;
			}
		}

		private static async Task WriteResponse(NetworkStream stream, ModAgentResponse resp)
		{
			string reason = resp.Status switch
			{
				200 => "OK",
				202 => "Accepted",
				204 => "No Content",
				400 => "Bad Request",
				401 => "Unauthorized",
				403 => "Forbidden",
				404 => "Not Found",
				405 => "Method Not Allowed",
				500 => "Internal Server Error",
				503 => "Service Unavailable",
				504 => "Gateway Timeout",
				_ => "Status"
			};
			StringBuilder sb = new StringBuilder();
			sb.Append("HTTP/1.1 ").Append(resp.Status).Append(' ').Append(reason).Append("\r\n");
			sb.Append("Content-Type: ").Append(resp.ContentType ?? "application/json; charset=utf-8").Append("\r\n");
			byte[] body = resp.Body ?? Array.Empty<byte>();
			sb.Append("Content-Length: ").Append(body.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
			sb.Append("Cache-Control: no-store\r\n");
			sb.Append("Connection: close\r\n");
			if (resp.ExtraHeaders != null)
			{
				foreach (KeyValuePair<string, string> kv in resp.ExtraHeaders)
				{
					sb.Append(kv.Key).Append(": ").Append(kv.Value).Append("\r\n");
				}
			}
			sb.Append("\r\n");
			byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
			await stream.WriteAsync(head, 0, head.Length).ConfigureAwait(false);
			if (body.Length > 0) await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
			await stream.FlushAsync().ConfigureAwait(false);
		}

		public void Dispose()
		{
			if (Interlocked.Exchange(ref m_disposed, 1) != 0) return;
			try { m_cancel.Cancel(); } catch { }
			try { m_listener.Stop(); } catch { }
			try { m_cancel.Dispose(); } catch { }
			if (m_runner != null) UnityEngine.Object.Destroy(m_runner);
		}
	}

	internal sealed class ModAgentDispatcher : MonoBehaviour
	{
		internal ModAgentServer Server;

		private void Update()
		{
			Server?.Pump();
		}

		private void OnApplicationQuit()
		{
			Server?.Dispose();
		}
	}
}

using System.Diagnostics.CodeAnalysis;
using Fleck;
using Newtonsoft.Json;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Integrations.Api
{
	internal sealed class WebSocketServer(WebSocketCommandRouter router, SettingsRepository settingsRepo, IAppLogger logger) : IDisposable
	{
		private Fleck.WebSocketServer? _server;
		private readonly WebSocketCommandRouter _router = router;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly IAppLogger _logger = logger;
		private readonly List<IWebSocketConnection> _connections = [];
		private readonly object _connectionsLock = new();

		public bool IsRunning { get; private set; }
		public event EventHandler<string>? ClientConnected;
		public event EventHandler<string>? ClientDisconnected;

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Start()
		{
			if (IsRunning)
			{
				return;
			}

			WebSocketServerSettings settings = _settingsRepo.GetSettings().WebSocketServer;
			string url = $"ws://{settings.Address}:{settings.Port}";

			FleckLog.LogAction = (level, message, ex) =>
			{
				string text = $"[Fleck] {message}";
				switch (level)
				{
					case LogLevel.Debug: _logger.Debug(text); break;
					case LogLevel.Info: _logger.Info(text); break;
					case LogLevel.Warn: _logger.Warn(text); break;
					case LogLevel.Error: _logger.Error(text, ex); break;
					default: break;
				}
			};
			FleckLog.Level = LogLevel.Debug;

			_server = new Fleck.WebSocketServer(url);
			try
			{
				_server.Start(socket =>
				{
					socket.OnOpen = () =>
					{
						lock (_connectionsLock) { _connections.Add(socket); }

						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						string headers = string.Join("; ", info.Headers.Select(h => $"{h.Key}: {h.Value}"));
						_logger.Info($"[WS CONNECT] {info.ClientIpAddress}:{info.ClientPort}  path={info.Path}  host={info.Host}  origin={info.Origin}");
						_logger.Debug($"[WS HEADERS] {headers}");

						ClientConnected?.Invoke(this, info.ClientIpAddress);
					};

					socket.OnClose = () =>
					{
						IWebSocketConnection? removed = null;
						lock (_connectionsLock)
						{
							removed = socket;
							_ = _connections.Remove(socket);
						}
						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						_logger.Info($"[WS DISCONNECT] {info.ClientIpAddress}:{info.ClientPort}  path={info.Path}  remaining={_connections.Count}");
						ClientDisconnected?.Invoke(this, string.Empty);
					};

					socket.OnMessage = async message =>
					{
						_logger.Debug($"[WS RECV] {message}");
						try
						{
							ApiResponse response = await HandleMessageAsync(message).ConfigureAwait(true);
							string json = JsonConvert.SerializeObject(response);
							_logger.Debug($"[WS SEND] {json}");
							_ = socket.Send(json);
						}
						catch (Exception ex)
						{
							_logger.Error($"[WS] Message handler threw for: {message}", ex);
						}
					};

					socket.OnError = ex =>
					{
						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						_logger.Error($"[WS ERROR] {info.ClientIpAddress}:{info.ClientPort} - {ex.GetType().Name}: {ex.Message}", ex);
					};
				});
			}
			catch (Exception ex)
			{
				_server?.Dispose();
				_server = null;
				_logger.Warn($"[WS] Server could not bind to {url}: {ex.Message}. WebSocket commands will be unavailable.");
				return;
			}

			IsRunning = true;
			_logger.Info($"[WS] Server listening on {url}");
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<ApiResponse> HandleMessageAsync(string message)
		{
			BaseRequest request;
			try { request = WebSocketCommandRouter.ParseRequest(message); }
			catch (Exception ex) { _logger.Warn($"[WS] Invalid JSON: {ex.Message}"); return ApiResponse.Err(string.Empty, "Invalid JSON"); }

			return await _router.RouteAsync(request).ConfigureAwait(true);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Broadcast(string message)
		{
			List<IWebSocketConnection> snapshot;
			lock (_connectionsLock) { snapshot = [.. _connections]; }
			foreach (IWebSocketConnection conn in snapshot)
			{
				try
				{
					_logger.Debug($"[WS BROADCAST] {message}");
					_ = conn.Send(message);
				}
				catch (Exception ex)
				{
					_logger.Warn($"[WS] Broadcast failed: {ex.Message}");
				}
			}
		}

		public void Stop()
		{
			if (!IsRunning)
			{
				return;
			}

			List<IWebSocketConnection> snapshot;
			lock (_connectionsLock)
			{
				snapshot = [.. _connections];
				_connections.Clear();
			}
			foreach (IWebSocketConnection c in snapshot)
			{
				c.Close();
			}

			_server?.Dispose();
			_server = null;
			IsRunning = false;
			_logger.Info("[WS] Server stopped.");
		}

		public void Dispose()
		{
			Stop();
		}
	}
}

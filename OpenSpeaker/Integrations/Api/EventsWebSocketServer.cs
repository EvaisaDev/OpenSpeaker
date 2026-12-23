using System.Diagnostics.CodeAnalysis;
using Fleck;
using Newtonsoft.Json;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Integrations.Api
{
	internal sealed class EventsWebSocketServer(WebSocketCommandRouter router, SettingsRepository settingsRepo, IAppLogger logger) : IDisposable
	{
		private Fleck.WebSocketServer? _server;
		private readonly WebSocketCommandRouter _router = router;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly IAppLogger _logger = logger;
		private readonly List<IWebSocketConnection> _connections = [];
		private readonly object _connectionsLock = new();

		public bool IsRunning { get; private set; }

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Start()
		{
			if (IsRunning)
			{
				return;
			}

			EventsWebSocketServerSettings settings = _settingsRepo.GetSettings().EventsWebSocketServer;
			string url = $"ws://{settings.Address}:{settings.Port}";

			_server = new Fleck.WebSocketServer(url);
			try
			{
				_server.Start(socket =>
				{
					socket.OnOpen = () =>
					{
						lock (_connectionsLock) { _connections.Add(socket); }
						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						_logger.Info($"[EVENTS WS CONNECT] {info.ClientIpAddress}:{info.ClientPort}");
					};

					socket.OnClose = () =>
					{
						lock (_connectionsLock) { _ = _connections.Remove(socket); }
						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						_logger.Info($"[EVENTS WS DISCONNECT] {info.ClientIpAddress}:{info.ClientPort}");
					};

					socket.OnMessage = async message =>
					{
						_logger.Debug($"[EVENTS WS RECV] {message}");
						try
						{
							ApiResponse response = await HandleMessageAsync(message).ConfigureAwait(true);
							string json = JsonConvert.SerializeObject(response);
							_logger.Debug($"[EVENTS WS SEND] {json}");
							_ = socket.Send(json);
						}
						catch (Exception ex)
						{
							_logger.Error($"[EVENTS WS] Message handler threw for: {message}", ex);
						}
					};

					socket.OnError = ex =>
					{
						IWebSocketConnectionInfo info = socket.ConnectionInfo;
						_logger.Error($"[EVENTS WS ERROR] {info.ClientIpAddress}:{info.ClientPort} - {ex.GetType().Name}: {ex.Message}", ex);
					};
				});
			}
			catch (Exception ex)
			{
				_server?.Dispose();
				_server = null;
				_logger.Warn($"[EVENTS WS] Server could not bind to {url}: {ex.Message}. Events WebSocket will be unavailable.");
				return;
			}

			IsRunning = true;
			_logger.Info($"[EVENTS WS] Server listening on {url}");
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<ApiResponse> HandleMessageAsync(string message)
		{
			BaseRequest request;
			try { request = WebSocketCommandRouter.ParseRequest(message); }
			catch (Exception ex) { _logger.Warn($"[EVENTS WS] Invalid JSON: {ex.Message}"); return ApiResponse.Err(string.Empty, "Invalid JSON"); }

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
					_ = conn.Send(message);
				}
				catch (Exception ex)
				{
					_logger.Warn($"[EVENTS WS] Broadcast failed: {ex.Message}");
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
			_logger.Info("[EVENTS WS] Server stopped.");
		}

		public void Dispose()
		{
			Stop();
		}
	}
}

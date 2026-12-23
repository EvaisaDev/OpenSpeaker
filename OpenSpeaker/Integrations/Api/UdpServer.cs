using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Core;
using OpenSpeaker.Infrastructure.Logging;
namespace OpenSpeaker.Integrations.Api
{
	internal sealed class UdpServer(UdpCommandRouter router, IAppLogger logger) : IDisposable
	{
		private UdpClient? _client;
		private readonly UdpCommandRouter _router = router;
		private readonly IAppLogger _logger = logger;
		private CancellationTokenSource? _cts;
		private Task? _listenTask;

		public bool IsRunning { get; private set; }

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Start()
		{
			if (IsRunning)
			{
				return;
			}

			try
			{
				_cts = new CancellationTokenSource();
				_client = new UdpClient(new IPEndPoint(IPAddress.Any, Constants.UdpPort));
				IsRunning = true;
				_listenTask = Task.Run(ListenLoop);
				_logger.Info($"UDP server started on port {Constants.UdpPort}");
			}
			catch (Exception ex)
			{
				_logger.Warn($"UDP server could not bind to port {Constants.UdpPort}: {ex.Message}. UDP commands will be unavailable.");
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task ListenLoop()
		{
			while (!_cts!.IsCancellationRequested)
			{
				try
				{
					UdpReceiveResult result = await _client!.ReceiveAsync(_cts.Token).ConfigureAwait(true);
					string json = Encoding.UTF8.GetString(result.Buffer);
					_ = Task.Run(() => HandleAsync(json));
				}
				catch (OperationCanceledException)
				{
					break;
				}
				catch (Exception ex)
				{
					_logger.Error("UDP receive error", ex);
				}
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task HandleAsync(string json)
		{
			try
			{
				JObject obj = JObject.Parse(json);
				string command = obj["command"]?.Value<string>()?.ToLower(CultureInfo.CurrentCulture) ?? string.Empty;

				UdpBaseRequest request = command switch
				{
					"speak" => obj.ToObject<UdpSpeakRequest>()!,
					"events" => obj.ToObject<UdpEventsRequest>()!,
					"reg" => obj.ToObject<UdpRegRequest>()!,
					"set" => obj.ToObject<UdpSetRequest>()!,
					"assign" => obj.ToObject<UdpAssignRequest>()!,
					"profile" => obj.ToObject<UdpProfileRequest>()!,
					_ => obj.ToObject<UdpBaseRequest>()!
				};

				await _router.RouteAsync(request).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				_logger.Error("UDP command error", ex);
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Stop()
		{
			if (!IsRunning)
			{
				return;
			}

			_cts?.Cancel();
			try { _ = (_listenTask?.Wait(TimeSpan.FromSeconds(2))); } catch { }
			_listenTask = null;
			_client?.Close();
			_client?.Dispose();
			_client = null;
			_cts?.Dispose();
			_cts = null;
			IsRunning = false;
			_logger.Info("UDP server stopped.");
		}

		public void Dispose()
		{
			Stop();
		}
	}
}

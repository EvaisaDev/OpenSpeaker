using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Core;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Services;
namespace OpenSpeaker.Integrations.Sync
{
	internal sealed class NetworkSyncService(DatabaseContext db, SettingsRepository settingsRepo, IAppLogger logger) : IDisposable
	{
		private const string DiscoverType = "openspeaker-discover";
		private const string AnnounceType = "openspeaker-instance";
		private const string PullRequest = "OPENSPEAKER-SYNC-PULL/1";
		private const int MaxPayloadBytes = 512 * 1024 * 1024;
		private const int UdpConnReset = -1744830452;

		[SuppressMessage("Reliability", "CA2213", Justification = "The database context is owned by the bootstrapper.")]
		private readonly DatabaseContext _db = db;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly IAppLogger _logger = logger;
		private readonly string _sessionToken = Guid.NewGuid().ToString("N");

		private UdpClient? _discovery;
		[SuppressMessage("Reliability", "CA2213", Justification = "Released by Stop, which Dispose calls.")]
		private TcpListener? _transfer;
		[SuppressMessage("Reliability", "CA2213", Justification = "Cancelled by Stop; tokens may still be observed by in-flight work.")]
		private CancellationTokenSource? _cts;

		public int TransferPort { get; private set; }
		public bool IsRunning { get; private set; }

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Start()
		{
			if (IsRunning)
			{
				return;
			}

			_cts = new CancellationTokenSource();

			try
			{
				_transfer = new TcpListener(IPAddress.Any, 0);
				_transfer.Start();
				TransferPort = ((IPEndPoint)_transfer.LocalEndpoint).Port;
				_ = Task.Run(AcceptLoop);
			}
			catch (Exception ex)
			{
				_logger.Warn($"SYNC :: Transfer listener failed to start: {ex.Message}");
				_transfer = null;
			}

			try
			{
				_discovery = new UdpClient
				{
					ExclusiveAddressUse = false
				};
				_discovery.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
				_discovery.Client.Bind(new IPEndPoint(IPAddress.Any, Constants.SyncDiscoveryPort));
				_discovery.EnableBroadcast = true;
				DisableConnReset(_discovery);
				try { _discovery.JoinMulticastGroup(IPAddress.Parse(Constants.SyncMulticastAddress)); }
				catch (Exception ex) { _logger.Debug($"SYNC :: Multicast join failed: {ex.Message}"); }
				_ = Task.Run(DiscoveryLoop);
			}
			catch (Exception ex)
			{
				_logger.Warn($"SYNC :: Discovery listener failed to bind port {Constants.SyncDiscoveryPort}: {ex.Message}");
				_discovery = null;
			}

			IsRunning = true;
			_logger.Info($"SYNC :: Network sync ready (transfer port {TransferPort})");
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Stop()
		{
			if (!IsRunning)
			{
				return;
			}

			IsRunning = false;
			_cts?.Cancel();
			try { _discovery?.Close(); } catch { }
			try { _transfer?.Stop(); } catch { }
			_discovery = null;
			_transfer = null;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static void DisableConnReset(UdpClient client)
		{
			try { _ = client.Client.IOControl((IOControlCode)UdpConnReset, [0, 0, 0, 0], null); }
			catch { }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task DiscoveryLoop()
		{
			UdpClient client = _discovery!;
			CancellationToken token = _cts!.Token;
			while (!token.IsCancellationRequested)
			{
				try
				{
					UdpReceiveResult result = await client.ReceiveAsync(token).ConfigureAwait(true);
					HandleDiscoveryDatagram(client, result);
				}
				catch (OperationCanceledException) { break; }
				catch (ObjectDisposedException) { break; }
				catch (SocketException) { }
				catch (Exception ex) { _logger.Debug($"SYNC :: Discovery receive error: {ex.Message}"); }
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void HandleDiscoveryDatagram(UdpClient client, UdpReceiveResult result)
		{
			JObject msg;
			try { msg = JObject.Parse(Encoding.UTF8.GetString(result.Buffer)); }
			catch { return; }

			if (msg["type"]?.ToString() != DiscoverType)
			{
				return;
			}

			if (msg["session"]?.ToString() == _sessionToken)
			{
				return;
			}

			if (_transfer == null)
			{
				return;
			}

			AppSettings settings = _settingsRepo.GetSettings();
			string reply = JsonConvert.SerializeObject(new
			{
				type = AnnounceType,
				session = _sessionToken,
				instanceId = settings.InstanceId,
				instanceName = settings.InstanceName,
				version = UpdateService.CurrentVersion,
				port = TransferPort
			});
			byte[] bytes = Encoding.UTF8.GetBytes(reply);
			try { _ = client.Send(bytes, bytes.Length, result.RemoteEndPoint); }
			catch (Exception ex) { _logger.Debug($"SYNC :: Discovery reply failed: {ex.Message}"); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task AcceptLoop()
		{
			TcpListener listener = _transfer!;
			CancellationToken token = _cts!.Token;
			while (!token.IsCancellationRequested)
			{
				TcpClient client;
				try { client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(true); }
				catch (OperationCanceledException) { break; }
				catch (ObjectDisposedException) { break; }
				catch (Exception ex) { _logger.Debug($"SYNC :: Accept error: {ex.Message}"); continue; }
				_ = Task.Run(() => ServeClientAsync(client));
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task ServeClientAsync(TcpClient client)
		{
			using (client)
			{
				try
				{
					client.ReceiveTimeout = 10000;
					NetworkStream stream = client.GetStream();
					string request = await ReadLineAsync(stream).ConfigureAwait(true);
					if (request != PullRequest)
					{
						return;
					}

					string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
					_logger.Info($"SYNC :: Sending database snapshot to {remote}");
					string json = DatabaseSnapshot.Export(_db, UpdateService.CurrentVersion);
					await WriteFramedAsync(stream, json).ConfigureAwait(true);
				}
				catch (Exception ex)
				{
					_logger.Warn($"SYNC :: Failed to serve snapshot: {ex.Message}");
				}
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<List<SyncInstanceInfo>> DiscoverAsync(TimeSpan timeout, CancellationToken cancel = default)
		{
			Dictionary<string, SyncInstanceInfo> found = [];
			using UdpClient probe = new();
			probe.ExclusiveAddressUse = false;
			probe.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
			probe.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
			probe.EnableBroadcast = true;
			probe.MulticastLoopback = true;
			DisableConnReset(probe);

			byte[] request = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new { type = DiscoverType, session = _sessionToken }));
			foreach (IPEndPoint target in DiscoveryTargets())
			{
				try { _ = await probe.SendAsync(request, request.Length, target).ConfigureAwait(true); }
				catch (Exception ex) { _logger.Debug($"SYNC :: Probe to {target} failed: {ex.Message}"); }
			}

			using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancel);
			timeoutCts.CancelAfter(timeout);
			while (!timeoutCts.IsCancellationRequested)
			{
				UdpReceiveResult result;
				try { result = await probe.ReceiveAsync(timeoutCts.Token).ConfigureAwait(true); }
				catch (OperationCanceledException) { break; }
				catch (SocketException) { continue; }

				SyncInstanceInfo? info = ParseAnnounce(result);
				if (info != null && !found.ContainsKey(info.SessionToken))
				{
					found[info.SessionToken] = info;
				}
			}

			return [.. found.Values.OrderBy(i => i.InstanceName, StringComparer.OrdinalIgnoreCase)];
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private SyncInstanceInfo? ParseAnnounce(UdpReceiveResult result)
		{
			try
			{
				JObject msg = JObject.Parse(Encoding.UTF8.GetString(result.Buffer));
				if (msg["type"]?.ToString() != AnnounceType)
				{
					return null;
				}

				string session = msg["session"]?.ToString() ?? string.Empty;
				if (session == _sessionToken)
				{
					return null;
				}

				int port = msg["port"]?.Value<int>() ?? 0;
				return port <= 0
					? null
					: new SyncInstanceInfo(
					session,
					msg["instanceId"]?.ToString() ?? string.Empty,
					msg["instanceName"]?.ToString() ?? "OpenSpeaker",
					msg["version"]?.ToString() ?? string.Empty,
					result.RemoteEndPoint.Address.ToString(),
					port);
			}
			catch { return null; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static IEnumerable<IPEndPoint> DiscoveryTargets()
		{
			List<IPEndPoint> targets =
			[
				new(IPAddress.Broadcast, Constants.SyncDiscoveryPort),
				new(IPAddress.Parse(Constants.SyncMulticastAddress), Constants.SyncDiscoveryPort),
				new(IPAddress.Loopback, Constants.SyncDiscoveryPort)
			];

			try
			{
				foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
				{
					if (nic.OperationalStatus != OperationalStatus.Up)
					{
						continue;
					}

					foreach (UnicastIPAddressInformation addr in nic.GetIPProperties().UnicastAddresses)
					{
						if (addr.Address.AddressFamily != AddressFamily.InterNetwork || addr.IPv4Mask == null)
						{
							continue;
						}

						byte[] ip = addr.Address.GetAddressBytes();
						byte[] mask = addr.IPv4Mask.GetAddressBytes();
						byte[] bc = new byte[4];
						for (int i = 0; i < 4; i++)
						{
							bc[i] = (byte)(ip[i] | ~mask[i]);
						}

						targets.Add(new IPEndPoint(new IPAddress(bc), Constants.SyncDiscoveryPort));
					}
				}
			}
			catch { }

			return targets.DistinctBy(t => t.ToString());
		}

		public static async Task<string> PullAsync(SyncInstanceInfo instance, IProgress<long>? bytesProgress = null, CancellationToken cancel = default)
		{
			using TcpClient client = new();
			await client.ConnectAsync(instance.Host, instance.Port, cancel).ConfigureAwait(true);
			NetworkStream stream = client.GetStream();

			byte[] request = Encoding.UTF8.GetBytes(PullRequest + "\n");
			await stream.WriteAsync(request, cancel).ConfigureAwait(true);
			await stream.FlushAsync(cancel).ConfigureAwait(true);

			return await ReadFramedAsync(stream, bytesProgress, cancel).ConfigureAwait(true);
		}

		private static async Task<string> ReadLineAsync(NetworkStream stream)
		{
			StringBuilder sb = new();
			byte[] buf = new byte[1];
			while (sb.Length < 256)
			{
				int n = await stream.ReadAsync(buf.AsMemory(0, 1)).ConfigureAwait(true);
				if (n == 0)
				{
					break;
				}

				if (buf[0] == (byte)'\n')
				{
					break;
				}

				_ = sb.Append((char)buf[0]);
			}
			return sb.ToString().TrimEnd('\r');
		}

		private static async Task WriteFramedAsync(NetworkStream stream, string json)
		{
			byte[] body = Encoding.UTF8.GetBytes(json);
			byte[] header = new byte[8];
			_ = BitConverter.TryWriteBytes(header, (long)body.Length);
			await stream.WriteAsync(header).ConfigureAwait(true);
			await stream.WriteAsync(body).ConfigureAwait(true);
			await stream.FlushAsync().ConfigureAwait(true);
		}

		private static async Task<string> ReadFramedAsync(NetworkStream stream, IProgress<long>? progress, CancellationToken cancel)
		{
			byte[] header = await ReadExactAsync(stream, 8, cancel).ConfigureAwait(true);
			long length = BitConverter.ToInt64(header);
			if (length is <= 0 or > MaxPayloadBytes)
			{
				throw new InvalidOperationException("Invalid sync payload size.");
			}

			byte[] body = new byte[length];
			int read = 0;
			while (read < length)
			{
				int n = await stream.ReadAsync(body.AsMemory(read, (int)(length - read)), cancel).ConfigureAwait(true);
				if (n == 0)
				{
					throw new EndOfStreamException("Connection closed before the sync payload was fully received.");
				}

				read += n;
				progress?.Report(read);
			}
			return Encoding.UTF8.GetString(body);
		}

		private static async Task<byte[]> ReadExactAsync(NetworkStream stream, int count, CancellationToken cancel)
		{
			byte[] buf = new byte[count];
			int read = 0;
			while (read < count)
			{
				int n = await stream.ReadAsync(buf.AsMemory(read, count - read), cancel).ConfigureAwait(true);
				if (n == 0)
				{
					throw new EndOfStreamException("Connection closed unexpectedly.");
				}

				read += n;
			}
			return buf;
		}

		public void Dispose()
		{
			Stop();
		}
	}
}

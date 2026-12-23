using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using Lua;
using Lua.Runtime;
using Lua.Standard;
using NAudio.Wave;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Integrations.Extensions.Native;
using OpenSpeaker.Integrations.Import;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Infrastructure.Input;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Integrations.Extensions
{
	internal sealed record ExtAuthField(string Key, string Label, string Type);
	internal sealed record ExtSettingField(string Key, string Label, string Type, string Default, string[] Options, string Action = "");
	internal sealed record QueueEntryInfo(string Id, string Text, string Username, string UserId);
	internal sealed record MessageFilterContext(
		string Id,
		string Username,
		string DisplayName,
		string Nickname,
		bool IsSubscriber,
		bool IsMod,
		bool IsVip,
		bool IsBroadcaster,
		bool IsRegular,
		bool IsIgnored,
		bool IsForced,
		bool IsSelf
	);

	internal sealed class LuaExtension : IDisposable
	{
		[SuppressMessage("Reliability", "CA2213", Justification = "Kept alive to preserve existing shutdown behaviour of in-flight Lua callbacks.")]
		private readonly LuaState _state;
		private readonly SemaphoreSlim _stateLock = new(1, 1);
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Net.IPAddress> _hostPins = new(StringComparer.OrdinalIgnoreCase);
		private readonly HttpClient _http;
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<byte[]>> _asyncJobs = new();
		private readonly CancellationTokenSource _disposeCts = new();
		private readonly Dictionary<string, Dictionary<string, string>> _authByEngine = [];
		private readonly List<LuaTtsEngine> _speechEngines = [];
		private List<ExtSettingField> _settingFields = [];
		private Dictionary<string, string> _settingValues = [];
		private Func<string, Task>? _chatSender;
		private Func<string, int, string, Task<bool>>? _timeoutSender;
		private Func<string, Task>? _soundPlayer;
		private Func<List<QueueEntryInfo>>? _getPlayingQueueItems;
		private Func<List<QueueEntryInfo>>? _getQueuedItems;
		private Func<string, bool>? _stopQueueItem;
		private Func<string, bool>? _removeQueueItem;
		private Action<string>? _wsBroadcaster;
		private Func<string, string?>? _storageGetter;
		private Action<string, string>? _storageSetter;
		private Action<string>? _storageDeleter;
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Net.WebSockets.ClientWebSocket> _wsClients = new();
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _statusValues = new();
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string[]> _optionOverrides = new();
		private Action<Dictionary<string, string>>? _settingsSaver;
		private Func<IReadOnlyList<string>>? _aliasLister;
		private KeybindService? _keybinds;
		private IAppLogger? _logger;
		private string _extensionDir = string.Empty;
		private NativeLuaHost? _native;

		public string ExtensionId { get; private set; } = string.Empty;
		public string DisplayName { get; private set; } = string.Empty;
		public string Description { get; private set; } = string.Empty;
		public bool HasMessageFilter { get; private set; }
		public bool HasChatObserver { get; private set; }
		public bool HasUpdate { get; private set; }
		public bool HasWsCommand { get; private set; }
		public bool HasBeforeSpeak { get; private set; }
		public bool HasTransformAudio { get; private set; }
		public bool HasKeybinds => _settingFields.Any(f => f.Type == "keybind");
		public bool NeedsTick => HasUpdate || HasKeybinds;
		public IReadOnlyList<LuaTtsEngine> SpeechEngines => _speechEngines;
		public IReadOnlyList<ExtSettingField> SettingFields => _settingFields;
		public IReadOnlyDictionary<string, string> MigrationVoiceRemap { get; private set; } = new Dictionary<string, string>();
		public IReadOnlyDictionary<string, MigrationEngineConfig> MigrationEngineConfigs { get; private set; } = new Dictionary<string, MigrationEngineConfig>();

		[SuppressMessage("Reliability", "CA2000", Justification = "The handler is owned and disposed by the HttpClient.")]
		private LuaExtension()
		{
			_http = new HttpClient(new SocketsHttpHandler { ConnectCallback = ConnectAsync }) { Timeout = TimeSpan.FromMinutes(5) };
			_state = LuaState.Create();
			_state.OpenStandardLibraries();
		}

		[SuppressMessage("Reliability", "CA2000", Justification = "Ownership passes to the returned NetworkStream; disposed on failure.")]
		private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
		{
			DnsEndPoint endpoint = context.DnsEndPoint;
			System.Net.Sockets.Socket socket = new(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
			try
			{
				if (_hostPins.TryGetValue(endpoint.Host, out IPAddress? ip))
				{
					await socket.ConnectAsync(new System.Net.IPEndPoint(ip, endpoint.Port), ct).ConfigureAwait(true);
				}
				else
				{
					await socket.ConnectAsync(endpoint, ct).ConfigureAwait(true);
				}

				return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
			}
			catch
			{
				socket.Dispose();
				throw;
			}
		}

		public static async Task<LuaExtension> CreateAsync(string luaFilePath, IAppLogger? logger = null)
		{
			LuaExtension ext = new()
			{
				_logger = logger,
				_extensionDir = Path.GetDirectoryName(Path.GetFullPath(luaFilePath)) ?? string.Empty
			};
			ext.RegisterApisOn(ext._state);
			await ext.ConfigurePackagePathAsync().ConfigureAwait(true);
			ext._native = NativeLuaHost.Install(ext._state, ext._extensionDir, logger);
			_ = await ext._state.DoFileAsync(luaFilePath).ConfigureAwait(true);

			LuaValue extFnVal = ext._state.Environment["Extension"];
			if (!extFnVal.TryRead<LuaFunction>(out LuaFunction? extFn))
			{
				throw new InvalidOperationException("Extension missing Extension() function.");
			}

			LuaValue[] results = await ext._state.CallAsync(extFn, []).ConfigureAwait(true);
			if (results.Length == 0 || !results[0].TryRead<LuaTable>(out LuaTable? meta))
			{
				throw new InvalidOperationException("Extension() must return a table.");
			}

			ext.ExtensionId = "ext:" + meta["id"].Read<string>();
			ext.DisplayName = meta["name"].Read<string>();
			_ = meta["description"].TryRead<string>(out string? desc);
			ext.Description = desc ?? string.Empty;
			ext.HasMessageFilter = ext._state.Environment["OnMessage"].TryRead<LuaFunction>(out _);
			ext.HasChatObserver = ext._state.Environment["OnChat"].TryRead<LuaFunction>(out _);
			ext.HasUpdate = ext._state.Environment["OnUpdate"].TryRead<LuaFunction>(out _);
			ext.HasWsCommand = ext._state.Environment["OnWsCommand"].TryRead<LuaFunction>(out _);
			ext.HasBeforeSpeak = ext._state.Environment["OnBeforeSpeak"].TryRead<LuaFunction>(out _);
			ext.HasTransformAudio = ext._state.Environment["OnTransformAudio"].TryRead<LuaFunction>(out _);
			return ext;
		}

		private static string AppDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

		private async Task ConfigurePackagePathAsync()
		{
			string ext = _extensionDir.Replace('\\', '/');
			string app = AppDir.Replace('\\', '/');
			string path = $"{ext}/?.lua;{ext}/?/init.lua;{app}/?.lua;{app}/?/init.lua";
			_ = await _state.DoStringAsync($"package.path = {Quote(path)} .. ';' .. package.path").ConfigureAwait(true);
		}

		private static string Quote(string s)
		{
			return "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
		}

		private string ResolveScriptPath(string name)
		{
			if (Path.IsPathRooted(name))
			{
				return name;
			}

			string local = Path.Combine(_extensionDir, name);
			if (File.Exists(local))
			{
				return local;
			}

			string app = Path.Combine(AppDir, name);
			return File.Exists(app) ? app : local;
		}

		internal void SetSettings(Dictionary<string, string> values)
		{
			_settingValues = new Dictionary<string, string>(values);
		}

		internal void SetSettingsSaver(Action<Dictionary<string, string>>? saver)
		{
			_settingsSaver = saver;
		}

		internal void SetAliasLister(Func<IReadOnlyList<string>>? lister)
		{
			_aliasLister = lister;
		}

		internal IReadOnlyList<string> GetSettingOptions(ExtSettingField field)
		{
			return _optionOverrides.TryGetValue(field.Key, out string[]? opts) ? opts : field.Options;
		}

		internal void SetChatSender(Func<string, Task>? sender)
		{
			_chatSender = sender;
		}

		internal void SetTimeoutSender(Func<string, int, string, Task<bool>>? sender)
		{
			_timeoutSender = sender;
		}

		internal void SetSoundPlayer(Func<string, Task>? player)
		{
			_soundPlayer = player;
		}

		internal void SetGetPlayingQueueItems(Func<List<QueueEntryInfo>>? getter)
		{
			_getPlayingQueueItems = getter;
		}

		internal void SetGetQueuedItems(Func<List<QueueEntryInfo>>? getter)
		{
			_getQueuedItems = getter;
		}

		internal void SetStopQueueItem(Func<string, bool>? fn)
		{
			_stopQueueItem = fn;
		}

		internal void SetRemoveQueueItem(Func<string, bool>? fn)
		{
			_removeQueueItem = fn;
		}

		internal void SetWsBroadcaster(Action<string>? broadcaster)
		{
			_wsBroadcaster = broadcaster;
		}

		internal void SetStorage(Func<string, string?>? getter, Action<string, string>? setter, Action<string>? deleter)
		{
			_storageGetter = getter;
			_storageSetter = setter;
			_storageDeleter = deleter;
		}

		internal void SetKeybinds(KeybindService? keybinds)
		{
			_keybinds = keybinds;
		}

		private KeyChord ResolveKeybind(string? nameOrKey)
		{
			if (string.IsNullOrWhiteSpace(nameOrKey))
			{
				return KeyChord.Empty;
			}

			ExtSettingField? field = _settingFields.FirstOrDefault(f => f.Key == nameOrKey);
			return field is not null
				? KeyNameMap.ResolveChord(GetSettingValue(nameOrKey))
				: KeyNameMap.ResolveChord(nameOrKey);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task UpdateAsync()
		{
			if (!await _stateLock.WaitAsync(0).ConfigureAwait(true))
			{
				return;
			}

			try
			{
				if (!_state.Environment["OnUpdate"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return;
				}

				_ = await _state.CallAsync(fn, []).ConfigureAwait(true);
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] OnUpdate error: {ex.Message}"); }
			finally { _ = _stateLock.Release(); }
		}

		private LuaValue ResolveSetting(ExtSettingField field)
		{
			string raw = _settingValues.TryGetValue(field.Key, out string? v) ? v : field.Default;
			return field.Type == "checkbox"
				? (LuaValue)(raw == "true")
				: field.Type == "number" && double.TryParse(raw, System.Globalization.NumberStyles.Any,
					System.Globalization.CultureInfo.InvariantCulture, out double d)
				? (LuaValue)d
				: (LuaValue)raw;
		}

		internal string GetSettingValue(string key)
		{
			return _settingValues.TryGetValue(key, out string? v) ? v
			: _settingFields.FirstOrDefault(f => f.Key == key)?.Default ?? string.Empty;
		}

		internal string GetStatusValue(string key)
		{
			return _statusValues.TryGetValue(key, out string? v) ? v : string.Empty;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task InvokeSettingActionAsync(string action)
		{
			if (string.IsNullOrEmpty(action))
			{
				return;
			}

			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment[action].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return;
				}

				_ = await _state.CallAsync(fn, []).ConfigureAwait(true);
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] {action} error: {ex.Message}"); }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal static string MaskConfig(string? configJson)
		{
			if (string.IsNullOrEmpty(configJson))
			{
				return "(null)";
			}

			try
			{
				JObject obj = JObject.Parse(configJson);
				return "[" + string.Join(", ", obj.Properties().Select(p => $"{p.Name}={(p.Value.Type is JTokenType.Null || (p.Value.Type is JTokenType.String && string.IsNullOrEmpty(p.Value.Value<string>())) ? "<empty>" : "<set>")}")) + "]";
			}
			catch (Exception)
			{
				return "(unparseable)";
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal void SetAuth(string engineId, string configJson)
		{
			_logger?.Info($"[{ExtensionId}] SetAuth called: engineId={engineId} config={MaskConfig(configJson)}");
			if (string.IsNullOrEmpty(configJson) || configJson == "{}")
			{
				_logger?.Warn($"[{ExtensionId}] SetAuth: config is empty or default '{{}}', skipping, auth will NOT be set for {engineId}");
				return;
			}
			try
			{
				JObject obj = JObject.Parse(configJson);
				_authByEngine[engineId] = obj.Properties()
					.ToDictionary(p => p.Name, p => p.Value.Value<string>() ?? string.Empty);
				_logger?.Info($"[{ExtensionId}] SetAuth: stored {_authByEngine[engineId].Count} keys for {engineId}: [{string.Join(", ", _authByEngine[engineId].Select(kv => $"{kv.Key}={(!string.IsNullOrEmpty(kv.Value) ? "<set>" : "<empty>")}"))}]");
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] SetAuth parse error: {ex.Message}"); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task<AudioData> SynthesizeAsync(string engineId, string text, string voiceId)
		{
			if (string.IsNullOrWhiteSpace(text))
			{
				return AudioData.Empty;
			}

			LuaValue result = LuaValue.Nil;
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["GenerateSpeech"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return AudioData.Empty;
				}

				string luaId = StripPrefix(engineId);
				LuaValue[] results = await _state.CallAsync(fn, [luaId, voiceId, text, LuaValue.Nil]).ConfigureAwait(true);
				result = results.Length > 0 ? results[0] : LuaValue.Nil;
			}
			catch (Exception ex)
			{
				_logger?.Error($"[{ExtensionId}] GenerateSpeech error: {ex.Message}");
				return AudioData.Empty;
			}
			finally
			{
				_ = _stateLock.Release();
			}

			return await ResolveAudioResultAsync(result).ConfigureAwait(true);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<AudioData> ResolveAudioResultAsync(LuaValue result)
		{
			if (result.TryRead<LuaTable>(out LuaTable? table) &&
				table["async_job"].TryRead<string>(out string? jobId) &&
				_asyncJobs.TryRemove(jobId, out Task<byte[]>? jobTask))
			{
				_ = table["format"].TryRead<string>(out string? fmt);
				try
				{
					byte[] bytes = await jobTask.ConfigureAwait(true);
					return await ToAudioDataAsync(bytes, fmt ?? "mp3").ConfigureAwait(true);
				}
				catch (Exception ex)
				{
					_logger?.Error($"[{ExtensionId}] Async job error: {ex.Message}");
					return AudioData.Empty;
				}
			}

			try { return await ProcessReturnAsync(result).ConfigureAwait(true); }
			catch (Exception ex)
			{
				_logger?.Error($"[{ExtensionId}] Audio result error: {ex.Message}");
				return AudioData.Empty;
			}
		}

		internal async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync(string engineId)
		{
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try { return await GetVoicesInternalAsync(engineId).ConfigureAwait(true); }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<IReadOnlyList<VoiceInfo>> GetVoicesInternalAsync(string engineId)
		{
			if (!_state.Environment["GetVoices"].TryRead<LuaFunction>(out LuaFunction? fn))
			{
				_logger?.Warn($"[{ExtensionId}] GetVoices function not found in script");
				return [];
			}
			string luaId = StripPrefix(engineId);
			try
			{
				LuaValue[] results = await _state.CallAsync(fn, [luaId]).ConfigureAwait(true);
				if (results.Length == 0)
				{
					_logger?.Warn($"[{ExtensionId}] GetVoices returned no values");
					return [];
				}
				if (!results[0].TryRead<LuaTable>(out LuaTable? table))
				{
					_logger?.Warn($"[{ExtensionId}] GetVoices returned {results[0]} instead of a table");
					return [];
				}
				if (table.ArrayLength == 0)
				{
					_logger?.Warn($"[{ExtensionId}] GetVoices returned an empty table");
					return [];
				}

				List<VoiceInfo> list = [];
				for (int i = 1; i <= table.ArrayLength; i++)
				{
					if (!table[i].TryRead<LuaTable>(out LuaTable? entry))
					{
						continue;
					}

					if (!entry["id"].TryRead<string>(out string? id) || !entry["name"].TryRead<string>(out string? name))
					{
						continue;
					}

					_ = entry["locale"].TryRead<string>(out string? locale);
					_ = entry["gender"].TryRead<string>(out string? gender);
					list.Add(new VoiceInfo
					{
						Id = id,
						Name = name,
						Locale = locale ?? string.Empty,
						Gender = gender ?? string.Empty,
						EngineId = engineId
					});
				}
				return list;
			}
			catch (Exception ex)
			{
				_logger?.Error($"[{ExtensionId}] GetVoices error: {ex.Message}");
				return [];
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task ObserveMessageAsync(MessageFilterContext ctx, string message)
		{
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["OnChat"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return;
				}

				_ = await _state.CallAsync(fn, [BuildUserTable(ctx), message]).ConfigureAwait(true);
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] OnChat error: {ex.Message}"); }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task<string> ProcessMessageAsync(MessageFilterContext ctx, string message)
		{
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["OnMessage"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return message;
				}

				LuaTable userTable = BuildUserTable(ctx);
				LuaValue[] results = await _state.CallAsync(fn, [userTable, message]).ConfigureAwait(true);
				return results.Length > 0 && results[0].TryRead<string>(out string? modified) ? modified : message;
			}
			catch { return message; }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task<JToken?> HandleWsCommandAsync(string command, JObject data)
		{
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["OnWsCommand"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return null;
				}

				LuaValue dataTable = ObjectToLua(data);
				LuaValue[] results = await _state.CallAsync(fn, [command, dataTable]).ConfigureAwait(true);
				return results.Length == 0 || !results[0].TryRead<LuaTable>(out LuaTable? resultTable) ? null : LuaTableToJson(resultTable);
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] OnWsCommand error: {ex.Message}"); return null; }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task<string?> InvokeBeforeSpeakAsync(string userId, string username, string audioBase64Wav)
		{
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["OnBeforeSpeak"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return null;
				}

				LuaTable userTable = new();
				userTable["id"] = userId;
				userTable["username"] = username;
				LuaValue[] results = await _state.CallAsync(fn, [userTable, audioBase64Wav]).ConfigureAwait(true);
				return results.Length > 0 && results[0].TryRead<string>(out string? action) ? action : null;
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] OnBeforeSpeak error: {ex.Message}"); return null; }
			finally { _ = _stateLock.Release(); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal async Task<AudioData?> InvokeTransformAudioAsync(string userId, string username, string alias, AudioData audio)
		{
			LuaValue result;
			await _stateLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (!_state.Environment["OnTransformAudio"].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return null;
				}

				LuaTable userTable = new();
				userTable["id"] = userId;
				userTable["username"] = username;
				userTable["alias"] = alias;
				LuaValue[] results = await _state.CallAsync(fn, [userTable, audio.ToWavBase64()]).ConfigureAwait(true);
				result = results.Length > 0 ? results[0] : LuaValue.Nil;
			}
			catch (Exception ex) { _logger?.Error($"[{ExtensionId}] OnTransformAudio error: {ex.Message}"); return null; }
			finally { _ = _stateLock.Release(); }

			if (result.Type == LuaValueType.Nil)
			{
				return null;
			}

			AudioData transformed = await ResolveAudioResultAsync(result).ConfigureAwait(true);
			return transformed.IsEmpty ? null : transformed;
		}

		private static LuaTable BuildUserTable(MessageFilterContext ctx)
		{
			LuaTable t = new();
			t["id"] = ctx.Id;
			t["username"] = ctx.Username;
			t["display_name"] = ctx.DisplayName;
			t["nickname"] = ctx.Nickname;
			t["is_subscriber"] = ctx.IsSubscriber;
			t["is_mod"] = ctx.IsMod;
			t["is_vip"] = ctx.IsVip;
			t["is_broadcaster"] = ctx.IsBroadcaster;
			t["is_regular"] = ctx.IsRegular;
			t["is_ignored"] = ctx.IsIgnored;
			t["is_forced"] = ctx.IsForced;
			t["is_self"] = ctx.IsSelf;
			return t;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void RegisterApisOn(LuaState state)
		{
			LuaTable httpTable = new();
			httpTable["get"] = new LuaFunction(async (ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				LuaTable? headers = GetOptionalTable(ctx, 1);
				LuaTable result = await HttpGetAsync(url, headers, ct).ConfigureAwait(true);
				return ctx.Return(result);
			});
			httpTable["post"] = new LuaFunction(async (ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				string body = ctx.GetArgument<string>(1);
				string contentType = ctx.HasArgument(2) ? ctx.GetArgument<string>(2) : "application/json";
				LuaTable? headers = GetOptionalTable(ctx, 3);
				LuaTable result = await HttpPostAsync(url, body, contentType, headers, ct).ConfigureAwait(true);
				return ctx.Return(result);
			});
			httpTable["get_bytes"] = new LuaFunction(async (ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				LuaTable? headers = GetOptionalTable(ctx, 1);
				LuaTable result = await HttpGetBytesAsync(url, headers, ct).ConfigureAwait(true);
				return ctx.Return(result);
			});
			httpTable["post_bytes"] = new LuaFunction(async (ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				string body = ctx.GetArgument<string>(1);
				string contentType = ctx.HasArgument(2) ? ctx.GetArgument<string>(2) : "application/json";
				LuaTable? headers = GetOptionalTable(ctx, 3);
				LuaTable result = await HttpPostBytesAsync(url, body, contentType, headers, ct).ConfigureAwait(true);
				return ctx.Return(result);
			});
			httpTable["get_bytes_async"] = new LuaFunction((ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				LuaTable? headers = GetOptionalTable(ctx, 1);
				string jobId = Guid.NewGuid().ToString("N");
				_asyncJobs[jobId] = HttpGetBytesRawAsync(url, headers, _disposeCts.Token);
				return new(ctx.Return(jobId));
			});
			httpTable["post_bytes_async"] = new LuaFunction((ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				string body = ctx.GetArgument<string>(1);
				string contentType = ctx.HasArgument(2) ? ctx.GetArgument<string>(2) : "application/json";
				LuaTable? headers = GetOptionalTable(ctx, 3);
				string jobId = Guid.NewGuid().ToString("N");
				_asyncJobs[jobId] = HttpPostBytesRawAsync(url, body, contentType, headers, _disposeCts.Token);
				return new(ctx.Return(jobId));
			});
			httpTable["pin"] = new LuaFunction((ctx, ct) =>
			{
				string host = ctx.GetArgument<string>(0).Trim();
				LuaValue address = ctx.HasArgument(1) ? ctx.GetArgument<LuaValue>(1) : LuaValue.Nil;
				if (address.TryRead<string>(out string? ipText) && !string.IsNullOrWhiteSpace(ipText))
				{
					if (!System.Net.IPAddress.TryParse(ipText.Trim(), out IPAddress? ip))
					{
						throw new ArgumentException($"http.pin: '{ipText}' is not an IP address");
					}

					_hostPins[host] = ip;
				}
				else
				{
					_ = _hostPins.TryRemove(host, out _);
				}
				return new(ctx.Return());
			});
			state.Environment["http"] = httpTable;

			LuaTable jsonTable = new();
			jsonTable["parse"] = new LuaFunction((ctx, ct) =>
			{
				string str = ctx.GetArgument<string>(0);
				try { return new(ctx.Return(JsonToLua(JToken.Parse(str)))); }
				catch { return new(ctx.Return(LuaValue.Nil)); }
			});
			jsonTable["stringify"] = new LuaFunction((ctx, ct) =>
			{
				LuaValue val = ctx.GetArgument<LuaValue>(0);
				try { return new(ctx.Return(LuaToJson(val).ToString(Newtonsoft.Json.Formatting.None))); }
				catch { return new(ctx.Return("null")); }
			});
			state.Environment["json"] = jsonTable;

			LuaTable b64Table = new();
			b64Table["encode"] = new LuaFunction((ctx, ct) =>
			{
				string s = ctx.GetArgument<string>(0);
				return new(ctx.Return(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))));
			});
			b64Table["decode"] = new LuaFunction((ctx, ct) =>
			{
				string s = ctx.GetArgument<string>(0);
				try { return new(ctx.Return(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(s)))); }
				catch { return new(ctx.Return(string.Empty)); }
			});
			state.Environment["base64"] = b64Table;

			LuaTable chatTable = new();
			chatTable["send"] = new LuaFunction(async (ctx, ct) =>
			{
				string message = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Func<string, Task>? sender = _chatSender;
				if (sender is not null && !string.IsNullOrWhiteSpace(message))
				{
					try { await sender(message).ConfigureAwait(true); }
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] chat.send error: {ex.Message}"); }
				}
				return ctx.Return();
			});
			chatTable["timeout"] = new LuaFunction(async (ctx, ct) =>
			{
				string userId = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				int seconds = ctx.HasArgument(1) ? (int)ctx.GetArgument<double>(1) : 0;
				string reason = ctx.HasArgument(2) ? ctx.GetArgument<string>(2) : string.Empty;
				Func<string, int, string, Task<bool>>? sender = _timeoutSender;
				bool ok = false;
				if (sender is not null && !string.IsNullOrWhiteSpace(userId) && seconds > 0)
				{
					try { ok = await sender(userId, seconds, reason).ConfigureAwait(true); }
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] chat.timeout error: {ex.Message}"); }
				}
				return ctx.Return(ok);
			});
			state.Environment["chat"] = chatTable;

			LuaTable soundTable = new();
			soundTable["play"] = new LuaFunction(async (ctx, ct) =>
			{
				string path = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Func<string, Task>? player = _soundPlayer;
				if (player is not null && !string.IsNullOrWhiteSpace(path))
				{
					string resolved = ResolveScriptPath(path);
					try { await player(resolved).ConfigureAwait(true); }
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] sound.play error: {ex.Message}"); }
				}
				return ctx.Return();
			});
			state.Environment["sound"] = soundTable;

			LuaTable queueTable = new();
			queueTable["playing"] = new LuaFunction((ctx, ct) =>
			{
				try { return new(ctx.Return(ToQueueArray(_getPlayingQueueItems?.Invoke()))); }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] queue.playing error: {ex.Message}"); return new(ctx.Return(new LuaTable())); }
			});
			queueTable["list"] = new LuaFunction((ctx, ct) =>
			{
				try { return new(ctx.Return(ToQueueArray(_getQueuedItems?.Invoke()))); }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] queue.list error: {ex.Message}"); return new(ctx.Return(new LuaTable())); }
			});
			queueTable["stop"] = new LuaFunction((ctx, ct) =>
			{
				string id = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Func<string, bool>? fn = _stopQueueItem;
				bool ok = false;
				if (fn is not null && !string.IsNullOrWhiteSpace(id))
				{
					try { ok = fn(id); }
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] queue.stop error: {ex.Message}"); }
				}
				return new(ctx.Return(ok));
			});
			queueTable["remove"] = new LuaFunction((ctx, ct) =>
			{
				string id = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Func<string, bool>? fn = _removeQueueItem;
				bool ok = false;
				if (fn is not null && !string.IsNullOrWhiteSpace(id))
				{
					try { ok = fn(id); }
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] queue.remove error: {ex.Message}"); }
				}
				return new(ctx.Return(ok));
			});
			state.Environment["queue"] = queueTable;

			LuaTable wsTable = new();
			wsTable["broadcast"] = new LuaFunction((ctx, ct) =>
			{
				string type = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				LuaTable? data = ctx.HasArgument(1) && ctx.GetArgument<LuaValue>(1).TryRead<LuaTable>(out LuaTable? dataTable) ? dataTable : null;
				Action<string>? broadcaster = _wsBroadcaster;
				if (broadcaster is not null && !string.IsNullOrWhiteSpace(type))
				{
					try
					{
						JObject payload = new()
						{
							["timeStamp"] = DateTime.Now.ToString("O"),
							["event"] = new JObject { ["source"] = "Extension", ["type"] = type },
							["data"] = data is not null ? LuaTableToJson(data) : new JObject()
						};
						broadcaster(payload.ToString(Newtonsoft.Json.Formatting.None));
					}
					catch (Exception ex) { _logger?.Error($"[{ExtensionId}] ws.broadcast error: {ex.Message}"); }
				}
				return new(ctx.Return());
			});
			state.Environment["ws"] = wsTable;

			LuaTable wsClientTable = new();
			wsClientTable["connect"] = new LuaFunction(async (ctx, ct) =>
			{
				string url = ctx.GetArgument<string>(0);
				string handle = Guid.NewGuid().ToString("N");
				try
				{
					ClientWebSocket client = new();
					await client.ConnectAsync(new Uri(url), _disposeCts.Token).ConfigureAwait(true);
					_wsClients[handle] = client;
					return ctx.Return(handle);
				}
				catch (Exception ex)
				{
					_logger?.Error($"[{ExtensionId}] wsclient.connect error: {ex.Message}");
					return ctx.Return(LuaValue.Nil, ex.Message);
				}
			});
			wsClientTable["is_connected"] = new LuaFunction((ctx, ct) =>
			{
				string handle = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				bool connected = _wsClients.TryGetValue(handle, out ClientWebSocket? client) && client.State == System.Net.WebSockets.WebSocketState.Open;
				return new(ctx.Return(connected));
			});
			wsClientTable["send"] = new LuaFunction(async (ctx, ct) =>
			{
				string handle = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				string message = ctx.HasArgument(1) ? ctx.GetArgument<string>(1) : string.Empty;
				if (!_wsClients.TryGetValue(handle, out ClientWebSocket? client) || client.State != System.Net.WebSockets.WebSocketState.Open)
				{
					return ctx.Return(false);
				}

				try
				{
					byte[] bytes = System.Text.Encoding.UTF8.GetBytes(message);
					await client.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, _disposeCts.Token).ConfigureAwait(true);
					return ctx.Return(true);
				}
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] wsclient.send error: {ex.Message}"); return ctx.Return(false); }
			});
			wsClientTable["request"] = new LuaFunction(async (ctx, ct) =>
			{
				string handle = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				string message = ctx.HasArgument(1) ? ctx.GetArgument<string>(1) : string.Empty;
				int timeoutMs = ctx.HasArgument(2) ? (int)ctx.GetArgument<double>(2) : 2000;
				if (!_wsClients.TryGetValue(handle, out ClientWebSocket? client) || client.State != System.Net.WebSockets.WebSocketState.Open)
				{
					return ctx.Return(LuaValue.Nil, "not connected");
				}

				try
				{
					byte[] bytes = System.Text.Encoding.UTF8.GetBytes(message);
					await client.SendAsync(bytes, System.Net.WebSockets.WebSocketMessageType.Text, true, _disposeCts.Token).ConfigureAwait(true);

					using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
					timeoutCts.CancelAfter(timeoutMs);
					byte[] buffer = new byte[8192];
					using MemoryStream ms = new();
					System.Net.WebSockets.WebSocketReceiveResult result;
					do
					{
						result = await client.ReceiveAsync(buffer, timeoutCts.Token).ConfigureAwait(true);
						await ms.WriteAsync(buffer.AsMemory(0, result.Count), CancellationToken.None).ConfigureAwait(true);
					} while (!result.EndOfMessage);

					return ctx.Return(System.Text.Encoding.UTF8.GetString(ms.ToArray()));
				}
				catch (OperationCanceledException) { return ctx.Return(LuaValue.Nil, "timeout"); }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] wsclient.request error: {ex.Message}"); return ctx.Return(LuaValue.Nil, ex.Message); }
			});
			wsClientTable["close"] = new LuaFunction(async (ctx, ct) =>
			{
				string handle = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				if (_wsClients.TryRemove(handle, out ClientWebSocket? client))
				{
					try { await client.CloseAsync(System.Net.WebSockets.WebSocketCloseStatus.NormalClosure, "closed", CancellationToken.None).ConfigureAwait(true); }
					catch { }
					client.Dispose();
				}
				return ctx.Return();
			});
			state.Environment["wsclient"] = wsClientTable;

			LuaTable storageTable = new();
			storageTable["get"] = new LuaFunction((ctx, ct) =>
			{
				string key = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Func<string, string?>? getter = _storageGetter;
				if (getter is null || string.IsNullOrWhiteSpace(key))
				{
					return new(ctx.Return(LuaValue.Nil));
				}

				try
				{
					string? raw = getter(key);
					return new(ctx.Return(raw is null ? LuaValue.Nil : JsonToLua(JToken.Parse(raw))));
				}
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] storage.get error: {ex.Message}"); return new(ctx.Return(LuaValue.Nil)); }
			});
			storageTable["set"] = new LuaFunction((ctx, ct) =>
			{
				string key = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Action<string, string>? setter = _storageSetter;
				if (setter is null || string.IsNullOrWhiteSpace(key) || !ctx.HasArgument(1))
				{
					return new(ctx.Return(false));
				}

				try
				{
					string json = LuaToJson(ctx.GetArgument<LuaValue>(1)).ToString(Newtonsoft.Json.Formatting.None);
					setter(key, json);
					return new(ctx.Return(true));
				}
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] storage.set error: {ex.Message}"); return new(ctx.Return(false)); }
			});
			storageTable["delete"] = new LuaFunction((ctx, ct) =>
			{
				string key = ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : string.Empty;
				Action<string>? deleter = _storageDeleter;
				if (deleter is null || string.IsNullOrWhiteSpace(key))
				{
					return new(ctx.Return(false));
				}

				try { deleter(key); return new(ctx.Return(true)); }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] storage.delete error: {ex.Message}"); return new(ctx.Return(false)); }
			});
			state.Environment["storage"] = storageTable;

			LuaTable aliasTable = new();
			aliasTable["list"] = new LuaFunction((ctx, ct) =>
			{
				LuaTable result = new();
				IReadOnlyList<string> names;
				try { names = _aliasLister?.Invoke() ?? []; }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] aliases.list error: {ex.Message}"); names = []; }
				for (int i = 0; i < names.Count; i++)
				{
					result[i + 1] = names[i];
				}

				return new(ctx.Return(result));
			});
			state.Environment["aliases"] = aliasTable;

			LuaTable keybindTable = new();
			keybindTable["held"] = new LuaFunction((ctx, ct) =>
			{
				KeyChord chord = ResolveKeybind(ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : null);
				return new(ctx.Return(_keybinds is not null && _keybinds.IsHeld(chord)));
			});
			keybindTable["pressed"] = new LuaFunction((ctx, ct) =>
			{
				KeyChord chord = ResolveKeybind(ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : null);
				return new(ctx.Return(_keybinds is not null && _keybinds.WasPressed(chord)));
			});
			keybindTable["released"] = new LuaFunction((ctx, ct) =>
			{
				KeyChord chord = ResolveKeybind(ctx.HasArgument(0) ? ctx.GetArgument<string>(0) : null);
				return new(ctx.Return(_keybinds is not null && _keybinds.WasReleased(chord)));
			});
			state.Environment["keybind"] = keybindTable;

			state.Environment["dofile"] = new LuaFunction(async (ctx, ct) =>
			{
				string path = ResolveScriptPath(ctx.GetArgument<string>(0));
				ctx.State.Stack.PopUntil(ctx.ReturnFrameBase);
				LuaClosure closure = await ctx.State.LoadFileAsync(path, "bt", null, ct).ConfigureAwait(true);
				return await ctx.State.RunAsync(closure, ct).ConfigureAwait(true);
			});

			state.Environment["loadfile"] = new LuaFunction(async (ctx, ct) =>
			{
				string path = ResolveScriptPath(ctx.GetArgument<string>(0));
				string mode = ctx.HasArgument(1) ? ctx.GetArgument<string>(1) : "bt";
				LuaTable? env = ctx.ArgumentCount > 2 && ctx.GetArgument(2).TryRead<LuaTable>(out LuaTable? envTable) ? envTable : null;
				try
				{
					LuaClosure closure = await ctx.State.LoadFileAsync(path, mode, env, ct).ConfigureAwait(true);
					return ctx.Return(closure);
				}
				catch (Exception ex)
				{
					return ctx.Return(LuaValue.Nil, ex.Message);
				}
			});

			state.Environment["RegisterSpeechEngine"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0))
				{
					return new(0);
				}

				LuaValue val = ctx.GetArgument<LuaValue>(0);
				if (!val.TryRead<LuaTable>(out LuaTable? def))
				{
					return new(0);
				}

				if (!def["id"].TryRead<string>(out string? id))
				{
					return new(0);
				}

				_ = def["name"].TryRead<string>(out string? name);
				List<ExtAuthField> authFields = ParseAuthFields(def["auth"]);
				_speechEngines.Add(new LuaTtsEngine(this, "ext:" + id, name ?? id, authFields));
				return new(0);
			});

			state.Environment["RegisterSettings"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0))
				{
					return new(0);
				}

				LuaValue val = ctx.GetArgument<LuaValue>(0);
				if (!val.TryRead<LuaTable>(out LuaTable? table))
				{
					return new(0);
				}

				_settingFields = ParseSettingFields(table);
				return new(0);
			});

			state.Environment["SetStatus"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0))
				{
					return new(0);
				}

				string key = ctx.GetArgument<string>(0);
				string? value = null;
				if (ctx.HasArgument(1))
				{
					_ = ctx.GetArgument<LuaValue>(1).TryRead<string>(out value);
				}

				_statusValues[key] = value ?? string.Empty;
				return new(0);
			});

			state.Environment["SetSetting"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0) || !ctx.HasArgument(1))
				{
					return new(ctx.Return(false));
				}

				string key = ctx.GetArgument<string>(0);
				ExtSettingField? field = _settingFields.FirstOrDefault(f => f.Key == key);
				if (field is null || field.Type is "status" or "button")
				{
					return new(ctx.Return(false));
				}

				LuaValue raw = ctx.GetArgument<LuaValue>(1);
				string str;
				if (raw.TryRead<bool>(out bool b))
				{
					str = b ? "true" : "false";
				}
				else if (raw.TryRead<double>(out double d))
				{
					str = d.ToString(System.Globalization.CultureInfo.InvariantCulture);
				}
				else if (raw.TryRead<string>(out string? s))
				{
					str = s;
				}
				else
				{
					return new(ctx.Return(false));
				}

				Dictionary<string, string> values = new(_settingValues) { [key] = str };
				_settingValues = values;
				try { _settingsSaver?.Invoke(new Dictionary<string, string>(values)); }
				catch (Exception ex) { _logger?.Error($"[{ExtensionId}] SetSetting save error: {ex.Message}"); }
				return new(ctx.Return(true));
			});

			state.Environment["SetSettingOptions"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0) || !ctx.HasArgument(1))
				{
					return new(ctx.Return(false));
				}

				string key = ctx.GetArgument<string>(0);
				if (!ctx.GetArgument<LuaValue>(1).TryRead<LuaTable>(out LuaTable? optTable))
				{
					return new(ctx.Return(false));
				}

				List<string> opts = [];
				for (int i = 1; i <= optTable.ArrayLength; i++)
				{
					if (optTable[i].TryRead<string>(out string? opt))
					{
						opts.Add(opt);
					}
				}

				_optionOverrides[key] = [.. opts];
				return new(ctx.Return(true));
			});

			state.Environment["GetSettings"] = new LuaFunction((ctx, ct) =>
			{
				LuaTable t = new();
				foreach (ExtSettingField field in _settingFields)
				{
					t[field.Key] = ResolveSetting(field);
				}

				return new(ctx.Return(t));
			});

			state.Environment["GetSetting"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0))
				{
					return new(ctx.Return(LuaValue.Nil));
				}

				string key = ctx.GetArgument<string>(0);
				ExtSettingField? field = _settingFields.FirstOrDefault(f => f.Key == key);
				return field is null ? new(ctx.Return(LuaValue.Nil)) : new(ctx.Return(ResolveSetting(field)));
			});

			state.Environment["GetAuth"] = new LuaFunction((ctx, ct) =>
			{
				LuaTable t = new();
				if (ctx.HasArgument(0) && ctx.GetArgument<string>(0) is { } rawId)
				{
					string fullId = "ext:" + rawId;
					string knownKeys = _authByEngine.Count == 0 ? "(empty)" : string.Join(", ", _authByEngine.Keys);
					_logger?.Info($"[{ExtensionId}] GetAuth: looking up '{fullId}', stored keys: {knownKeys}");
					if (_authByEngine.TryGetValue(fullId, out Dictionary<string, string>? vals))
					{
						foreach (KeyValuePair<string, string> kv in vals)
						{
							t[kv.Key] = kv.Value;
						}
					}
					else
					{
						_logger?.Warn($"[{ExtensionId}] GetAuth: no auth found for '{fullId}'");
					}
				}
				return new(ctx.Return(t));
			});

			state.Environment["GetVoiceSettings"] = new LuaFunction((ctx, ct) =>
				new ValueTask<int>(ctx.Return(new LuaTable())));

			state.Environment["RegisterMigrationHook"] = new LuaFunction((ctx, ct) =>
			{
				if (!ctx.HasArgument(0))
				{
					return new(0);
				}

				if (!ctx.GetArgument<LuaValue>(0).TryRead<LuaTable>(out LuaTable? table))
				{
					return new(0);
				}

				Dictionary<string, string> voiceRemap = new(StringComparer.OrdinalIgnoreCase);
				if (table["remap_voices"].TryRead<LuaTable>(out LuaTable? voiceTable))
				{
					foreach (KeyValuePair<LuaValue, LuaValue> kvp in voiceTable)
					{
						if (kvp.Key.TryRead<string>(out string? from) && kvp.Value.TryRead<string>(out string? to))
						{
							voiceRemap[from] = to;
						}
					}
				}

				Dictionary<string, MigrationEngineConfig> engineConfigs = new(StringComparer.OrdinalIgnoreCase);
				if (table["remap_config"].TryRead<LuaTable>(out LuaTable? configTable))
				{
					foreach (KeyValuePair<LuaValue, LuaValue> kvp in configTable)
					{
						if (kvp.Key.TryRead<string>(out string? sbEngine) && kvp.Value.TryRead<LuaTable>(out LuaTable? entry))
						{
							_ = entry["engine_id"].TryRead<string>(out string? targetEngineId);
							Dictionary<string, string> fieldMap = new(StringComparer.OrdinalIgnoreCase);
							if (entry["fields"].TryRead<LuaTable>(out LuaTable? fieldsTable))
							{
								foreach (KeyValuePair<LuaValue, LuaValue> f in fieldsTable)
								{
									if (f.Key.TryRead<string>(out string? targetField) && f.Value.TryRead<string>(out string? sourceField))
									{
										fieldMap[targetField] = sourceField;
									}
								}
							}

							if (!string.IsNullOrEmpty(targetEngineId))
							{
								engineConfigs[sbEngine] = new MigrationEngineConfig(targetEngineId, fieldMap);
							}
						}
					}
				}

				MigrationVoiceRemap = voiceRemap;
				MigrationEngineConfigs = engineConfigs;
				return new(0);
			});

			state.Environment["log"] = new LuaFunction((ctx, ct) =>
			{
				if (ctx.HasArgument(0))
				{
					string msg = $"[{ExtensionId}] {ctx.GetArgument<string>(0)}";
					_logger?.Info(msg);
					System.Diagnostics.Debug.WriteLine(msg);
				}
				return new(0);
			});
		}

		private static LuaTable ToQueueArray(List<QueueEntryInfo>? items)
		{
			LuaTable arr = new();
			if (items is null)
			{
				return arr;
			}

			for (int i = 0; i < items.Count; i++)
			{
				LuaTable t = new();
				t["id"] = items[i].Id;
				t["text"] = items[i].Text;
				t["username"] = items[i].Username;
				t["user_id"] = items[i].UserId;
				arr[i + 1] = t;
			}
			return arr;
		}

		private static LuaTable? GetOptionalTable(LuaFunctionExecutionContext ctx, int index)
		{
			if (!ctx.HasArgument(index))
			{
				return null;
			}

			LuaValue val = ctx.GetArgument<LuaValue>(index);
			return val.TryRead<LuaTable>(out LuaTable? t) ? t : null;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<LuaTable> HttpGetAsync(string url, LuaTable? headers, CancellationToken ct)
		{
			try
			{
				using HttpRequestMessage req = new(HttpMethod.Get, url);
				ApplyHeaders(req, headers);
				using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(true);
				return MakeBody(resp.IsSuccessStatusCode, (int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(true));
			}
			catch (Exception ex) { return MakeBody(false, 0, ex.Message); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<LuaTable> HttpPostAsync(string url, string body, string contentType, LuaTable? headers, CancellationToken ct)
		{
			try
			{
				using HttpRequestMessage req = new(HttpMethod.Post, url)
				{
					Content = new StringContent(body, System.Text.Encoding.UTF8, contentType)
				};
				ApplyHeaders(req, headers);
				using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(true);
				return MakeBody(resp.IsSuccessStatusCode, (int)resp.StatusCode, await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(true));
			}
			catch (Exception ex) { return MakeBody(false, 0, ex.Message); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<LuaTable> HttpGetBytesAsync(string url, LuaTable? headers, CancellationToken ct)
		{
			try
			{
				byte[] bytes = await HttpGetBytesRawAsync(url, headers, ct).ConfigureAwait(true);
				return MakeBytes(true, 200, Convert.ToBase64String(bytes));
			}
			catch { return MakeBytes(false, 0, string.Empty); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<LuaTable> HttpPostBytesAsync(string url, string body, string contentType, LuaTable? headers, CancellationToken ct)
		{
			try
			{
				byte[] bytes = await HttpPostBytesRawAsync(url, body, contentType, headers, ct).ConfigureAwait(true);
				return MakeBytes(true, 200, Convert.ToBase64String(bytes));
			}
			catch { return MakeBytes(false, 0, string.Empty); }
		}

		private async Task<byte[]> HttpGetBytesRawAsync(string url, LuaTable? headers, CancellationToken ct)
		{
			using HttpRequestMessage req = new(HttpMethod.Get, url);
			ApplyHeaders(req, headers);
			using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(true);
			_ = resp.EnsureSuccessStatusCode();
			return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(true);
		}

		private async Task<byte[]> HttpPostBytesRawAsync(string url, string body, string contentType, LuaTable? headers, CancellationToken ct)
		{
			using HttpRequestMessage req = new(HttpMethod.Post, url)
			{
				Content = new StringContent(body, System.Text.Encoding.UTF8, contentType)
			};
			ApplyHeaders(req, headers);
			using HttpResponseMessage resp = await _http.SendAsync(req, ct).ConfigureAwait(true);
			_ = resp.EnsureSuccessStatusCode();
			return await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(true);
		}

		private static LuaTable MakeBody(bool ok, int status, string body)
		{
			LuaTable t = new();
			t["ok"] = ok;
			t["status"] = status;
			t["body"] = body;
			return t;
		}

		private static LuaTable MakeBytes(bool ok, int status, string data)
		{
			LuaTable t = new();
			t["ok"] = ok;
			t["status"] = status;
			t["data"] = data;
			return t;
		}

		private static void ApplyHeaders(HttpRequestMessage req, LuaTable? headers)
		{
			if (headers == null)
			{
				return;
			}

			foreach (KeyValuePair<LuaValue, LuaValue> kvp in headers)
			{
				if (kvp.Key.TryRead<string>(out string? key) && kvp.Value.TryRead<string>(out string? val))
				{
					_ = req.Headers.TryAddWithoutValidation(key, val);
				}
			}
		}

		private async Task<AudioData> ProcessReturnAsync(LuaValue result)
		{
			if (result.TryRead<string>(out string? url))
			{
				byte[] bytes = await _http.GetByteArrayAsync(new Uri(url, UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
				return await ToAudioDataAsync(bytes, DetectFormat(url)).ConfigureAwait(true);
			}
			if (result.TryRead<LuaTable>(out LuaTable? table))
			{
				if (table["url"].TryRead<string>(out string? tableUrl))
				{
					_ = table["format"].TryRead<string>(out string? urlFmt);
					byte[] bytes = await _http.GetByteArrayAsync(new Uri(tableUrl, UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
					return await ToAudioDataAsync(bytes, urlFmt ?? DetectFormat(tableUrl)).ConfigureAwait(true);
				}
				if (table["data"].TryRead<string>(out string? b64) && table["format"].TryRead<string>(out string? fmt))
				{
					return await ToAudioDataAsync(Convert.FromBase64String(b64), fmt).ConfigureAwait(true);
				}
			}
			return AudioData.Empty;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static async Task<AudioData> ToAudioDataAsync(byte[] bytes, string format)
		{
			if (bytes.Length == 0)
			{
				return AudioData.Empty;
			}

			try
			{
				using MemoryStream ms = new(bytes);
				using WaveStream reader = format.Equals("wav", StringComparison.OrdinalIgnoreCase)
					? new WaveFileReader(ms)
					: new Mp3FileReader(ms);
				using WaveStream pcm = WaveFormatConversionStream.CreatePcmStream(reader);
				using MemoryStream outMs = new();
				await pcm.CopyToAsync(outMs).ConfigureAwait(true);
				return new AudioData { Samples = outMs.ToArray(), Format = pcm.WaveFormat };
			}
			catch { return AudioData.Empty; }
		}

		private static string DetectFormat(string url)
		{
			return url.Contains(".wav", StringComparison.OrdinalIgnoreCase) ? "wav" : "mp3";
		}

		private static LuaValue JsonToLua(JToken token)
		{
			return token switch
			{
				JObject obj => ObjectToLua(obj),
				JArray arr => ArrayToLua(arr),
				JValue { Type: JTokenType.String } v => (LuaValue)(v.Value<string>() ?? string.Empty),
				JValue { Type: JTokenType.Integer } v => (LuaValue)v.Value<double>(),
				JValue { Type: JTokenType.Float } v => (LuaValue)v.Value<double>(),
				JValue { Type: JTokenType.Boolean } v => (LuaValue)v.Value<bool>(),
				_ => LuaValue.Nil
			};
		}

		private static LuaValue ObjectToLua(JObject obj)
		{
			LuaTable t = new();
			foreach (JProperty prop in obj.Properties())
			{
				t[prop.Name] = JsonToLua(prop.Value);
			}

			return t;
		}

		private static LuaValue ArrayToLua(JArray arr)
		{
			LuaTable t = new();
			for (int i = 0; i < arr.Count; i++)
			{
				t[i + 1] = JsonToLua(arr[i]);
			}

			return t;
		}

		private static JToken LuaToJson(LuaValue value)
		{
			return value.TryRead<string>(out string? s)
				? new JValue(s)
				: value.TryRead<double>(out double d)
				? new JValue(d)
				: value.TryRead<bool>(out bool b)
				? new JValue(b)
				: value.TryRead<LuaTable>(out LuaTable? t) ? LuaTableToJson(t) : JValue.CreateNull();
		}

		private static JToken LuaTableToJson(LuaTable table)
		{
			if (table.ArrayLength > 0)
			{
				JArray arr = [];
				for (int i = 1; i <= table.ArrayLength; i++)
				{
					arr.Add(LuaToJson(table[i]));
				}

				return arr;
			}
			JObject obj = [];
			foreach (KeyValuePair<LuaValue, LuaValue> kvp in table)
			{
				if (kvp.Key.TryRead<string>(out string? key))
				{
					obj[key] = LuaToJson(kvp.Value);
				}
			}

			return obj;
		}

		private static List<ExtSettingField> ParseSettingFields(LuaTable table)
		{
			List<ExtSettingField> fields = [];
			for (int i = 1; i <= table.ArrayLength; i++)
			{
				if (!table[i].TryRead<LuaTable>(out LuaTable? entry))
				{
					continue;
				}

				if (!entry["key"].TryRead<string>(out string? key))
				{
					continue;
				}

				_ = entry["label"].TryRead<string>(out string? label);
				_ = entry["type"].TryRead<string>(out string? type);
				type ??= "text";

				string defaultStr;
				if (type == "checkbox")
				{
					defaultStr = entry["default"].TryRead<bool>(out bool b) ? (b ? "true" : "false") : "false";
				}
				else if (type == "number")
				{
					defaultStr = entry["default"].TryRead<double>(out double n)
						? n.ToString(System.Globalization.CultureInfo.InvariantCulture)
						: "0";
				}
				else
				{
					_ = entry["default"].TryRead<string>(out defaultStr);
					defaultStr ??= string.Empty;
				}

				string[] options = [];
				if (entry["options"].TryRead<LuaTable>(out LuaTable? optTable))
				{
					List<string> opts = [];
					for (int j = 1; j <= optTable.ArrayLength; j++)
					{
						if (optTable[j].TryRead<string>(out string? opt))
						{
							opts.Add(opt);
						}
					}

					options = [.. opts];
				}

				_ = entry["action"].TryRead<string>(out string? action);
				action ??= string.Empty;

				fields.Add(new ExtSettingField(key, label ?? ToLabel(key), type, defaultStr, options, action));
			}
			return fields;
		}

		private static List<ExtAuthField> ParseAuthFields(LuaValue authVal)
		{
			List<ExtAuthField> fields = [];
			if (!authVal.TryRead<LuaTable>(out LuaTable? table))
			{
				return fields;
			}

			for (int i = 1; i <= table.ArrayLength; i++)
			{
				if (!table[i].TryRead<LuaTable>(out LuaTable? entry))
				{
					continue;
				}

				string key, label, type;
				if (entry["key"].TryRead<string>(out string? namedKey))
				{
					key = namedKey;
					label = entry["label"].TryRead<string>(out string? l) ? l : ToLabel(key);
					type = entry["type"].TryRead<string>(out string? tp) ? tp : "string";
				}
				else if (entry[1].TryRead<string>(out string? pos1))
				{
					key = pos1;
					label = ToLabel(key);
					type = entry[2].TryRead<string>(out string? pos2) ? pos2 : "string";
				}
				else
				{
					continue;
				}

				fields.Add(new ExtAuthField(key, label, type));
			}
			return fields;
		}

		private static string ToLabel(string key)
		{
			return key.Replace('_', ' ')
			   .Split(' ', StringSplitOptions.RemoveEmptyEntries)
			   .Select(w => char.ToUpper(w[0], CultureInfo.CurrentCulture) + w[1..])
			   .Aggregate((a, b) => a + " " + b);
		}

		private static string StripPrefix(string engineId)
		{
			return engineId.StartsWith("ext:", StringComparison.Ordinal) ? engineId[4..] : engineId;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Dispose()
		{
			_disposeCts.Cancel();
			try { _ = Task.WaitAll([.. _asyncJobs.Values], TimeSpan.FromSeconds(2)); } catch { }
			try { _ = _stateLock.Wait(TimeSpan.FromSeconds(2)); } catch { }
			_asyncJobs.Clear();
			foreach (ClientWebSocket client in _wsClients.Values)
			{
				client.Dispose();
			}

			_wsClients.Clear();
			_http.Dispose();
			try { _native?.Dispose(); } catch { }
			_stateLock.Dispose();
			_disposeCts.Dispose();
		}
	}
}

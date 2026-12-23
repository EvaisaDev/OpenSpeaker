using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Services;
using System.Text.RegularExpressions;
namespace OpenSpeaker.Integrations.Api
{
	internal sealed partial class WebSocketCommandRouter(ITtsOrchestrator orchestrator, ITtsQueue queue, SettingsRepository settingsRepo, DatabaseContext db, VoiceGateService voiceGate, ExtensionManager? extensions = null, string? identityName = null, string? identityVersion = null)
	{
		[GeneratedRegex(@"\{0x([0-9a-fA-F]{8}),0x([0-9a-fA-F]{4}),0x([0-9a-fA-F]{4}),\{0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2}),0x([0-9a-fA-F]{2})\}\}")]
		private static partial Regex GuidStructRegex();

		private readonly ITtsOrchestrator _orchestrator = orchestrator;
		private readonly ITtsQueue _queue = queue;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly DatabaseContext _db = db;
		private readonly VoiceGateService _voiceGate = voiceGate;
		private readonly ExtensionManager? _extensions = extensions;
		private readonly string _identityName = identityName ?? "Speaker.bot";
		private readonly string _identityVersion = identityVersion ?? "0.1.6";

		public Action<string>? Broadcast { get; set; }

		private static readonly string[] AllCommands =
		[
			"Speak", "Pause", "Resume", "Clear", "Stop", "Off", "Disable", "On", "Enable",
			"Events", "Mode", "GetEvent", "Subscribe", "Unsubscribe", "GetInfo",
			"GetAliases", "GetState", "GetVoiceGateProfiles", "ActivateVoiceGateProfile"
		];

		public static BaseRequest ParseRequest(string message)
		{
			JObject obj = JObject.Parse(message);
			string requestType = obj["request"]?.Value<string>()?.ToLower(CultureInfo.CurrentCulture) ?? string.Empty;
			string id = obj["id"]?.Value<string>() ?? string.Empty;

			BaseRequest result = requestType switch
			{
				"speak" => obj.ToObject<SpeakRequest>()!,
				"mode" => obj.ToObject<ModeRequest>()!,
				"events" => obj.ToObject<EventsRequest>()!,
				"subscribe" => obj.ToObject<SubscribeRequest>()!,
				"activatevoicegateprofile" => obj.ToObject<VoiceGateProfileRequest>()!,
				_ => new BaseRequest { Id = id, Request = obj["request"]?.Value<string>() ?? string.Empty }
			};

			result.Raw = obj;
			return result;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<ApiResponse> RouteAsync(BaseRequest request)
		{
			try
			{
				switch (request.Request.ToLower(CultureInfo.CurrentCulture))
				{
					case "commands":
						return ApiResponse.WithResult(request.Id, new { commands = AllCommands });

					case "getinfo":
						AppSettings infoSettings = _settingsRepo.GetSettings();
						return ApiResponse.WithResult(request.Id, new
						{
							instanceId = infoSettings.InstanceId,
							name = _identityName, // Legacy server keeps pretending to be Speaker.bot so Streamer.bot accepts it as a Speaker.bot integration.
							version = _identityVersion,
							os = "windows",
							apiVersion = 2
						});

					case "subscribe":
						SubscribeRequest? subReq = request as SubscribeRequest;
						return ApiResponse.WithResult(request.Id, new { events = subReq?.Events ?? new Newtonsoft.Json.Linq.JObject() });

					case "unsubscribe":
						return ApiResponse.Ok(request.Id);

					case "getevent":
						return ApiResponse.Ok(request.Id);

					case "getstate":
						AppSettings stateSettings = _settingsRepo.GetSettings();
						return ApiResponse.WithResult(request.Id, new
						{
							enabled = _orchestrator.IsEnabled,
							events = stateSettings.EventsEnabled,
							paused = _queue.IsPaused,
							speaking = false
						});

					case "getaliases":
						var aliases = _db.VoiceAliases.FindAll()
							.Select(a => new { name = a.Name, voice = a.VoiceId, engine = a.EngineId })
							.ToList();
						return ApiResponse.WithResult(request.Id, new { aliases });

					case "speak":
						SpeakRequest speakReq = request as SpeakRequest ?? new SpeakRequest { Id = request.Id, Request = request.Request };
						VoiceAlias alias = _db.VoiceAliases.FindOne(a => a.Name == speakReq.Voice);
						if (alias == null)
						{
							return ApiResponse.Err(request.Id, "Voice alias not found");
						}

						string? speechId = null;
						_ = await _orchestrator.SpeakAsync(speakReq.Message, speakReq.Voice, speakReq.BadWordFilter, speakReq.Silent, delay: false, onQueued: id => speechId = id).ConfigureAwait(true);
						return ApiResponse.WithResult(request.Id, new
						{
							speechId,
							text = speakReq.Message,
							voiceName = alias.VoiceId,
							pitch = 1.0,
							volume = 1.0,
							rate = 0.0
						});

					case "stop":
						_orchestrator.Stop();
						return ApiResponse.Ok(request.Id);

					case "on":
					case "enable":
						_orchestrator.SetEnabled(true);
						return ApiResponse.Ok(request.Id);

					case "off":
					case "disable":
						_orchestrator.SetEnabled(false);
						return ApiResponse.Ok(request.Id);

					case "pause":
						_orchestrator.Pause();
						return ApiResponse.Ok(request.Id);

					case "resume":
						_orchestrator.Resume();
						return ApiResponse.Ok(request.Id);

					case "clear":
						_orchestrator.Clear();
						return ApiResponse.Ok(request.Id);

					case "events":
						if (request is EventsRequest eventsReq)
						{
							bool enabled = eventsReq.State.Equals("on", StringComparison.OrdinalIgnoreCase);
							_settingsRepo.Update(s => s.EventsEnabled = enabled);
						}
						return ApiResponse.Ok(request.Id);

					case "mode":
						if (request is ModeRequest modeReq)
						{
							if (modeReq.Mode.Equals("command", StringComparison.OrdinalIgnoreCase))
							{
								if (_settingsRepo.GetSettings().TtsCommands.Count == 0)
								{
									return ApiResponse.Err(request.Id, "No TTS commands configured.");
								}

								_settingsRepo.Update(s => s.Mode = TtsModes.Command);
							}
							else
							{
								_settingsRepo.Update(s => s.Mode = TtsModes.Everything);
							}
						}
						return ApiResponse.Ok(request.Id);

					case "getvoicegateprofiles":
						var profiles = _db.VoiceGateProfiles.FindAll()
							.Select(p => new { id = p.Id.ToString(), name = p.Name })
							.ToList();
						return ApiResponse.WithResult(request.Id, new { profiles });

					case "activatevoicegateprofile":
						VoiceGateProfileRequest? vgReq = request as VoiceGateProfileRequest;
						if (vgReq?.Profile == null)
						{
							return ApiResponse.Err(request.Id, "Missing profile.");
						}

						if (!TryParseGuid(vgReq.Profile.Id, out Guid profileGuid))
						{
							return ApiResponse.Err(request.Id, "Invalid profile id.");
						}

						VoiceGateProfile profile = _db.VoiceGateProfiles.FindById(profileGuid);
						if (profile == null)
						{
							return ApiResponse.Err(request.Id, "Profile not found.");
						}

						_voiceGate.Activate(profile);
						BroadcastProfileActivated(profile);
						return ApiResponse.Ok(request.Id);

					default:
						if (_extensions is not null && _extensions.HasWsCommandHandlers)
						{
							JToken? extResult = await _extensions.DispatchWsCommandAsync(request.Request, request.Raw ?? []).ConfigureAwait(true);
							if (extResult is not null)
							{
								return ApiResponse.WithResult(request.Id, extResult);
							}
						}
						return ApiResponse.Err(request.Id, $"Unknown command: {request.Request}");
				}
			}
			catch (Exception ex)
			{
				return ApiResponse.Err(request.Id, ex.Message);
			}
		}

		private void BroadcastProfileActivated(VoiceGateProfile p)
		{
			var payload = new
			{
				timeStamp = DateTime.Now.ToString("O"),
				@event = new { source = "VoiceGate", type = "ProfileActivated" },
				data = new { profile = MapProfile(p) }
			};
			Broadcast?.Invoke(JsonConvert.SerializeObject(payload));
		}


		private static object MapProfile(VoiceGateProfile p)
		{
			return new
			{
				id = p.Id.ToString(),
				device = Guid.Empty.ToString(),
				name = p.Name,
				pauseThreshold = Math.Max(0f, (100f + p.ThresholdDb) / 100f),
				resumeThreshold = Math.Max(0f, (100f + p.ResumeThresholdDb) / 100f),
				resumeWaitTime = (float)p.TimeoutMs
			};
		}

		private static bool TryParseGuid(string input, out Guid guid)
		{
			if (Guid.TryParse(input, out guid))
			{
				return true;
			}

			Match m = GuidStructRegex().Match(input);
			if (m.Success)
			{
				string s = $"{m.Groups[1].Value}-{m.Groups[2].Value}-{m.Groups[3].Value}-{m.Groups[4].Value}{m.Groups[5].Value}-{m.Groups[6].Value}{m.Groups[7].Value}{m.Groups[8].Value}{m.Groups[9].Value}{m.Groups[10].Value}{m.Groups[11].Value}";
				if (Guid.TryParse(s, out guid))
				{
					return true;
				}
			}

			guid = Guid.Empty;
			return false;
		}
	}
}

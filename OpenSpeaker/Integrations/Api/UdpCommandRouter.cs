using System.Globalization;
using OpenSpeaker.Data;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Services;
using OpenSpeaker.Services.Users;
namespace OpenSpeaker.Integrations.Api
{
	internal sealed class UdpCommandRouter(
		ITtsOrchestrator orchestrator,
		ITtsQueue queue,
		UserService userService,
		SettingsRepository settingsRepo,
		VoiceGateService voiceGateService)
	{
		private readonly ITtsOrchestrator _orchestrator = orchestrator;
		private readonly ITtsQueue _queue = queue;
		private readonly UserService _userService = userService;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly VoiceGateService _voiceGateService = voiceGateService;

		public async Task RouteAsync(UdpBaseRequest request)
		{
			switch (request.Command.ToLower(CultureInfo.CurrentCulture))
			{
				case "speak":
					if (request is UdpSpeakRequest speakReq)
					{
						_ = await _orchestrator.SpeakAsync(speakReq.Message, speakReq.Voice).ConfigureAwait(true);
					}

					break;

				case "stop":
					_orchestrator.Stop();
					break;

				case "enable":
				case "on":
					_orchestrator.SetEnabled(true);
					break;

				case "disable":
				case "off":
					_orchestrator.SetEnabled(false);
					break;

				case "pause":
					_orchestrator.Pause();
					break;

				case "resume":
					_orchestrator.Resume();
					break;

				case "clear":
					_orchestrator.Clear();
					break;

				case "events":
					if (request is UdpEventsRequest eventsReq)
					{
						bool enabled = eventsReq.State.Equals("on", StringComparison.OrdinalIgnoreCase);
						_settingsRepo.Update(s => s.EventsEnabled = enabled);
					}
					break;

				case "profile":
					if (request is UdpProfileRequest profileReq)
					{
						_voiceGateService.ActivateProfile(profileReq.Profile);
					}

					break;

				case "reg":
					if (request is UdpRegRequest regReq)
					{
						await _userService.SetRegularAsync(regReq.User, regReq.Mode.Equals("add", StringComparison.OrdinalIgnoreCase)).ConfigureAwait(true);
					}

					break;

				case "set":
					if (request is UdpSetRequest setReq)
					{
						if (setReq.Method.Equals("nickname", StringComparison.OrdinalIgnoreCase))
						{
							await _userService.SetNicknameAsync(setReq.Username, setReq.Nickname).ConfigureAwait(true);
						}
					}
					break;

				case "assign":
					if (request is UdpAssignRequest assignReq && assignReq.Method.Equals("last", StringComparison.OrdinalIgnoreCase))
					{
						(string? voiceId, string? engineId) = _queue.LastUsedVoice;
						if (!string.IsNullOrEmpty(voiceId))
						{
							await _userService.AssignLastVoiceAsync(assignReq.Username, voiceId, engineId).ConfigureAwait(true);
						}
					}
					break;

				default:
					break;
			}
		}
	}
}

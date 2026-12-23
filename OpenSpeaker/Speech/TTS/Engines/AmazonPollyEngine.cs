using System.IO;
using Amazon;
using Amazon.Polly;
using Amazon.Polly.Model;
using NAudio.Wave;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class AmazonPollyEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<string> EngineOptions = ["standard", "neural", "long-form", "generative"];

		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Combo("engine", "Engine", EngineOptions, "neural")
		];

		private AmazonPollyClient? _client;
		private string _accessKey = string.Empty;
		private string _secretKey = string.Empty;
		private string _region = string.Empty;

		public string EngineId => EngineIds.AmazonPolly;
		public bool IsConfigured => !string.IsNullOrEmpty(_accessKey) && !string.IsNullOrEmpty(_secretKey);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_accessKey = obj["accessKey"]?.Value<string>() ?? string.Empty;
			_secretKey = obj["secretKey"]?.Value<string>() ?? string.Empty;
			_region = obj["region"]?.Value<string>() ?? "us-east-1";
			_client = new AmazonPollyClient(_accessKey, _secretKey, RegionEndpoint.GetBySystemName(_region));
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || _client == null)
			{
				return AudioData.Empty;
			}

			SynthesizeSpeechRequest request = new()
			{
				VoiceId = voiceId,
				OutputFormat = OutputFormat.Pcm,
				SampleRate = "16000",
				Text = text,
				TextType = TextType.Text,
				Engine = parameters.Str("engine", "neural")
			};

			SynthesizeSpeechResponse response = await _client.SynthesizeSpeechAsync(request).ConfigureAwait(true);
			using MemoryStream ms = new();
			await response.AudioStream.CopyToAsync(ms).ConfigureAwait(true);
			return new AudioData
			{
				Samples = ms.ToArray(),
				Format = new WaveFormat(16000, 16, 1)
			};
		}

		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured || _client == null)
			{
				return [];
			}

			DescribeVoicesRequest request = new() { Engine = Engine.Neural };
			DescribeVoicesResponse response = await _client.DescribeVoicesAsync(request).ConfigureAwait(true);

			return [.. response.Voices.Select(v => new VoiceInfo
			{
				Id = v.Id.Value,
				Name = v.Name,
				Locale = v.LanguageCode.Value,
				Gender = v.Gender.Value
			})];
		}

		public void Dispose()
		{
			_client?.Dispose();
		}
	}
}

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
namespace OpenSpeaker.Speech.TTS
{
	internal sealed class SynthParams
	{
		private readonly IReadOnlyDictionary<string, string> _d;

		public static SynthParams Empty { get; } = new();

		public SynthParams()
		{
			_d = new Dictionary<string, string>();
		}

		public SynthParams(IReadOnlyDictionary<string, string> d)
		{
			_d = d;
		}

		public double Dbl(string key, double def = 0)
		{
			return _d.TryGetValue(key, out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : def;
		}

		public int Int(string key, int def = 0)
		{
			return (int)Math.Round(Dbl(key, def));
		}

		public string Str(string key, string def = "")
		{
			return _d.TryGetValue(key, out string? s) ? s : def;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static SynthParams FromJson(string? json)
		{
			if (string.IsNullOrWhiteSpace(json) || json == "{}")
			{
				return Empty;
			}

			try
			{
				Dictionary<string, string> d = JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [];
				return new SynthParams(d);
			}
			catch { return Empty; }
		}
	}
}

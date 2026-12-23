namespace OpenSpeaker.Models
{
	internal sealed class ProfileManifest
	{
		public string ActiveProfile { get; set; } = "Default";
		public List<string> Profiles { get; set; } = ["Default"];
	}
}

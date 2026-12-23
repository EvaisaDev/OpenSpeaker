using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;

namespace OpenSpeaker.Tests.Infrastructure
{
	internal static class NetworkGuard
	{
		public const string DeadProxy = "http://127.0.0.1:9";

		[ModuleInitializer]
		internal static void Install()
		{
			HttpClient.DefaultProxy = new WebProxy(DeadProxy) { BypassProxyOnLocal = false };
			Environment.SetEnvironmentVariable("HTTP_PROXY", DeadProxy);
			Environment.SetEnvironmentVariable("HTTPS_PROXY", DeadProxy);
			Environment.SetEnvironmentVariable("ALL_PROXY", DeadProxy);
			Environment.SetEnvironmentVariable("NO_PROXY", string.Empty);
		}
	}
}

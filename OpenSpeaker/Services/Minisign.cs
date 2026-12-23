using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
namespace OpenSpeaker.Services
{
	internal static class Minisign
	{
		private const string TrustedPrefix = "trusted comment: ";

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static bool VerifyFile(string filePath, string signatureContent, string publicKey)
		{
			try
			{
				if (!TryDecodePublicKey(publicKey, out byte[]? pkKeyId, out byte[]? pkKey))
				{
					return false;
				}

				if (!TryParseSignature(signatureContent, out byte[]? alg, out byte[]? sigKeyId, out byte[]? signature, out string? trustedComment, out byte[]? globalSignature))
				{
					return false;
				}

				if (!pkKeyId.AsSpan().SequenceEqual(sigKeyId))
				{
					return false;
				}

				byte[] content = File.ReadAllBytes(filePath);
				byte[] message;
				if (alg[1] == (byte)'D')
				{
					Blake2bDigest digest = new(512);
					digest.BlockUpdate(content, 0, content.Length);
					message = new byte[64];
					_ = digest.DoFinal(message, 0);
				}
				else
				{
					message = content;
				}

				if (!Verify(pkKey, message, signature))
				{
					return false;
				}

				byte[] trustedBytes = Encoding.UTF8.GetBytes(trustedComment);
				byte[] globalMessage = new byte[signature.Length + trustedBytes.Length];
				Buffer.BlockCopy(signature, 0, globalMessage, 0, signature.Length);
				Buffer.BlockCopy(trustedBytes, 0, globalMessage, signature.Length, trustedBytes.Length);
				return Verify(pkKey, globalMessage, globalSignature);
			}
			catch
			{
				return false;
			}
		}

		private static bool Verify(byte[] publicKey, byte[] message, byte[] signature)
		{
			Ed25519Signer verifier = new();
			verifier.Init(false, new Ed25519PublicKeyParameters(publicKey, 0));
			verifier.BlockUpdate(message, 0, message.Length);
			return verifier.VerifySignature(signature);
		}

		private static bool TryDecodePublicKey(string text, out byte[] keyId, out byte[] key)
		{
			keyId = [];
			key = [];
			string? b64 = ExtractBase64Line(text);
			if (b64 == null)
			{
				return false;
			}

			byte[] raw = Convert.FromBase64String(b64);
			if (raw.Length != 42)
			{
				return false;
			}

			keyId = raw[2..10];
			key = raw[10..42];
			return true;
		}

		private static bool TryParseSignature(string content, out byte[] alg, out byte[] keyId, out byte[] signature, out string trustedComment, out byte[] globalSignature)
		{
			alg = [];
			keyId = [];
			signature = [];
			trustedComment = "";
			globalSignature = [];

			string[] lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Split('\n');
			string? sigB64 = null;
			string? globalB64 = null;
			for (int i = 0; i < lines.Length; i++)
			{
				string line = lines[i];
				if (line.StartsWith("untrusted comment:", StringComparison.CurrentCulture))
				{
					if (i + 1 < lines.Length)
					{
						sigB64 = lines[i + 1].Trim();
					}
				}
				else if (line.StartsWith(TrustedPrefix, StringComparison.CurrentCulture))
				{
					trustedComment = line[TrustedPrefix.Length..];
					if (i + 1 < lines.Length)
					{
						globalB64 = lines[i + 1].Trim();
					}
				}
			}

			if (sigB64 == null || globalB64 == null)
			{
				return false;
			}

			byte[] sigRaw = Convert.FromBase64String(sigB64);
			if (sigRaw.Length != 74)
			{
				return false;
			}

			alg = sigRaw[0..2];
			keyId = sigRaw[2..10];
			signature = sigRaw[10..74];
			globalSignature = Convert.FromBase64String(globalB64);
			return globalSignature.Length == 64;
		}

		private static string? ExtractBase64Line(string text)
		{
			foreach (string raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal).Split('\n'))
			{
				string line = raw.Trim();
				if (line.Length == 0)
				{
					continue;
				}

				if (line.StartsWith("untrusted comment:", StringComparison.CurrentCulture))
				{
					continue;
				}

				if (line.StartsWith("trusted comment:", StringComparison.CurrentCulture))
				{
					continue;
				}

				return line;
			}
			return null;
		}
	}
}

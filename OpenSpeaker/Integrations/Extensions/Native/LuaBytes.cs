using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;

namespace OpenSpeaker.Integrations.Extensions.Native
{
	internal sealed class NativeString
	{
		public readonly IntPtr Pointer;
		public readonly int Length;

		public NativeString(ReadOnlySpan<byte> bytes)
		{
			Length = bytes.Length;
			Pointer = Marshal.AllocHGlobal(bytes.Length + 1);
			byte[] buffer = ArrayPool<byte>.Shared.Rent(bytes.Length + 1);
			try
			{
				bytes.CopyTo(buffer);
				buffer[bytes.Length] = 0;
				Marshal.Copy(buffer, 0, Pointer, bytes.Length + 1);
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		~NativeString()
		{
			Marshal.FreeHGlobal(Pointer);
		}
	}

	internal static class LuaBytes
	{
		private static readonly ConditionalWeakTable<string, NativeString> Cache = [];

		public static NativeString Native(string s)
		{
			if (Cache.TryGetValue(s, out NativeString? existing))
			{
				return existing;
			}

			NativeString native = new(Encode(s));
			return Cache.GetValue(s, _ => native);
		}

		public static string Intern(ReadOnlySpan<byte> bytes)
		{
			string s = Decode(bytes);
			if (!Cache.TryGetValue(s, out _))
			{
				NativeString native = new(bytes);
				_ = Cache.GetValue(s, _ => native);
			}
			return s;
		}

		public static int ByteLength(string s)
		{
			int n = 0;
			for (int i = 0; i < s.Length; i++)
			{
				char c = s[i];
				if (c < 0x80)
				{
					n++;
				}
				else if (c < 0x800)
				{
					n += 2;
				}
				else if (c is >= (char)0xDC80 and <= (char)0xDCFF)
				{
					n++;
				}
				else if (char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
				{
					n += 4;
					i++;
				}
				else
				{
					n += 3;
				}
			}
			return n;
		}

		public static byte[] Encode(string s)
		{
			byte[] result = new byte[ByteLength(s)];
			int o = 0;
			for (int i = 0; i < s.Length; i++)
			{
				int c = s[i];
				if (c < 0x80)
				{
					result[o++] = (byte)c;
				}
				else if (c < 0x800)
				{
					result[o++] = (byte)(0xC0 | (c >> 6));
					result[o++] = (byte)(0x80 | (c & 0x3F));
				}
				else if (c is >= 0xDC80 and <= 0xDCFF)
				{
					result[o++] = (byte)(c - 0xDC00);
				}
				else if (char.IsHighSurrogate((char)c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
				{
					int cp = char.ConvertToUtf32((char)c, s[i + 1]);
					i++;
					result[o++] = (byte)(0xF0 | (cp >> 18));
					result[o++] = (byte)(0x80 | ((cp >> 12) & 0x3F));
					result[o++] = (byte)(0x80 | ((cp >> 6) & 0x3F));
					result[o++] = (byte)(0x80 | (cp & 0x3F));
				}
				else
				{
					result[o++] = (byte)(0xE0 | (c >> 12));
					result[o++] = (byte)(0x80 | ((c >> 6) & 0x3F));
					result[o++] = (byte)(0x80 | (c & 0x3F));
				}
			}
			return result;
		}

		public static string Decode(ReadOnlySpan<byte> bytes)
		{
			if (bytes.Length == 0)
			{
				return string.Empty;
			}

			if (Utf8.IsValid(bytes))
			{
				return Encoding.UTF8.GetString(bytes);
			}

			StringBuilder sb = new(bytes.Length);
			int i = 0;
			while (i < bytes.Length)
			{
				byte b = bytes[i];
				if (b < 0x80)
				{
					_ = sb.Append((char)b);
					i++;
					continue;
				}
				int len = b is >= 0xF0 and <= 0xF4 ? 4 : b >= 0xE0 ? (b <= 0xEF ? 3 : 0) : b >= 0xC2 ? 2 : 0;
				if (len > 0 && i + len <= bytes.Length && Rune.DecodeFromUtf8(bytes.Slice(i, len), out Rune rune, out int consumed) == OperationStatus.Done && consumed == len)
				{
					_ = sb.Append(rune.ToString());
					i += len;
					continue;
				}
				_ = sb.Append((char)(0xDC00 + b));
				i++;
			}
			return sb.ToString();
		}

		public static string FromPointer(IntPtr p, nuint len, bool intern = false)
		{
			if (p == IntPtr.Zero || len == 0)
			{
				return string.Empty;
			}

			int n = checked((int)len);
			byte[] buffer = ArrayPool<byte>.Shared.Rent(n);
			try
			{
				Marshal.Copy(p, buffer, 0, n);
				return intern ? Intern(buffer.AsSpan(0, n)) : Decode(buffer.AsSpan(0, n));
			}
			finally
			{
				ArrayPool<byte>.Shared.Return(buffer);
			}
		}

		public static byte[] CopyBytes(IntPtr p, nuint len)
		{
			int n = checked((int)len);
			byte[] result = new byte[n];
			if (n > 0)
			{
				Marshal.Copy(p, result, 0, n);
			}

			return result;
		}

		public static string? FromCString(IntPtr p)
		{
			if (p == IntPtr.Zero)
			{
				return null;
			}

			int n = 0;
			while (Marshal.ReadByte(p, n) != 0)
			{
				n++;
			}

			return FromPointer(p, (nuint)n);
		}

		public static bool TryParseNumber(string s, out double value)
		{
			value = 0;
			ReadOnlySpan<char> t = s.AsSpan().Trim(" \f\n\r\t\v");
			if (t.Length == 0)
			{
				return false;
			}

			bool negative = false;
			ReadOnlySpan<char> body = t;
			if (body[0] is '+' or '-')
			{
				negative = body[0] == '-';
				body = body[1..];
			}
			if (body.Length > 1 && body[0] == '0' && (body[1] == 'x' || body[1] == 'X'))
			{
				if (!TryParseHex(body[2..], out value))
				{
					return false;
				}

				if (negative)
				{
					value = -value;
				}

				return true;
			}
			if (body.Length == 0)
			{
				return false;
			}

			bool digits = false;
			foreach (char c in body)
			{
				if (c is >= '0' and <= '9')
				{
					digits = true;
				}
				else if (c is not '.' and not 'e' and not 'E' and not '+' and not '-')
				{
					return false;
				}
			}
			return digits && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
		}

		private static bool TryParseHex(ReadOnlySpan<char> s, out double value)
		{
			value = 0;
			ulong mantissa = 0;
			int exponent = 0;
			bool anyDigit = false;
			bool seenDot = false;
			bool isFloat = false;
			int i = 0;
			for (; i < s.Length; i++)
			{
				char c = s[i];
				if (c == '.')
				{
					if (seenDot)
					{
						return false;
					}

					seenDot = true;
					isFloat = true;
					continue;
				}
				int d = HexDigit(c);
				if (d < 0)
				{
					break;
				}

				anyDigit = true;
				if (isFloat)
				{
					if (mantissa < (1UL << 60))
					{
						mantissa = (mantissa << 4) | (uint)d;
						exponent -= 4;
					}
				}
				else
				{
					mantissa = (mantissa << 4) | (uint)d;
				}
			}
			if (!anyDigit)
			{
				return false;
			}

			if (i < s.Length && (s[i] == 'p' || s[i] == 'P'))
			{
				isFloat = true;
				i++;
				bool expNeg = false;
				if (i < s.Length && (s[i] == '+' || s[i] == '-'))
				{
					expNeg = s[i] == '-';
					i++;
				}
				int e = 0;
				bool expDigits = false;
				for (; i < s.Length && s[i] >= '0' && s[i] <= '9'; i++)
				{
					expDigits = true;
					e = Math.Min((e * 10) + (s[i] - '0'), 100000);
				}
				if (!expDigits)
				{
					return false;
				}

				exponent += expNeg ? -e : e;
			}
			if (i != s.Length)
			{
				return false;
			}

			value = isFloat ? mantissa * Math.Pow(2, exponent) : (long)mantissa;
			return true;
		}

		private static int HexDigit(char c)
		{
			return c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'f' ? c - 'a' + 10 : c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
		}

		public static string ChunkId(string source)
		{
			const int max = 59;
			if (source.Length > 0 && source[0] == '=')
			{
				string rest = source[1..];
				return rest.Length <= max ? rest : rest[..max];
			}
			if (source.Length > 0 && source[0] == '@')
			{
				string rest = source[1..];
				return rest.Length <= max ? rest : "..." + rest[^(max - 3)..];
			}
			int nl = source.IndexOf('\n', StringComparison.Ordinal);
			const string pre = "[string \"";
			const string pos = "\"]";
			int room = max - pre.Length - 3 - pos.Length;
			if (source.Length <= room && nl < 0)
			{
				return pre + source + pos;
			}

			string line = nl >= 0 ? source[..nl] : source;
			if (line.Length > room)
			{
				line = line[..room];
			}

			return pre + line + "..." + pos;
		}
	}
}

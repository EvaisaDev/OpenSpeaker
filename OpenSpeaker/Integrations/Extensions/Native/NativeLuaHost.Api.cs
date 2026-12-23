using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Lua;
using Lua.CodeAnalysis;
using Lua.Runtime;

namespace OpenSpeaker.Integrations.Extensions.Native
{
	internal sealed partial class NativeLuaHost
	{
		private const int TypeNone = -1;
		private const int MultRet = -1;
		private const double TwoPow63 = 9223372036854775808.0;

		private static readonly MethodInfo? GetFuncNameMethod = typeof(LuaState).Assembly
			.GetType("Lua.Internal.LuaDebug")?
			.GetMethod("GetFuncName", BindingFlags.NonPublic | BindingFlags.Static);

		private LuaValue Get(int idx)
		{
			NativeFrame f = Cur;
			if (idx > 0)
			{
				return idx <= f.Top ? f.Slots[idx - 1] : LuaValue.Nil;
			}

			if (idx > RegistryIndex)
			{
				int i = f.Top + idx;
				return idx != 0 && i >= 0 ? f.Slots[i] : LuaValue.Nil;
			}
			if (idx == RegistryIndex)
			{
				return _state.Registry;
			}

			int u = RegistryIndex - idx;
			LuaValue[]? ups = f.UpValues;
			return ups != null && u <= ups.Length ? ups[u - 1] : LuaValue.Nil;
		}

		private bool IsValid(int idx)
		{
			NativeFrame f = Cur;
			if (idx > 0)
			{
				return idx <= f.Top;
			}

			if (idx > RegistryIndex)
			{
				return idx != 0 && f.Top + idx >= 0;
			}

			if (idx == RegistryIndex)
			{
				return true;
			}

			int u = RegistryIndex - idx;
			return f.UpValues != null && u <= f.UpValues.Length;
		}

		private int Abs(int idx)
		{
			return idx is > 0 or <= RegistryIndex ? idx : Cur.Top + idx + 1;
		}

		private void Set(int idx, LuaValue value)
		{
			NativeFrame f = Cur;
			if (idx > 0 && idx <= f.Top)
			{
				f.Slots[idx - 1] = value;
				return;
			}
			if (idx < 0 && idx > RegistryIndex && f.Top + idx >= 0)
			{
				f.Slots[f.Top + idx] = value;
				return;
			}
			if (idx < RegistryIndex)
			{
				int u = RegistryIndex - idx;
				if (f.UpValues != null && u <= f.UpValues.Length)
				{
					f.UpValues[u - 1] = value;
					return;
				}
			}
			throw Error("invalid stack index");
		}

		private void Push(LuaValue value)
		{
			NativeFrame f = Cur;
			f.Ensure(1);
			f.Slots[f.Top++] = value;
		}

		private LuaValue Pop()
		{
			NativeFrame f = Cur;
			if (f.Top == 0)
			{
				throw Error("stack underflow in native call");
			}

			LuaValue v = f.Slots[--f.Top];
			f.Slots[f.Top] = default;
			return v;
		}

		private LuaValue[] PopN(int n)
		{
			NativeFrame f = Cur;
			if (n < 0 || n > f.Top)
			{
				throw Error("stack underflow in native call");
			}

			LuaValue[] values = f.Slots.AsSpan(f.Top - n, n).ToArray();
			Array.Clear(f.Slots, f.Top - n, n);
			f.Top -= n;
			return values;
		}

		private void PushResults(LuaValue[] results, int start, int nresults)
		{
			int count = results.Length - start;
			if (nresults == MultRet)
			{
				for (int i = 0; i < count; i++)
				{
					Push(results[start + i]);
				}

				return;
			}
			for (int i = 0; i < nresults; i++)
			{
				Push(i < count ? results[start + i] : LuaValue.Nil);
			}
		}

		private static int TypeCode(LuaValue v)
		{
			return v.Type switch
			{
				LuaValueType.Nil => 0,
				LuaValueType.Boolean => 1,
				LuaValueType.LightUserData => 2,
				LuaValueType.Number => 3,
				LuaValueType.String => 4,
				LuaValueType.Table => 5,
				LuaValueType.Function => 6,
				LuaValueType.UserData => 7,
				LuaValueType.Thread => 8,
				_ => TypeNone,
			};
		}

		private static LuaValue Integer(long n)
		{
			return n;
		}

		private static bool TryNumber(LuaValue v, out double d)
		{
			if (v.Type == LuaValueType.Number)
			{
				d = v.Read<double>();
				return true;
			}
			if (v.Type == LuaValueType.String)
			{
				return LuaBytes.TryParseNumber(v.Read<string>(), out d);
			}

			d = 0;
			return false;
		}

		private static bool TryInteger(double d, out long n)
		{
			if (d >= -TwoPow63 && d < TwoPow63 && Math.Floor(d) == d)
			{
				n = (long)d;
				return true;
			}
			n = 0;
			return false;
		}

		private static bool TryInteger(LuaValue v, out long n)
		{
			if (TryNumber(v, out double d))
			{
				return TryInteger(d, out n);
			}

			n = 0;
			return false;
		}

		private LuaTable TableAt(int idx)
		{
			return Get(idx).TryRead<LuaTable>(out LuaTable? t) ? t : throw Error("table expected");
		}

		private static LuaValue CheckKey(LuaValue key)
		{
			return key.Type == LuaValueType.Nil
				? throw new LuaRuntimeException(null, (LuaValue)"index is nil", 0)
				: key.Type == LuaValueType.Number && double.IsNaN(key.Read<double>())
				? throw new LuaRuntimeException(null, (LuaValue)"index is NaN", 0)
				: key;
		}

		private static LuaValue RawGet(LuaTable t, LuaValue key)
		{
			return key.Type == LuaValueType.Nil
				? LuaValue.Nil
				: key.Type == LuaValueType.Number && double.IsNaN(key.Read<double>())
				? LuaValue.Nil
				: t.TryGetValue(key, out LuaValue v) ? v : LuaValue.Nil;
		}

		private static long Border(LuaTable t)
		{
			long n = t.ArrayLength;
			while (t.TryGetValue(n + 1, out LuaValue v) && v.Type != LuaValueType.Nil)
			{
				n++;
			}

			return n;
		}

		private static string? TypeName(LuaValue v)
		{
			return LuaValue.ToString(v.Type);
		}

		internal int ApiAbsIndex(int idx)
		{
			return Abs(idx);
		}

		internal int ApiGetTop()
		{
			return Cur.Top;
		}

		internal void ApiSetTop(int idx)
		{
			NativeFrame f = Cur;
			int newTop = idx >= 0 ? idx : f.Top + idx + 1;
			if (newTop < 0)
			{
				throw Error("invalid new top");
			}

			if (newTop < f.Top)
			{
				if (f.Tbc is { Count: > 0 })
				{
					while (f.Tbc.Count > 0 && f.Tbc[^1] > newTop)
					{
						int slot = f.Tbc[^1];
						f.Tbc.RemoveAt(f.Tbc.Count - 1);
						if (slot <= f.Top)
						{
							CallClose(f, f.Slots[slot - 1], LuaValue.Nil);
						}
					}
				}
				Array.Clear(f.Slots, newTop, f.Top - newTop);
				f.Top = newTop;
				return;
			}
			f.Ensure(newTop - f.Top);
			f.Top = newTop;
		}

		internal void ApiPushValue(int idx)
		{
			Push(Get(idx));
		}

		internal void ApiRotate(int idx, int n)
		{
			NativeFrame f = Cur;
			int start = Abs(idx) - 1;
			int end = f.Top - 1;
			if (start < 0 || start > end)
			{
				throw Error("invalid stack index");
			}

			int segment = end - start + 1;
			n %= segment;
			if (n < 0)
			{
				n += segment;
			}

			if (n == 0)
			{
				return;
			}

			Span<LuaValue> span = f.Slots.AsSpan(start, segment);
			span.Reverse();
			span[..n].Reverse();
			span[n..].Reverse();
		}

		internal void ApiCopy(int from, int to)
		{
			Set(to, Get(from));
		}

		internal int ApiIsNumber(int idx)
		{
			return TryNumber(Get(idx), out _) ? 1 : 0;
		}

		internal int ApiIsString(int idx)
		{
			LuaValueType t = Get(idx).Type;
			return t is LuaValueType.String or LuaValueType.Number ? 1 : 0;
		}

		internal int ApiIsCFunction(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type == LuaValueType.Function && v.Read<LuaFunction>() is not LuaClosure ? 1 : 0;
		}

		internal int ApiIsInteger(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type == LuaValueType.Number && TryInteger(v.Read<double>(), out _) ? 1 : 0;
		}

		internal int ApiIsUserData(int idx)
		{
			LuaValueType t = Get(idx).Type;
			return t is LuaValueType.UserData or LuaValueType.LightUserData ? 1 : 0;
		}

		internal int ApiType(int idx)
		{
			return IsValid(idx) ? TypeCode(Get(idx)) : TypeNone;
		}

		internal double ApiToNumber(int idx, IntPtr isnum)
		{
			bool ok = TryNumber(Get(idx), out double d);
			if (isnum != IntPtr.Zero)
			{
				Marshal.WriteInt32(isnum, ok ? 1 : 0);
			}

			return ok ? d : 0;
		}

		internal long ApiToInteger(int idx, IntPtr isnum)
		{
			bool ok = TryInteger(Get(idx), out long n);
			if (isnum != IntPtr.Zero)
			{
				Marshal.WriteInt32(isnum, ok ? 1 : 0);
			}

			return ok ? n : 0;
		}

		internal int ApiToBoolean(int idx)
		{
			return Get(idx).ToBoolean() ? 1 : 0;
		}

		internal IntPtr ApiToLString(int idx, IntPtr len)
		{
			LuaValue v = Get(idx);
			string s;
			if (v.Type == LuaValueType.String)
			{
				s = v.Read<string>();
			}
			else if (v.Type == LuaValueType.Number)
			{
				s = v.ToString();
				if (IsValid(idx) && idx > RegistryIndex)
				{
					Set(idx, s);
				}
			}
			else
			{
				if (len != IntPtr.Zero)
				{
					Marshal.WriteIntPtr(len, IntPtr.Zero);
				}

				return IntPtr.Zero;
			}
			NativeString native = LuaBytes.Native(s);
			if (len != IntPtr.Zero)
			{
				Marshal.WriteIntPtr(len, native.Length);
			}

			return native.Pointer;
		}

		internal ulong ApiRawLen(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type switch
			{
				LuaValueType.String => (ulong)LuaBytes.ByteLength(v.Read<string>()),
				LuaValueType.Table => (ulong)Border(v.Read<LuaTable>()),
				LuaValueType.UserData => v.TryRead<NativeUserData>(out NativeUserData? ud) ? ud.Size : 0,
				LuaValueType.Nil or LuaValueType.Boolean or LuaValueType.Number or LuaValueType.Function or LuaValueType.Thread or LuaValueType.LightUserData => 0,
				_ => 0,
			};
		}

		internal IntPtr ApiToCFunction(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type == LuaValueType.Function && _cFunctions.TryGetValue(v.Read<LuaFunction>(), out StrongBox<nint>? box)
				? box.Value
				: nint.Zero;
		}

		internal IntPtr ApiToUserData(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type == LuaValueType.UserData && v.TryRead<NativeUserData>(out NativeUserData? ud)
				? ud.Block
				: v.Type == LuaValueType.LightUserData && v.TryRead<LightPtr>(out LightPtr? light) ? light.Pointer : nint.Zero;
		}

		[SuppressMessage("Reliability", "CA2000", Justification = "The thread is owned by the Lua runtime, not created here.")]
		internal IntPtr ApiToThread(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type != LuaValueType.Thread || !v.TryRead<LuaState>(out LuaState? s)
				? nint.Zero
				: ReferenceEquals(s, _state.MainThread)
				? _L
				: _threadOf.TryGetValue(s, out NativeThread? known)
				? known.Pointer
				: s.IsCoroutine ? RegisterThread(_state.CreateThread(), s).Pointer : _L;
		}

		internal IntPtr ApiNewThread()
		{
			NativeThread native = RegisterThread(_state.CreateThread(), null);
			Push(native.Identity);
			return native.Pointer;
		}

		internal void ApiXMove(IntPtr to, int n)
		{
			NativeFrame src = Cur;
			NativeFrame dst = FrameOf(to);
			if (ReferenceEquals(src, dst) || n == 0)
			{
				return;
			}

			if (n < 0 || n > src.Top)
			{
				throw Error("stack underflow in lua_xmove");
			}

			dst.Ensure(n);
			Array.Copy(src.Slots, src.Top - n, dst.Slots, dst.Top, n);
			Array.Clear(src.Slots, src.Top - n, n);
			src.Top -= n;
			dst.Top += n;
		}

		internal void ApiCloseThread()
		{
			NativeThread? thread = _activeThread;
			if (thread == null)
			{
				return;
			}

			ApiSetTop(0);
			thread.Frame.Pending = null;
			if (!ReferenceEquals(thread.Coroutine, thread.Identity))
			{
				thread.Coroutine = null;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal int ApiResume(int narg, IntPtr nres)
		{
			NativeThread? thread = _activeThread;
			NativeFrame f = Cur;
			if (nres != IntPtr.Zero)
			{
				Marshal.WriteInt32(nres, 0);
			}

			if (thread == null)
			{
				return ResumeFailed(f, "cannot resume non-suspended coroutine");
			}

			if (narg < 0 || narg > f.Top)
			{
				return ResumeFailed(f, "stack underflow in lua_resume");
			}

			LuaState? co = thread.Coroutine;
			if (co == null || co.GetStatus() == LuaThreadStatus.Dead)
			{
				if (ReferenceEquals(co, thread.Identity))
				{
					return ResumeFailed(f, "cannot resume dead coroutine");
				}

				int fnIndex = f.Top - narg - 1;
				if (fnIndex < 0 || !f.Slots[fnIndex].TryRead<LuaFunction>(out LuaFunction? fn))
				{
					return ResumeFailed(f, "cannot resume dead coroutine");
				}

				co = _state.CreateCoroutine(fn, true);
				thread.Coroutine = co;
				Array.Copy(f.Slots, fnIndex + 1, f.Slots, fnIndex, narg);
				f.Slots[--f.Top] = default;
			}
			else if (co.GetStatus() != LuaThreadStatus.Suspended)
			{
				return ResumeFailed(f, "cannot resume non-suspended coroutine");
			}
			if (_resume == null)
			{
				return ResumeFailed(f, "coroutine library is unavailable");
			}

			LuaValue[] args = new LuaValue[narg + 1];
			args[0] = co;
			PopN(narg).CopyTo(args, 1);
			LuaValue[] results;
			try
			{
				results = Run(f.Thread.CallAsync(_resume, args));
			}
			catch (Exception e)
			{
				ApiSetTop(0);
				Push(e is LuaRuntimeException r && r.InnerException == null ? r.ErrorObject : (LuaValue)e.Message);
				return 2;
			}
			if (results.Length == 0 || !results[0].ToBoolean())
			{
				ApiSetTop(0);
				Push(results.Length > 1 ? results[1] : LuaValue.Nil);
				return 2;
			}
			f.Ensure(results.Length);
			for (int i = 1; i < results.Length; i++)
			{
				f.Slots[f.Top++] = results[i];
			}

			if (nres != IntPtr.Zero)
			{
				Marshal.WriteInt32(nres, results.Length - 1);
			}

			return co.GetStatus() == LuaThreadStatus.Suspended ? 1 : 0;
		}

		private static int ResumeFailed(NativeFrame f, string message)
		{
			f.Ensure(1);
			f.Slots[f.Top++] = message;
			return 2;
		}

		internal IntPtr ApiToPointer(int idx)
		{
			LuaValue v = Get(idx);
			return v.Type switch
			{
				LuaValueType.UserData => v.TryRead<NativeUserData>(out NativeUserData? ud) ? ud.Block : IdOf(v.Read<object>()),
				LuaValueType.LightUserData => v.TryRead<LightPtr>(out LightPtr? light) ? light.Pointer : IdOf(v.Read<object>()),
				LuaValueType.String => LuaBytes.Native(v.Read<string>()).Pointer,
				LuaValueType.Table or LuaValueType.Function or LuaValueType.Thread => IdOf(v.Read<object>()),
				LuaValueType.Nil or LuaValueType.Boolean or LuaValueType.Number => IntPtr.Zero,
				_ => IntPtr.Zero,
			};
		}

		internal void ApiArith(int op)
		{
			LuaState thread = Cur.Thread;
			if (op is 12 or 13)
			{
				LuaValue a = Pop();
				Push(op == 12 ? Run(thread.UnmAsync(a)) : BitNot(thread, a));
				return;
			}
			LuaValue y = Pop();
			LuaValue x = Pop();
			LuaValue r = op switch
			{
				0 => Run(thread.AddAsync(x, y)),
				1 => Run(thread.SubAsync(x, y)),
				2 => Run(thread.MulAsync(x, y)),
				3 => Run(thread.ModAsync(x, y)),
				4 => Run(thread.PowAsync(x, y)),
				5 => Run(thread.DivAsync(x, y)),
				6 => IntDiv(thread, x, y),
				7 or 8 or 9 or 10 or 11 => Bitwise(thread, op, x, y),
				_ => throw Error("invalid arithmetic operator"),
			};
			Push(r);
		}

		private LuaValue IntDiv(LuaState thread, LuaValue x, LuaValue y)
		{
			return TryNumber(x, out double a) && TryNumber(y, out double b)
				? (LuaValue)Math.Floor(a / b)
				: BinaryMetamethod(thread, "__idiv", x, y, "perform arithmetic on");
		}

		private LuaValue Bitwise(LuaState thread, int op, LuaValue x, LuaValue y)
		{
			string[] events = ["__band", "__bor", "__bxor", "__shl", "__shr"];
			string ev = events[op - 7];
			if (!TryNumber(x, out double dx) || !TryNumber(y, out double dy))
			{
				return BinaryMetamethod(thread, ev, x, y, "perform bitwise operation on");
			}

			if (!TryInteger(dx, out long a) || !TryInteger(dy, out long b))
			{
				LuaValue mm = Metamethod(x, ev);
				if (mm.Type == LuaValueType.Nil)
				{
					mm = Metamethod(y, ev);
				}

				return mm.Type != LuaValueType.Nil ? First(Run(thread.CallAsync(mm, [x, y]))) : throw Error("number has no integer representation");
			}
			return op switch
			{
				7 => Integer(a & b),
				8 => Integer(a | b),
				9 => Integer(a ^ b),
				10 => Integer(ShiftLeft(a, b)),
				_ => Integer(ShiftLeft(a, b == long.MinValue ? long.MaxValue : -b)),
			};
		}

		private static long ShiftLeft(long x, long y)
		{
			return y is <= -64 or >= 64 ? 0 : y >= 0 ? (long)((ulong)x << (int)y) : (long)((ulong)x >> (int)-y);
		}

		private LuaValue BitNot(LuaState thread, LuaValue x)
		{
			if (TryNumber(x, out double d))
			{
				return TryInteger(d, out long n) ? Integer(~n) : throw Error("number has no integer representation");
			}
			LuaValue mm = Metamethod(x, "__bnot");
			return mm.Type != LuaValueType.Nil
				? First(Run(thread.CallAsync(mm, [x, x])))
				: throw Error($"attempt to perform bitwise operation on a {TypeName(x)} value");
		}

		private LuaValue BinaryMetamethod(LuaState thread, string ev, LuaValue x, LuaValue y, string verb)
		{
			LuaValue mm = Metamethod(x, ev);
			if (mm.Type == LuaValueType.Nil)
			{
				mm = Metamethod(y, ev);
			}

			if (mm.Type == LuaValueType.Nil)
			{
				LuaValue bad = TryNumber(x, out _) ? y : x;
				throw Error($"attempt to {verb} a {TypeName(bad)} value");
			}
			return First(Run(thread.CallAsync(mm, [x, y])));
		}

		private static LuaValue First(LuaValue[] values)
		{
			return values.Length > 0 ? values[0] : LuaValue.Nil;
		}

		internal int ApiRawEqual(int a, int b)
		{
			return !IsValid(a) || !IsValid(b) ? 0 : Get(a) == Get(b) ? 1 : 0;
		}

		internal int ApiCompare(int a, int b, int op)
		{
			if (!IsValid(a) || !IsValid(b))
			{
				return 0;
			}

			LuaValue x = Get(a);
			LuaValue y = Get(b);
			LuaState thread = Cur.Thread;
			return op switch
			{
				0 => Run(thread.EqualsAsync(x, y)) ? 1 : 0,
				1 => Run(thread.LessThanAsync(x, y)) ? 1 : 0,
				2 => Run(thread.LessThanOrEqualsAsync(x, y)) ? 1 : 0,
				_ => throw Error("invalid comparison operator"),
			};
		}

		internal void ApiPushNil()
		{
			Push(LuaValue.Nil);
		}

		internal void ApiPushNumber(double n)
		{
			Push(n);
		}

		internal void ApiPushInteger(long n)
		{
			Push(Integer(n));
		}

		internal IntPtr ApiPushLString(IntPtr s, nuint len)
		{
			string str = LuaBytes.FromPointer(s, len, true);
			Push(str);
			return LuaBytes.Native(str).Pointer;
		}

		internal void ApiPushCClosure(IntPtr fn, int n, IntPtr name)
		{
			string fname = LuaBytes.FromCString(name) ?? "?";
			if (n <= 0)
			{
				Push(LightFunction(fn, fname));
				return;
			}
			Push(Wrap(fn, PopN(n), fname));
		}

		internal void ApiPushBoolean(int b)
		{
			Push(b != 0);
		}

		internal void ApiPushLightUserData(IntPtr p)
		{
			Push(LuaValue.FromObject(Light(p)));
		}

		internal int ApiPushThread()
		{
			LuaState thread = _activeThread?.Identity ?? Cur.Thread;
			Push(thread);
			return ReferenceEquals(thread, _state.MainThread) ? 1 : 0;
		}

		internal int ApiGetGlobal(IntPtr name, nuint len)
		{
			LuaValue v = Run(Cur.Thread.GetTableAsync(_state.Environment, LuaBytes.FromPointer(name, len)));
			Push(v);
			return TypeCode(v);
		}

		internal int ApiGetTable(int idx)
		{
			LuaValue t = Get(idx);
			LuaValue key = Pop();
			LuaValue v = Run(Cur.Thread.GetTableAsync(t, key));
			Push(v);
			return TypeCode(v);
		}

		internal int ApiGetField(int idx, IntPtr k, nuint len)
		{
			LuaValue t = Get(idx);
			LuaValue v = Run(Cur.Thread.GetTableAsync(t, LuaBytes.FromPointer(k, len)));
			Push(v);
			return TypeCode(v);
		}

		internal int ApiGetI(int idx, long n)
		{
			LuaValue t = Get(idx);
			LuaValue v = Run(Cur.Thread.GetTableAsync(t, Integer(n)));
			Push(v);
			return TypeCode(v);
		}

		internal int ApiRawGet(int idx)
		{
			LuaTable t = TableAt(idx);
			LuaValue v = RawGet(t, Pop());
			Push(v);
			return TypeCode(v);
		}

		internal int ApiRawGetI(int idx, long n)
		{
			LuaValue v = RawGet(TableAt(idx), Integer(n));
			Push(v);
			return TypeCode(v);
		}

		internal int ApiRawGetP(int idx, IntPtr p)
		{
			LuaTable t = TableAt(idx);
			LuaValue v = _lightPointers.TryGetValue(p, out WeakReference<LightPtr>? weak) && weak.TryGetTarget(out LightPtr? light) ? RawGet(t, LuaValue.FromObject(light)) : LuaValue.Nil;
			Push(v);
			return TypeCode(v);
		}

		internal void ApiCreateTable(int narr, int nrec)
		{
			Push(new LuaTable(Math.Max(narr, 0), Math.Max(nrec, 0)));
		}

		internal IntPtr ApiNewUserData(nuint size, int nuv)
		{
			NativeUserData ud = new(this, size, Math.Max(nuv, 0));
			Push(LuaValue.FromUserData(ud));
			return ud.Block;
		}

		internal int ApiGetMetatable(int idx)
		{
			LuaTable? mt = MetatableOf(Get(idx));
			if (mt == null)
			{
				return 0;
			}

			Push(mt);
			return 1;
		}

		internal int ApiGetIUserValue(int idx, int n)
		{
			LuaValue v = Get(idx);
			if (v.Type == LuaValueType.UserData && v.TryRead<NativeUserData>(out NativeUserData? ud) && n >= 1 && n <= ud.UserValues.Length)
			{
				LuaValue uv = ud.UserValues[n - 1];
				Push(uv);
				return TypeCode(uv);
			}
			Push(LuaValue.Nil);
			return TypeNone;
		}

		internal void ApiSetGlobal(IntPtr name, nuint len)
		{
			string key = LuaBytes.FromPointer(name, len);
			LuaValue v = Pop();
			Run(Cur.Thread.SetTableAsync(_state.Environment, key, v));
		}

		internal void ApiSetTable(int idx)
		{
			LuaValue t = Get(idx);
			LuaValue v = Pop();
			LuaValue key = Pop();
			Run(Cur.Thread.SetTableAsync(t, key, v));
		}

		internal void ApiSetField(int idx, IntPtr k, nuint len)
		{
			LuaValue t = Get(idx);
			string key = LuaBytes.FromPointer(k, len);
			LuaValue v = Pop();
			Run(Cur.Thread.SetTableAsync(t, key, v));
		}

		internal void ApiSetI(int idx, long n)
		{
			LuaValue t = Get(idx);
			LuaValue v = Pop();
			Run(Cur.Thread.SetTableAsync(t, Integer(n), v));
		}

		internal void ApiRawSet(int idx)
		{
			LuaTable t = TableAt(idx);
			LuaValue v = Pop();
			LuaValue key = CheckKey(Pop());
			t[key] = v;
		}

		internal void ApiRawSetI(int idx, long n)
		{
			LuaTable t = TableAt(idx);
			LuaValue v = Pop();
			t[Integer(n)] = v;
		}

		internal void ApiRawSetP(int idx, IntPtr p)
		{
			LuaTable t = TableAt(idx);
			LuaValue v = Pop();
			t[LuaValue.FromObject(Light(p))] = v;
		}

		internal int ApiSetMetatable(int idx)
		{
			LuaValue target = Get(idx);
			LuaValue mtValue = Pop();
			LuaTable? mt = null;
			if (mtValue.Type == LuaValueType.Table)
			{
				mt = mtValue.Read<LuaTable>();
			}
			else if (mtValue.Type != LuaValueType.Nil)
			{
				throw Error("table expected");
			}

			if (target.Type == LuaValueType.Table)
			{
				target.Read<LuaTable>().Metatable = mt;
			}
			else if (target.Type == LuaValueType.UserData && target.TryRead<ILuaUserData>(out ILuaUserData? ud))
			{
				ud.Metatable = mt;
				if (ud is NativeUserData native && !native.HasFinalizer && mt != null && mt.TryGetValue("__gc", out LuaValue gc) && gc.Type != LuaValueType.Nil)
				{
					TrackFinalizer(native);
				}
			}
			else if (target.Type == LuaValueType.String)
			{
				_stringMetatable = mt;
			}

			return 1;
		}

		internal int ApiSetIUserValue(int idx, int n)
		{
			LuaValue target = Get(idx);
			LuaValue v = Pop();
			if (target.Type == LuaValueType.UserData && target.TryRead<NativeUserData>(out NativeUserData? ud) && n >= 1 && n <= ud.UserValues.Length)
			{
				ud.UserValues[n - 1] = v;
				return 1;
			}
			return 0;
		}

		internal void ApiCall(int nargs, int nresults)
		{
			NativeFrame f = Cur;
			LuaValue[] args = PopN(nargs);
			LuaValue func = Pop();
			LuaValue[] results = Run(f.Thread.CallAsync(func, args));
			PushResults(results, 0, nresults);
		}

		internal int ApiPCall(int nargs, int nresults, int errfunc)
		{
			NativeFrame f = Cur;
			LuaValue handler = errfunc != 0 ? Get(errfunc) : LuaValue.Nil;
			LuaValue[] args = PopN(nargs);
			LuaValue func = Pop();
			if (_pcall == null)
			{
				LuaValue[] direct = Run(f.Thread.CallAsync(func, args));
				PushResults(direct, 0, nresults);
				return 0;
			}
			LuaValue[] callArgs = new LuaValue[args.Length + 1];
			callArgs[0] = func;
			args.CopyTo(callArgs, 1);
			LuaValue[] results = Run(f.Thread.CallAsync(_pcall, callArgs));
			if (results.Length > 0 && results[0].ToBoolean())
			{
				PushResults(results, 1, nresults);
				return 0;
			}
			LuaValue err = results.Length > 1 ? results[1] : LuaValue.Nil;
			if (handler.Type == LuaValueType.Nil)
			{
				Push(err);
				return 2;
			}
			LuaValue[] handled = Run(f.Thread.CallAsync(_pcall, [handler, err]));
			if (handled.Length > 0 && handled[0].ToBoolean())
			{
				Push(handled.Length > 1 ? handled[1] : LuaValue.Nil);
				return 2;
			}
			Push(handled.Length > 1 ? handled[1] : LuaValue.Nil);
			return 5;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal int ApiLoad(IntPtr buf, nuint size, IntPtr chunkname, nuint namelen, IntPtr mode)
		{
			byte[] bytes = LuaBytes.CopyBytes(buf, size);
			string name = LuaBytes.FromPointer(chunkname, namelen);
			string m = LuaBytes.FromCString(mode) ?? "bt";
			try
			{
				Push(Cur.Thread.Load(bytes, name, m, null));
				return 0;
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception e)
			{
				Push(e.Message);
				return 3;
			}
		}

		internal int ApiDump(IntPtr outp, IntPtr outsz)
		{
			LuaValue v = Get(-1);
			if (v.Type != LuaValueType.Function || v.Read<LuaFunction>() is not LuaClosure closure)
			{
				return 1;
			}

			byte[] bytes = closure.Proto.ToBytecode();
			nint block = Marshal.AllocHGlobal(Math.Max(bytes.Length, 1));
			Marshal.Copy(bytes, 0, block, bytes.Length);
			Marshal.WriteIntPtr(outp, block);
			Marshal.WriteIntPtr(outsz, bytes.Length);
			return 0;
		}

		internal static void ApiFree(IntPtr p)
		{
			if (p != IntPtr.Zero)
			{
				Marshal.FreeHGlobal(p);
			}
		}

		internal int ApiNext(int idx)
		{
			LuaTable t = TableAt(idx);
			LuaValue key = Pop();
			if (t.TryGetNext(key, out KeyValuePair<LuaValue, LuaValue> pair))
			{
				Push(pair.Key);
				Push(pair.Value);
				return 1;
			}
			return 0;
		}

		internal void ApiConcat(int n)
		{
			if (n == 0)
			{
				Push(string.Empty);
				return;
			}
			if (n == 1)
			{
				return;
			}

			LuaValue[] values = PopN(n);
			Push(Run(Cur.Thread.ConcatAsync(values)));
		}

		internal void ApiLen(int idx)
		{
			LuaValue v = Get(idx);
			if (v.Type == LuaValueType.String)
			{
				Push(LuaBytes.ByteLength(v.Read<string>()));
				return;
			}
			if (v.Type == LuaValueType.Table)
			{
				LuaTable t = v.Read<LuaTable>();
				LuaValue mm = Metamethod(v, "__len");
				if (mm.Type == LuaValueType.Nil)
				{
					Push(Border(t));
					return;
				}
				Push(First(Run(Cur.Thread.CallAsync(mm, [v]))));
				return;
			}
			Push(Run(Cur.Thread.LenAsync(v)));
		}

		internal nuint ApiStringToNumber(IntPtr s, nuint len)
		{
			if (!LuaBytes.TryParseNumber(LuaBytes.FromPointer(s, len), out double d))
			{
				return 0;
			}

			Push(d);
			return len + 1;
		}

		internal int ApiGc(int what)
		{
			switch (what)
			{
				case 2:
					GC.Collect();
					GC.WaitForPendingFinalizers();
					GC.Collect();
					DrainFinalizers(Cur.Thread);
					return 0;
				case 3:
					return (int)Math.Min(GC.GetTotalMemory(false) / 1024, int.MaxValue);
				case 4:
					return (int)(GC.GetTotalMemory(false) % 1024);
				case 5:
					GC.Collect(0);
					DrainFinalizers(Cur.Thread);
					return 0;
				case 6:
					return 200;
				case 7:
					return 100;
				case 9:
					return 1;
				case 10:
				case 11:
					return 11;
				default:
					return 0;
			}
		}

		internal void ApiToClose(int idx)
		{
			NativeFrame f = Cur;
			int slot = Abs(idx);
			if (slot <= 0 || slot > f.Top)
			{
				throw Error("invalid stack index");
			}

			LuaValue v = f.Slots[slot - 1];
			if (v.ToBoolean() && Metamethod(v, "__close").Type == LuaValueType.Nil)
			{
				throw Error("variable got a non-closable value");
			}

			f.Tbc ??= [];
			f.Tbc.Add(slot);
		}

		internal void ApiCloseSlot(int idx)
		{
			NativeFrame f = Cur;
			int slot = Abs(idx);
			if (slot <= 0 || slot > f.Top)
			{
				throw Error("invalid stack index");
			}

			if (f.Tbc != null)
			{
				int at = f.Tbc.LastIndexOf(slot);
				if (at >= 0)
				{
					f.Tbc.RemoveAt(at);
					CallClose(f, f.Slots[slot - 1], LuaValue.Nil);
				}
			}
			f.Slots[slot - 1] = LuaValue.Nil;
		}

		internal void ApiWarning(IntPtr msg, nuint len, int tocont)
		{
			string text = LuaBytes.FromPointer(msg, len);
			if (_warning == null || _warning.Length == 0)
			{
				if (tocont == 0 && text.Length > 0 && text[0] == '@')
				{
					if (text == "@on")
					{
						_warningsOn = true;
					}
					else if (text == "@off")
					{
						_warningsOn = false;
					}

					return;
				}
			}
			_warning ??= new StringBuilder();
			_ = _warning.Append(text);
			if (tocont != 0)
			{
				return;
			}

			string full = _warning.ToString();
			_ = _warning.Clear();
			if (_warningsOn)
			{
				Warn(full);
			}
		}

		internal int ApiGetStack(int level, IntPtr ar)
		{
			if (level < 0)
			{
				return 0;
			}

			ReadOnlySpan<CallStackFrame> frames = Cur.Thread.GetCallStackFrames();
			int index = frames.Length - 1 - level;
			if (index < 0)
			{
				return 0;
			}

			Marshal.WriteIntPtr(ar, 128, index + 1);
			return 1;
		}

		internal int ApiGetInfo(IntPtr whatPtr, IntPtr ar)
		{
			string what = LuaBytes.FromCString(whatPtr) ?? string.Empty;
			LuaState thread = Cur.Thread;
			LuaFunction? function;
			int frameIndex = -1;
			ReadOnlySpan<CallStackFrame> frames = default;
			if (what.StartsWith('>'))
			{
				what = what[1..];
				LuaValue fv = Pop();
				if (fv.Type != LuaValueType.Function)
				{
					throw Error("function expected");
				}

				function = fv.Read<LuaFunction>();
			}
			else
			{
				frames = thread.GetCallStackFrames();
				frameIndex = (int)Marshal.ReadIntPtr(ar, 128) - 1;
				if (frameIndex < 0 || frameIndex >= frames.Length)
				{
					return 0;
				}

				function = frames[frameIndex].Function;
			}
			LuaClosure? closure = function as LuaClosure;
			int ok = 1;
			foreach (char c in what)
			{
				switch (c)
				{
					case 'S':
						WriteSource(ar, closure);
						break;
					case 'l':
						{
							int line = -1;
							if (closure != null && frameIndex >= 0 && frameIndex + 1 < frames.Length)
							{
								int pc = frames[frameIndex + 1].CallerInstructionIndex;
								ReadOnlySpan<int> lines = closure.Proto.LineInfo;
								if (pc >= 0 && pc < lines.Length)
								{
									line = lines[pc];
								}
							}
							Marshal.WriteInt32(ar, 48, line);
							break;
						}
					case 'u':
						if (closure != null)
						{
							Marshal.WriteByte(ar, 60, (byte)Math.Min(closure.UpValues.Length, 255));
							Marshal.WriteByte(ar, 61, (byte)Math.Min(closure.Proto.ParameterCount, 255));
							Marshal.WriteByte(ar, 62, closure.Proto.HasVariableArguments ? (byte)1 : (byte)0);
						}
						else
						{
							int ups = function is CSharpClosure cs ? cs.UpValues.Length : 0;
							Marshal.WriteByte(ar, 60, (byte)Math.Min(ups, 255));
							Marshal.WriteByte(ar, 61, 0);
							Marshal.WriteByte(ar, 62, 1);
						}
						break;
					case 'n':
						{
							string? name = null;
							string? namewhat = null;
							if (frameIndex > 0 && frames[frameIndex - 1].Function is LuaClosure caller)
							{
								namewhat = FuncName(caller.Proto, frames[frameIndex].CallerInstructionIndex, out name);
							}

							if (namewhat == null)
							{
								namewhat = string.Empty;
								name = null;
							}
							else if (name == "?")
							{
								name = function.Name;
							}

							Marshal.WriteIntPtr(ar, 8, name != null ? LuaBytes.Native(name).Pointer : IntPtr.Zero);
							Marshal.WriteIntPtr(ar, 16, LuaBytes.Native(namewhat).Pointer);
							break;
						}
					case 't':
						Marshal.WriteByte(ar, 63, 0);
						break;
					case 'r':
						Marshal.WriteInt16(ar, 64, 0);
						Marshal.WriteInt16(ar, 66, 0);
						break;
					case 'f':
					case 'L':
						break;
					default:
						ok = 0;
						break;
				}
			}
			if (what.Contains('f', StringComparison.Ordinal))
			{
				Push(function);
			}

			if (what.Contains('L', StringComparison.Ordinal))
			{
				if (closure == null)
				{
					Push(LuaValue.Nil);
				}
				else
				{
					LuaTable lines = new();
					foreach (int line in closure.Proto.LineInfo)
					{
						lines[line] = true;
					}

					Push(lines);
				}
			}
			return ok;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static string? FuncName(Prototype proto, int pc, out string? name)
		{
			name = null;
			if (GetFuncNameMethod == null || pc < 0 || pc >= proto.Code.Length)
			{
				return null;
			}

			try
			{
				object?[] args = [proto, pc, null];
				string? result = (string?)GetFuncNameMethod.Invoke(null, args);
				name = (string?)args[2];
				return result;
			}
			catch (Exception)
			{
				return null;
			}
		}

		private static void WriteSource(IntPtr ar, LuaClosure? closure)
		{
			string source;
			string what;
			int lineDefined;
			int lastLineDefined;
			if (closure != null)
			{
				source = closure.Proto.ChunkName;
				lineDefined = closure.Proto.LineDefined;
				lastLineDefined = closure.Proto.LastLineDefined;
				what = lineDefined == 0 ? "main" : "Lua";
			}
			else
			{
				source = "=[C]";
				lineDefined = -1;
				lastLineDefined = -1;
				what = "C";
			}
			NativeString native = LuaBytes.Native(source);
			Marshal.WriteIntPtr(ar, 24, LuaBytes.Native(what).Pointer);
			Marshal.WriteIntPtr(ar, 32, native.Pointer);
			Marshal.WriteIntPtr(ar, 40, native.Length);
			Marshal.WriteInt32(ar, 52, lineDefined);
			Marshal.WriteInt32(ar, 56, lastLineDefined);
			byte[] shortSrc = LuaBytes.Encode(LuaBytes.ChunkId(source));
			int n = Math.Min(shortSrc.Length, 59);
			Marshal.Copy(shortSrc, 0, ar + 68, n);
			Marshal.WriteByte(ar, 68 + n, 0);
		}

		internal IntPtr ApiGetUpvalue(int funcIndex, int n)
		{
			LuaValue v = Get(funcIndex);
			if (v.Type != LuaValueType.Function)
			{
				return IntPtr.Zero;
			}

			LuaFunction fn = v.Read<LuaFunction>();
			if (fn is LuaClosure closure)
			{
				ReadOnlySpan<UpValue> ups = closure.UpValues;
				if (n < 1 || n > ups.Length)
				{
					return IntPtr.Zero;
				}

				Push(ups[n - 1].GetValue());
				return LuaBytes.Native(UpvalueName(closure, n)).Pointer;
			}
			if (fn is CSharpClosure cs && n >= 1 && n <= cs.UpValues.Length)
			{
				Push(cs.UpValues[n - 1]);
				return LuaBytes.Native(string.Empty).Pointer;
			}
			return IntPtr.Zero;
		}

		internal IntPtr ApiSetUpvalue(int funcIndex, int n)
		{
			LuaValue v = Get(funcIndex);
			if (v.Type != LuaValueType.Function)
			{
				return IntPtr.Zero;
			}

			LuaFunction fn = v.Read<LuaFunction>();
			if (fn is LuaClosure closure)
			{
				ReadOnlySpan<UpValue> ups = closure.UpValues;
				if (n < 1 || n > ups.Length)
				{
					return IntPtr.Zero;
				}

				ups[n - 1].SetValue(Pop());
				return LuaBytes.Native(UpvalueName(closure, n)).Pointer;
			}
			if (fn is CSharpClosure cs && n >= 1 && n <= cs.UpValues.Length)
			{
				cs.UpValues[n - 1] = Pop();
				return LuaBytes.Native(string.Empty).Pointer;
			}
			return IntPtr.Zero;
		}

		private static string UpvalueName(LuaClosure closure, int n)
		{
			ReadOnlySpan<UpValueDesc> descs = closure.Proto.UpValues;
			return n - 1 < descs.Length && !string.IsNullOrEmpty(descs[n - 1].Name) ? descs[n - 1].Name : "(no name)";
		}

		internal IntPtr ApiUpvalueId(int funcIndex, int n)
		{
			LuaValue v = Get(funcIndex);
			if (v.Type != LuaValueType.Function)
			{
				return IntPtr.Zero;
			}

			LuaFunction fn = v.Read<LuaFunction>();
			if (fn is LuaClosure closure)
			{
				ReadOnlySpan<UpValue> ups = closure.UpValues;
				return n >= 1 && n <= ups.Length ? IdOf(ups[n - 1]) : IntPtr.Zero;
			}
			return fn is CSharpClosure cs && n >= 1 && n <= cs.UpValues.Length ? IdOf(cs.UpValues) + (n * 8) : nint.Zero;
		}

		internal void ApiTraceback(IntPtr L1, IntPtr msg, nuint len, int hasmsg, int level)
		{
			LuaValue message = hasmsg != 0 ? (LuaValue)LuaBytes.FromPointer(msg, len) : LuaValue.Nil;
			LuaState target = L1 == _activeL || L1 == IntPtr.Zero
				? _activeThread?.Coroutine ?? Cur.Thread
				: L1 == _L ? MainCur.Thread : ThreadOf(L1) is { } nt ? nt.Coroutine ?? nt.Frame.Thread : Cur.Thread;
			Push(Traceback.CreateTracebackMessage(target, message, Math.Max(level, 0)));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		internal int ApiLoadFile(IntPtr name, nuint len, IntPtr mode)
		{
			string path = LuaBytes.FromPointer(name, len);
			string m = LuaBytes.FromCString(mode) ?? "bt";
			try
			{
				Push(Run(Cur.Thread.LoadFileAsync(path, m, null, CancellationToken.None)));
				return 0;
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
			{
				Push($"cannot open {path}");
				return 6;
			}
			catch (Exception e)
			{
				Push(e.Message);
				return 3;
			}
		}

		internal void ApiOpenLib(IntPtr namePtr)
		{
			string name = LuaBytes.FromCString(namePtr) ?? string.Empty;
			LuaTable env = _state.Environment;
			if (name == "_G")
			{
				Push(env);
				return;
			}
			if (env.TryGetValue(name, out LuaValue v) && v.Type == LuaValueType.Table)
			{
				Push(v);
				return;
			}
			if (_state.LoadedModules.TryGetValue(name, out LuaValue loaded) && loaded.Type == LuaValueType.Table)
			{
				Push(loaded);
				return;
			}
			Push(new LuaTable());
		}
	}
}

using System.Runtime.InteropServices;
using Lua;

namespace OpenSpeaker.Integrations.Extensions.Native
{
	internal sealed class NativeUserData(NativeLuaHost host, nuint size, int userValueCount) : ILuaUserData
	{
		private readonly LuaValue[] _userValues = userValueCount > 0 ? new LuaValue[userValueCount] : [];
		private readonly NativeLuaHost _host = host;

		public IntPtr Block { get; private set; } = Marshal.AllocHGlobal((nint)Math.Max(size, 1));

		public nuint Size { get; } = size;

		public LuaTable? Metatable { get; set; }

		public Span<LuaValue> UserValues => _userValues;

		public bool HasFinalizer { get; set; }

		public bool Finalized { get; set; }

		~NativeUserData()
		{
			if (HasFinalizer && !Finalized && _host.QueueFinalizer(this))
			{
				GC.ReRegisterForFinalize(this);
				return;
			}
			nint block = Block;
			Block = IntPtr.Zero;
			if (block != IntPtr.Zero)
			{
				Marshal.FreeHGlobal(block);
			}
		}
	}

	internal sealed class LightPtr(IntPtr pointer)
	{
		public IntPtr Pointer { get; } = pointer;
	}
}

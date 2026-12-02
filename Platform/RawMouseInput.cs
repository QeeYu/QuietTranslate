using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace QuietTranslate;

// Windows sends legacy input normally. This sink observes mouse buttons and wheel only.
internal sealed class RawMouseInput : IDisposable
{
    private const int InputMessage = 0x00FF;
    private const uint MouseInput = 0, ReadInput = 0x10000003, InputSink = 0x100, Remove = 1;
    private static readonly int HeaderSize = Marshal.SizeOf<RawHeader>();
    private static readonly uint DeviceSize = (uint)Marshal.SizeOf<Device>();

    [StructLayout(LayoutKind.Sequential)]
    private struct Device { public ushort Page, Usage; public uint Flags; public IntPtr Target; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader { public uint Type, Size; public IntPtr Device, Parameter; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(ref Device input, uint count, uint deviceSize);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern uint GetRawInputBuffer(IntPtr buffer, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")]
    private static extern int GetMessageTime();
    [DllImport("user32.dll")]
    private static extern uint GetMessagePos();

    private readonly HwndSource window;
    private readonly Action<int, Native.Point, bool, long> handle;
    private const int Capacity = 4096;
    private readonly IntPtr buffer = Marshal.AllocHGlobal(Capacity);
    private bool leftDown;

    internal RawMouseInput(Action<int, Native.Point, bool, long> handle)
    {
        this.handle = handle;
        try
        {
            window = new HwndSource(new HwndSourceParameters("QuietTranslate.Mouse") { ParentWindow = new IntPtr(-3) });
            var device = new Device { Page = 1, Usage = 2, Flags = InputSink, Target = window.Handle };
            if (!RegisterRawInputDevices(ref device, 1, DeviceSize))
            {
                int error = Marshal.GetLastWin32Error();
                window.Dispose();
                throw new System.ComponentModel.Win32Exception(error);
            }
            window.AddHook(OnInput);
        }
        catch { Marshal.FreeHGlobal(buffer); throw; }
    }

    private IntPtr OnInput(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != InputMessage) return IntPtr.Zero;
        uint size = Capacity;
        uint read = GetRawInputData(lParam, ReadInput, buffer, ref size, (uint)HeaderSize);
        long now = Environment.TickCount64;
        long time = now - unchecked((uint)((int)now - GetMessageTime()));
        bool hadAction = read <= Capacity && read >= HeaderSize + 8 && Decode(buffer, time, queued: false);
        // Batch queued motion records on high polling-rate mice. Preserve packet order.
        if (!hadAction)
        {
            size = Capacity;
            uint count = GetRawInputBuffer(buffer, ref size, (uint)HeaderSize);
            int offset = 0;
            for (uint i = 0; count != uint.MaxValue && i < count && offset <= Capacity - HeaderSize; i++)
            {
                IntPtr packet = IntPtr.Add(buffer, offset);
                int length = Marshal.ReadInt32(packet, 4);
                if (length < HeaderSize || length > Capacity - offset) break;
                if (length >= HeaderSize + 8) Decode(packet, time, queued: true);
                offset += (length + IntPtr.Size - 1) & ~(IntPtr.Size - 1);
            }
        }
        // Let WPF pass WM_INPUT to DefWindowProc for Windows' foreground-input cleanup.
        return IntPtr.Zero;
    }

    private bool Decode(IntPtr packet, long time, bool queued)
    {
        if ((uint)Marshal.ReadInt32(packet) != MouseInput) return false;
        // RAWMOUSE's button union starts on a DWORD boundary after usFlags.
        ushort flags = unchecked((ushort)Marshal.ReadInt16(packet, HeaderSize + 4));
        if (flags == 0) return false;
        uint position = queued ? 0 : GetMessagePos();
        var point = queued ? Native.Cursor() : new Native.Point(unchecked((short)position), unchecked((short)(position >> 16)));
        ProcessButtons(flags, GetSystemMetrics(23) != 0, point, time);
        return true;
    }

    internal void ProcessButtons(ushort flags, bool swapButtons, Native.Point point, long time)
    {
        int primaryDown = swapButtons ? 0x4 : 0x1;
        int primaryUp = swapButtons ? 0x8 : 0x2;
        int secondaryDown = swapButtons ? 0x1 : 0x4;
        if ((flags & primaryDown) != 0) { leftDown = true; handle(0x201, point, true, time); }
        if ((flags & secondaryDown) != 0) handle(0x204, point, leftDown, time);
        if ((flags & 0x10) != 0) handle(0x207, point, leftDown, time);
        if ((flags & 0x140) != 0) handle(0x20B, point, leftDown, time);
        if ((flags & 0x400) != 0) handle(0x20A, point, leftDown, time);
        if ((flags & 0x800) != 0) handle(0x20E, point, leftDown, time);
        if ((flags & primaryUp) != 0) { leftDown = false; handle(0x202, point, false, time); }
    }

    public void Dispose()
    {
        var device = new Device { Page = 1, Usage = 2, Flags = Remove };
        RegisterRawInputDevices(ref device, 1, DeviceSize);
        window.Dispose();
        Marshal.FreeHGlobal(buffer);
    }
}

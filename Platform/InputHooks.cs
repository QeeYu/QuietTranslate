using System;
using System.Threading;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace QuietTranslate;

// Low-level hooks must keep pumping messages even while WPF is laying out a popup.
internal sealed class InputHooks : IDisposable
{
    // One registration per process. Consumers live on the application's UI dispatcher.
    private static InputHooks? shared;
    private static Subscription[] listeners = Array.Empty<Subscription>();
    private static Native.HookProc? keyboardListener;
    private IntPtr wheelHook;
    private Native.HookProc? wheelProc;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out uint value, uint flags);

    internal static bool NeedsWheelRedirect() => SystemParametersInfo(0x201C, 0, out uint routing, 0) && routing != 2;

    // Compatibility for Windows' focus-only wheel setting. Enabled only over a scrollable bubble.
    internal static void RedirectWheel(Func<Native.Point, int, bool>? redirect)
    {
        if (shared is not { } owner) return;
        owner.Pump.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            owner.ReleaseWheelHook();
            if (redirect == null) return;
            owner.wheelProc = (code, message, data) =>
            {
                if (code >= 0 && message.ToInt32() == 0x20A &&
                    redirect(Marshal.PtrToStructure<Native.Point>(data), (short)(Marshal.ReadInt32(data, 8) >> 16)))
                    return new IntPtr(1);
                return Native.CallNextHookEx(IntPtr.Zero, code, message, data);
            };
            owner.wheelHook = Native.SetWindowsHookEx(14, owner.wheelProc, Native.GetModuleHandle(null), 0);
        }));
    }

    private void ReleaseWheelHook()
    {
        if (wheelHook != IntPtr.Zero) Native.UnhookWindowsHookEx(wheelHook);
        wheelHook = IntPtr.Zero;
        wheelProc = null;
    }

    internal static IDisposable Listen(Action<int, Native.Point, bool, long> mouse, Native.HookProc? keyboard = null)
    {
        var ui = Dispatcher.CurrentDispatcher;
        shared ??= new InputHooks((kind, point, down, time) =>
        {
            var snapshot = Volatile.Read(ref listeners);
            if (snapshot.Length == 0) return;
            ui.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                foreach (var entry in snapshot)
                    if (entry.Active && time >= entry.Since) entry.Mouse(kind, point, down, time);
            }));
        }, (code, message, data) => Volatile.Read(ref keyboardListener)?.Invoke(code, message, data)
            ?? Native.CallNextHookEx(IntPtr.Zero, code, message, data));

        var listener = new Subscription(mouse, keyboard);
        Volatile.Write(ref listeners, listeners.Append(listener).ToArray());
        if (keyboard != null) Volatile.Write(ref keyboardListener, keyboard);
        return listener;
    }

    private sealed class Subscription(Action<int, Native.Point, bool, long> mouse, Native.HookProc? keyboard) : IDisposable
    {
        internal Action<int, Native.Point, bool, long> Mouse => mouse;
        internal bool Active { get; private set; } = true;
        internal long Since { get; } = Environment.TickCount64;

        public void Dispose()
        {
            if (!Active) return;
            Active = false;
            Volatile.Write(ref listeners, listeners.Where(x => x != this).ToArray());
            if (keyboard != null) Volatile.Write(ref keyboardListener, null);
            if (listeners.Length == 0) { shared?.Dispose(); shared = null; }
        }
    }

    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly Action<int, Native.Point, bool, long> mouse;
    private readonly Native.HookProc keyboard;
    private Dispatcher? dispatcher;
    private int disposed;
    internal RawMouseInput? Mouse { get; private set; }
    internal IntPtr Keyboard { get; private set; }
    internal Dispatcher Pump => dispatcher!;
    internal InputHooks(Action<int, Native.Point, bool, long> mouse, Native.HookProc keyboard)
    {
        this.mouse = mouse; this.keyboard = keyboard;
        thread = new Thread(Run) { IsBackground = true, Name = "QuietTranslate.Input" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!ready.Wait(3000) || Mouse == null)
        { Dispose(); throw new InvalidOperationException("无法启用选词监听，仍可使用翻译快捷键。"); }
    }
    private void Run()
    {
        try
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            Mouse = new RawMouseInput(mouse);
            Keyboard = Native.SetWindowsHookEx(13, keyboard, Native.GetModuleHandle(null), 0);
            ready.Set();
            if (Mouse != null && Volatile.Read(ref disposed) == 0) Dispatcher.Run();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or System.Security.SecurityException) { }
        finally
        {
            ReleaseWheelHook();
            Mouse?.Dispose();
            if (Keyboard != IntPtr.Zero) Native.UnhookWindowsHookEx(Keyboard);
            ready.Set();
        }
    }
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        dispatcher?.BeginInvokeShutdown(DispatcherPriority.Send);
        // Never wait for the UI dispatcher from this thread, including during shutdown.
        if (Thread.CurrentThread != thread && thread.Join(1000)) ready.Dispose();
    }
}

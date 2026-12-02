using System;
using System.Threading;
using System.Windows.Threading;

namespace QuietTranslate;

// Low-level hooks must keep pumping messages even while WPF is laying out a popup.
internal sealed class InputHooks : IDisposable
{
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly Native.HookProc mouse, keyboard;
    private Dispatcher? dispatcher;
    private int disposed;
    internal IntPtr Mouse { get; private set; }
    internal IntPtr Keyboard { get; private set; }
    internal Dispatcher Pump => dispatcher!;
    internal InputHooks(Native.HookProc mouse, Native.HookProc keyboard)
    {
        this.mouse = mouse; this.keyboard = keyboard;
        thread = new Thread(Run) { IsBackground = true, Name = "QuietTranslate.Input" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!ready.Wait(3000) || Mouse == IntPtr.Zero)
        { Dispose(); throw new InvalidOperationException("无法启用选词监听，仍可使用翻译快捷键。"); }
    }
    private void Run()
    {
        try
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            Mouse = Native.SetWindowsHookEx(14, mouse, Native.GetModuleHandle(null), 0);
            Keyboard = Native.SetWindowsHookEx(13, keyboard, Native.GetModuleHandle(null), 0);
            ready.Set();
            if (Mouse != IntPtr.Zero && Volatile.Read(ref disposed) == 0) Dispatcher.Run();
        }
        finally
        {
            if (Mouse != IntPtr.Zero) Native.UnhookWindowsHookEx(Mouse);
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

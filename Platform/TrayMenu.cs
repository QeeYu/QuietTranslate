using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Runtime.InteropServices;

namespace QuietTranslate;

internal sealed class TrayMenu : IDisposable
{
    internal ContextMenu Menu { get; } = new() { Placement = PlacementMode.MousePoint, MinWidth = 274, StaysOpen = false };
    private readonly MenuItem manual, pause;

    private readonly Native.HookProc mouseProc;
    private IntPtr mouseHook;
    private readonly TextBlock state = new() { FontSize = 11, Margin = new Thickness(0, 3, 0, 0) };


    internal TrayMenu(Action input, Action image, Action togglePause, Action settings, Action exit)
    {
        Ui.Apply(Menu);
        var brand = new StackPanel { Margin = new Thickness(2, 4, 8, 6) };
        brand.Children.Add(new TextBlock { Text = "轻译", FontSize = 15, FontWeight = FontWeights.SemiBold }); Ui.Bind(state, TextBlock.ForegroundProperty, "Muted"); brand.Children.Add(state);
        Menu.Items.Add(new MenuItem { Header = brand, IsEnabled = false, Icon = new Image { Source = AppIcons.Image, Width = 24, Height = 24 }, Opacity = 1 });
        Menu.Items.Add(new Separator());
        manual = Add("输入翻译", "\uE8D2", input);

        Add("识别图片…", "\uEB9F", image);

        Menu.Items.Add(new Separator());
        pause = Add("暂停翻译", "\uE769", togglePause);
        Add("设置", "\uE713", settings);
        Menu.Items.Add(new Separator()); Add("退出轻译", "\uE8BB", exit);
        mouseProc = OnMouse;
        Menu.Opened += (_, _) =>
        {
            var work = Native.WorkArea(Native.Cursor()); FitToHeight((work.Bottom - work.Top) / VisualTreeHelper.GetDpi(Menu).DpiScaleY - 16);
            if (PresentationSource.FromVisual(Menu) is HwndSource source) Native.SetForegroundWindow(source.Handle);
            if (mouseHook == IntPtr.Zero) mouseHook = Native.SetWindowsHookEx(14, mouseProc, Native.GetModuleHandle(null), 0);
        };
        Menu.Closed += (_, _) => RemoveHook();
    }
    internal void FitToHeight(double height)
    {
        Menu.ApplyTemplate();
        if (Menu.Template.FindName("MenuScroll", Menu) is not ScrollViewer scroll) return;
        scroll.MaxHeight = Math.Max(100, height - 12);
        for (int padding = 6; padding >= 2; padding--)
        {
            foreach (var entry in Menu.Items) if (entry is MenuItem item) item.Padding = new Thickness(9, padding, 9, padding);
            Menu.UpdateLayout();
            if (scroll.ScrollableHeight < .5) break;
        }
    }
    private MenuItem Add(string text, string glyph, Action action)
    {
        var item = new MenuItem { Header = text, Icon = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center } };
        item.Click += (_, _) => { Menu.IsOpen = false; action(); }; Menu.Items.Add(item); return item;
    }
    internal void Refresh(Settings settings, bool paused, bool blocked)
    {
        Ui.Apply(Menu);

        state.Text = paused ? "翻译已暂停" : blocked ? "此应用已暂停翻译" : "翻译已启用";
        pause.Header = paused ? "恢复翻译" : "暂停翻译"; ((TextBlock)pause.Icon).Text = paused ? "\uE768" : "\uE769";
        pause.InputGestureText = settings.PauseHotkey; manual.InputGestureText = settings.ManualHotkey;

    }
    internal void RefreshHotkeys(Hotkeys? keys)
    {
        if (keys == null) return;
        pause.InputGestureText = keys.Effective(3) ?? "未注册";
        manual.InputGestureText = keys.Effective(4) ?? "";

        if (keys.HasConflicts) state.Text += " · 快捷键调整见设置";
    }
    internal void Show() { Menu.IsOpen = false; Menu.IsOpen = true; }
    private IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message.ToInt32() is 0x201 or 0x204 or 0x207 or 0x20B && PresentationSource.FromVisual(Menu) is HwndSource source)
        {
            Native.GetWindowRect(source.Handle, out var bounds); var p = Marshal.PtrToStructure<Native.Point>(data);
            if (p.X < bounds.Left || p.X >= bounds.Right || p.Y < bounds.Top || p.Y >= bounds.Bottom) Menu.Dispatcher.BeginInvoke(new Action(() => Menu.IsOpen = false));
        }
        return Native.CallNextHookEx(mouseHook, code, message, data);
    }
    private void RemoveHook() { if (mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; } }
    public void Dispose() { Menu.IsOpen = false; RemoveHook(); }
}

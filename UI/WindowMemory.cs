using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;

namespace QuietTranslate;

public sealed record WindowSize(double Width, double Height);

internal static class WindowMemory
{
    internal static bool Restore(Window window, Settings settings, string key)
    {
        if (!settings.WindowSizes.TryGetValue(key, out var size) || size == null || !double.IsFinite(size.Width) || !double.IsFinite(size.Height) || size.Width <= 0 || size.Height <= 0) return false;
        var work = SystemParameters.WorkArea;
        window.SizeToContent = SizeToContent.Manual;
        window.Width = Math.Clamp(size.Width, Math.Max(108, window.MinWidth), Math.Max(Math.Max(108, window.MinWidth), Math.Min(window.MaxWidth, work.Width - 16)));
        window.Height = Math.Clamp(size.Height, Math.Max(65, window.MinHeight), Math.Max(Math.Max(65, window.MinHeight), Math.Min(window.MaxHeight, work.Height - 16)));
        return true;
    }
    internal static void Save(Window window, Settings settings, string key)
    {
        if (window.WindowState != WindowState.Normal || !double.IsFinite(window.ActualWidth) || !double.IsFinite(window.ActualHeight) || window.ActualWidth <= 0 || window.ActualHeight <= 0) return;
        settings.WindowSizes[key] = new(window.ActualWidth, window.ActualHeight);
        settings.Save();
    }
    internal static Grid WithResizeGrip(Window window, UIElement content, Action resized, Action completed)
    {
        var grid = new Grid(); grid.Children.Add(content);
        var grip = new Thumb { Name = "BubbleResizeGrip", Width = 13, Height = 13, Margin = new Thickness(0, 0, 3, 3), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNWSE, Focusable = false };
        grip.Template = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Thumb"><Border Background="Transparent"><Path Data="M 3,9 L 9,9 L 9,3" Stroke="{DynamicResource UiMuted}" StrokeThickness="1" Opacity="0.5"/></Border></ControlTemplate>
            """);
        grip.DragStarted += (_, _) => { double width = window.ActualWidth, height = window.ActualHeight; window.SizeToContent = SizeToContent.Manual; window.Width = width; window.Height = height; resized(); };
        grip.DragDelta += (_, e) =>
        {
            var work = SystemParameters.WorkArea;
            window.Width = Math.Clamp(window.Width + e.HorizontalChange, Math.Max(108, window.MinWidth), Math.Max(Math.Max(108, window.MinWidth), Math.Min(window.MaxWidth, work.Width - 16)));
            window.Height = Math.Clamp(window.Height + e.VerticalChange, Math.Max(65, window.MinHeight), Math.Max(Math.Max(65, window.MinHeight), Math.Min(window.MaxHeight, work.Height - 16)));
            resized();
        };
        grip.DragCompleted += (_, _) => completed(); grid.Children.Add(grip); return grid;
    }
}

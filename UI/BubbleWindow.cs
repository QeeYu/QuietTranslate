using System;
using System.Windows;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace QuietTranslate;

internal sealed class BubbleWindow : Window
{
    private readonly BubbleView view;
    private readonly DispatcherTimer focusTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer renderTimer = new() { Interval = TimeSpan.FromMilliseconds(35) };
    private IDisposable? mouseSubscription;
    private sealed record WheelRegion(Native.Rect Bounds);
    private WheelRegion? wheelRegion;
    private readonly IntPtr sourceWindow;
    private readonly Native.Rect anchor;
    private readonly Native.Point pointer;
    private string pending = "";
    private bool dirty, closed;
    private bool copying;
    public event Action? Dismissed;
    public string Translation => pending;
    private Settings? preferences;
    private bool rememberedSize;
    internal void ApplyAppearance(Settings s) { preferences = s; view.SetTheme(Ui.IsDark); view.ApplyAppearance(s); if (!IsLoaded) { MaxHeight = SystemParameters.WorkArea.Height - 16; rememberedSize = WindowMemory.Restore(this, s, "Translation"); } ResizeToText(true); }
    internal void SetContext(string label, Action action) => view.SetContext(label, action);
    internal BubbleView View => view;
    internal string DismissReason { get; private set; } = "closed";
    private bool resizePending, finalSize;
    private long lastResize;
    private bool dragging, positionedByUser;
    private bool placementReady, growUp, growLeft;
    private bool positionQueued;
    private Native.Point placementEdge;
    private Native.Point dragStart, dragOrigin, pinnedPosition;
    internal bool PositionedByUser => positionedByUser;
    public BubbleWindow(Native.Rect anchorBounds, IntPtr foreground, double opacity, double fontSize = 16, bool? dark = null, string textColor = "")
    {
        anchor = anchorBounds; sourceWindow = foreground;
        pointer = anchorBounds.Left == anchorBounds.Right ? new(anchorBounds.Left, anchorBounds.Top) : Native.Cursor();
        Title = "轻译 · QuietTranslate"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true; Background = Brushes.Transparent; Opacity = 0; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        Width = 108; SizeToContent = SizeToContent.Height; MaxHeight = 400;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI");
        view = new BubbleView(opacity, fontSize, textColor, dark, Close, async () =>
        {
            if (copying || pending.Length == 0) return;
            copying = true; string snapshot = pending; view!.SetCopying(true);
            bool copied = await ClipboardWriter.CopyAsync(snapshot); copying = false;
            if (!closed) { view.SetCopying(false); if (pending == snapshot) view.Notify(copied ? "已复制" : "未复制：剪贴板被占用或已更新，请重试"); }
        });
        Resources["UiMuted"] = new SolidColorBrush(Color.FromRgb(120, 138, 150));
        Content = WindowMemory.WithResizeGrip(this, view, () => { rememberedSize = true; MinHeight = 65; view.SetHeightLimit(Height); resizePending = false; QueuePosition(); }, SaveSize);
        view.DragHandle.MouseLeftButtonDown += (_, e) =>
        {
            if (view.IsMenuOpen) view.ActionsMenu.IsOpen = false;
            Native.GetWindowRect(new WindowInteropHelper(this).Handle, out var r);
            dragStart = Native.Cursor(); dragOrigin = new(r.Left, r.Top); dragging = true;
            view.DragHandle.CaptureMouse(); e.Handled = true;
        };
        view.DragHandle.MouseMove += (_, _) => { if (dragging) MoveDrag(Native.Cursor()); };
        view.DragHandle.MouseLeftButtonUp += (_, e) => { EndDrag(); e.Handled = true; };
        view.DragHandle.LostMouseCapture += (_, _) => { if (dragging) { dragging = false; ScheduleResize(); } };
        // The bubble owns outside-click dismissal; a second WPF capture would close the
        // menu on the same mouse release that opens it in a NOACTIVATE window.
        view.ActionsMenu.StaysOpen = true;
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            Native.SetWindowLongPtr(handle, -20, new IntPtr(Native.GetWindowLongPtr(handle, -20).ToInt64() | 0x08000080)); // NOACTIVATE | TOOLWINDOW
            HwndSource.FromHwnd(handle)?.AddHook((IntPtr h, int message, IntPtr w, IntPtr l, ref bool handled) =>
            {
                if (message == 0x21) { handled = true; return new IntPtr(3); }
                if (message == 0x0312 && w.ToInt32() == 91) { handled = true; Dispatcher.BeginInvoke(new Action(Close)); }
                return IntPtr.Zero;
            });
            Native.RegisterHotKey(handle, 91, 0x4000, 0x1B);
        };
        ContentRendered += (_, _) => { FlushRender(); ResizeToText(true); QueuePosition(); }; SizeChanged += (_, _) => { if (IsVisible) QueuePosition(); };
        view.MouseLeave += (_, _) => ScheduleResize();
        view.Viewport.MouseEnter += (_, _) => UpdateWheelRedirect();
        view.Viewport.MouseLeave += (_, _) => StopWheelRedirect();
        view.Viewport.ScrollChanged += (_, e) =>
        {
            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) UpdateWheelRedirect();
        };
        view.ActionsMenu.Closed += (_, _) => ScheduleResize();
        view.ActionsMenu.Opened += (_, _) =>
        {
            StopWheelRedirect();
            if (PresentationSource.FromVisual(view.ActionsMenu) is HwndSource popup)
            {
                Native.SetWindowLongPtr(popup.Handle, -20, new IntPtr(Native.GetWindowLongPtr(popup.Handle, -20).ToInt64() | 0x08000080));
                popup.RemoveHook(NoActivate); popup.AddHook(NoActivate);
            }
        };
        Loaded += (_, _) =>
        {
            QueuePosition();
            try { mouseSubscription = InputHooks.Listen(OnMouse); }
            catch (InvalidOperationException) { /* Keep the focus and input-state fallback. */ }
            focusTimer.Start();
            if (dirty || resizePending) renderTimer.Start();
        };
        focusTimer.Tick += (_, _) =>
        {
            var foreground = Native.GetForegroundWindow(); Native.GetWindowThreadProcessId(foreground, out uint process);
            bool ownMenu = view.IsMenuOpen && process == Environment.ProcessId;
            if (Native.Down(0x1B) || (sourceWindow != IntPtr.Zero && foreground != sourceWindow && !ownMenu)) { DismissReason = Native.Down(0x1B) ? "escape" : "focus changed"; Close(); }
            // Fallback if hook installation is denied; no idle polling exists when the bubble is closed.
            else if (mouseSubscription == null && (Native.Down(1) || Native.Down(2) || Native.Down(4)))
            { var p = Native.Cursor(); if (!Contains(p)) Close(); }
        };
        renderTimer.Tick += (_, _) =>
        {
            FlushRender();
            if (resizePending && Environment.TickCount64 - lastResize >= 120) ResizeToText();
            if (!dirty && (!resizePending || dragging || view.IsMenuOpen)) renderTimer.Stop();
        };
        Closed += (_, _) =>
        {
            SaveSize(); closed = true;
            EndDrag();
            focusTimer.Stop(); renderTimer.Stop();
            Native.UnregisterHotKey(new WindowInteropHelper(this).Handle, 91);
            StopWheelRedirect();
            mouseSubscription?.Dispose(); mouseSubscription = null;
            pending = ""; view.Clear(); ToolTip = null; Content = null;
            var handler = Dismissed; Dismissed = null; handler?.Invoke();
        };
    }
    private static IntPtr NoActivate(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    { if (message == 0x21) { handled = true; return new IntPtr(3); } return IntPtr.Zero; }
    private bool Contains(Native.Point point)
    {
        Native.GetWindowRect(new WindowInteropHelper(this).Handle, out var r);
        return (point.X >= r.Left && point.X < r.Right && point.Y >= r.Top && point.Y < r.Bottom) || view.ContainsMenu(point);
    }
    private void OnMouse(int kind, Native.Point point, bool _, long __)
    {
        if (!closed && kind is 0x201 or 0x204 or 0x207 or 0x20B && !Contains(point))
        {
            DismissReason = "outside click";
            Close();
        }
    }
    private void ScheduleResize()
    {
        if (closed) return;
        resizePending = true;
        if (IsLoaded && !renderTimer.IsEnabled) renderTimer.Start();
    }
    private void UpdateWheelRedirect()
    {
        var viewport = view.Viewport;
        if (closed || mouseSubscription == null || !viewport.IsMouseOver || view.IsMenuOpen ||
            viewport.ScrollableHeight <= 0 || SystemParameters.WheelScrollLines == 0 || !InputHooks.NeedsWheelRedirect())
        { StopWheelRedirect(); return; }

        var origin = viewport.PointToScreen(new Point());
        var dpi = VisualTreeHelper.GetDpi(this);
        var bounds = new Native.Rect { Left = (int)origin.X, Top = (int)origin.Y,
            Right = (int)Math.Ceiling(origin.X + viewport.ActualWidth * dpi.DpiScaleX),
            Bottom = (int)Math.Ceiling(origin.Y + viewport.ActualHeight * dpi.DpiScaleY) };
        if (Interlocked.Exchange(ref wheelRegion, new(bounds)) != null) return;
        InputHooks.RedirectWheel((point, delta) =>
        {
            if (Volatile.Read(ref wheelRegion) is not { } region) return false;
            var area = region.Bounds;
            if (point.X < area.Left || point.X >= area.Right || point.Y < area.Top || point.Y >= area.Bottom) return false;
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (!closed && !view.IsMenuOpen) SmoothScroll.Wheel(view.Viewport, delta); }));
            return true;
        });
    }
    private void StopWheelRedirect()
    {
        if (Interlocked.Exchange(ref wheelRegion, null) != null) InputHooks.RedirectWheel(null);
    }
    private void EndDrag() { dragging = false; if (view.DragHandle.IsMouseCaptured) view.DragHandle.ReleaseMouseCapture(); ScheduleResize(); }
    private void MoveDrag(Native.Point point)
    {
        int dx = point.X - dragStart.X, dy = point.Y - dragStart.Y;
        if (!positionedByUser && Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
        var handle = new WindowInteropHelper(this).Handle; Native.GetWindowRect(handle, out var r); var work = Native.WorkArea(point);
        pinnedPosition = new(Math.Clamp(dragOrigin.X + dx, work.Left + 8, Math.Max(work.Left + 8, work.Right - (r.Right - r.Left) - 8)), Math.Clamp(dragOrigin.Y + dy, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - (r.Bottom - r.Top) - 8)));
        positionedByUser = true; if (pinnedPosition.X != r.Left || pinnedPosition.Y != r.Top) { Native.SetWindowPos(handle, new IntPtr(-1), pinnedPosition.X, pinnedPosition.Y, 0, 0, 0x0011); }
    }
    public void SetText(string value, string label, bool completed = false)
    {
        if (closed) return;
        pending = value; dirty = true; finalSize = completed;
        if (IsLoaded && !renderTimer.IsEnabled) renderTimer.Start();
    }
    private void FlushRender()
    {
        if (!dirty) return;
        MinHeight = rememberedSize ? 65 : finalSize ? 0 : Math.Min(MaxHeight, Math.Max(MinHeight, ActualHeight));
        dirty = false; view.Text = pending; resizePending = true;
    }
    private void ResizeToText(bool force = false)
    {
        if (closed || dragging || (!force && view.IsMenuOpen)) return;
        if (rememberedSize) { view.SetHeightLimit(Height); resizePending = false; return; }
        var work = Native.WorkArea(positionedByUser ? pinnedPosition : pointer); var dpi = VisualTreeHelper.GetDpi(this);
        double maxWidth = Math.Min(380, Math.Max(60, (work.Right - work.Left - 16) / dpi.DpiScaleX));
        MaxHeight = Math.Min(400, Math.Max(65, (work.Bottom - work.Top - 16) / dpi.DpiScaleY)); view.SetHeightLimit(MaxHeight);
        double desired = view.FittingWidth(maxWidth);
        if (!force && view.IsMouseOver) desired = Math.Max(Width, desired);
        if (!force && !finalSize) desired = Math.Min(maxWidth, Math.Max(Width, Math.Ceiling(desired / 16) * 16));
        if (Math.Abs(Width - desired) > .5) Width = desired;
        resizePending = false; lastResize = Environment.TickCount64;
    }
    private void QueuePosition()
    {
        if (closed || positionQueued) return;
        positionQueued = true;
        // SizeChanged can run before HWND autosizing completes. Position after that
        // layout pass so the bottom edge is calculated from the actual new size.
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => { positionQueued = false; if (!closed && IsVisible) Position(); }));
    }
    private void Position()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var work = Native.WorkArea(positionedByUser ? pinnedPosition : pointer);
        var dpi = VisualTreeHelper.GetDpi(this); double scale = dpi.DpiScaleX;
        int maxWidth = Math.Max(60, work.Right - work.Left - 16);
        if (Width * scale > maxWidth) Width = maxWidth / scale;
        MaxHeight = Math.Min(rememberedSize ? double.MaxValue : 400, Math.Max(65, (work.Bottom - work.Top - 16) / dpi.DpiScaleY));
        Native.GetWindowRect(handle, out var rect);
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        if (!positionedByUser && !placementReady && width > 0 && height > 0)
        {
            var initial = PopupPlacement.Near(pointer, anchor, width, height, sourceWindow);
            growUp = initial.Y < pointer.Y || initial.Y + MaxHeight * dpi.DpiScaleY > work.Bottom - 8;
            growLeft = initial.X < pointer.X || initial.X + 380 * scale > work.Right - 8;
            placementEdge = new Native.Point(initial.X + (growLeft ? width : 0), initial.Y + (growUp ? height : 0));
            placementReady = true;
        }
        var desired = positionedByUser ? pinnedPosition : new Native.Point(placementEdge.X - (growLeft ? width : 0), placementEdge.Y - (growUp ? height : 0));
        var p = new Native.Point(Math.Clamp(desired.X, work.Left + 8, Math.Max(work.Left + 8, work.Right - width - 8)), Math.Clamp(desired.Y, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - height - 8)));
        if (positionedByUser) pinnedPosition = p;
        Native.SetWindowPos(handle, new IntPtr(-1), p.X, p.Y, 0, 0, 0x0011); // NOSIZE | NOACTIVATE
        Opacity = 1;
        UpdateWheelRedirect();
    }
    private void SaveSize() { if (rememberedSize && preferences != null) try { WindowMemory.Save(this, preferences, "Translation"); } catch { } }
    internal static Native.Point Place(Native.Rect a, Native.Rect work, int width, int height)
    {
        int x = a.Right + 12;
        if (x + width > work.Right - 8) x = a.Left - width - 12;
        x = Math.Clamp(x, work.Left + 8, Math.Max(work.Left + 8, work.Right - width - 8));
        int y = Math.Clamp(a.Top, work.Top + 8, Math.Max(work.Top + 8, work.Bottom - height - 8));
        return new Native.Point(x, y);
    }
}

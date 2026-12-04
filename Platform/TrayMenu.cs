using System;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Threading;

namespace QuietTranslate;

internal sealed class TrayMenu : IDisposable
{
    internal ContextMenuStrip Menu { get; } = new() { ShowImageMargin = false, ShowCheckMargin = false };
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly ToolStripLabel status = new() { Padding = new Padding(4, 2, 4, 2) };
    private readonly ToolStripMenuItem manual, image, pause;
    private bool? darkTheme;
    private bool blocked, paused, conflicts, disposed;


    internal TrayMenu(Action input, Action image, Action togglePause, Action settings, Action exit)
    {
        Menu.Items.Add(status);
        Menu.Items.Add(new ToolStripSeparator());
        manual = Add("输入翻译", input);
        this.image = Add("识别图片…", image);
        Menu.Items.Add(new ToolStripSeparator());
        pause = Add("暂停翻译", togglePause);
        Add("设置", settings);
        Menu.Items.Add(new ToolStripSeparator());
        Add("退出轻译", exit);

        Menu.Opening += (_, _) => ApplyTheme();
        ApplyTheme();
        UpdateStatus();
    }

    internal NotifyIcon CreateIcon(Action openSettings, bool visible = true)
    {
        System.Windows.Forms.Integration.WindowsFormsHost.EnableWindowsFormsInterop();
        var icon = new NotifyIcon
        {
            Icon = AppIcons.Active,
            Text = "轻译 · 已启用",
            ContextMenuStrip = Menu,
            Visible = visible
        };
        icon.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Queue(openSettings);
        };
        return icon;
    }

    private ToolStripMenuItem Add(string title, Action action)
    {
        var item = new ToolStripMenuItem(title);
        item.Click += (_, _) => Queue(action);
        Menu.Items.Add(item);
        return item;
    }

    private void Queue(Action action) => dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
    {
        if (!disposed) action();
    }));

    internal void Refresh(bool paused, bool blocked, bool manualBlocked)
    {
        this.paused = paused;
        this.blocked = blocked;
        pause.Text = paused ? "恢复翻译" : "暂停翻译";
        manual.Enabled = !manualBlocked;
        image.Enabled = !blocked;
        UpdateStatus();
    }


    internal void RefreshHotkeys(Hotkeys? keys)
    {
        pause.ShortcutKeyDisplayString = keys?.Effective(3) ?? "";
        manual.ShortcutKeyDisplayString = keys?.Effective(4) ?? "";
        conflicts = keys?.HasConflicts == true;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        string caption = paused ? "翻译已暂停" : blocked ? "当前应用已暂停翻译" : "翻译已启用";
        status.Text = "轻译 · " + caption + (conflicts ? " · 快捷键见设置" : "");
    }

    private void ApplyTheme()
    {
        bool dark = Ui.IsDark && !SystemInformation.HighContrast;
        if (darkTheme == dark) return;
        darkTheme = dark;
        Menu.Renderer = dark ? new ToolStripProfessionalRenderer(new DarkMenuColors()) : new ToolStripSystemRenderer();
        Menu.BackColor = dark ? Color.FromArgb(28, 30, 41) : SystemColors.Menu;
        Menu.ForeColor = dark ? Color.FromArgb(234, 236, 245) : SystemColors.MenuText;
        foreach (ToolStripItem item in Menu.Items) item.ForeColor = Menu.ForeColor;
    }

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Color.FromArgb(28, 30, 41);
        public override Color MenuItemSelected => Color.FromArgb(52, 57, 76);
        public override Color MenuItemBorder => MenuItemSelected;
        public override Color MenuBorder => Color.FromArgb(52, 55, 71);
        public override Color SeparatorDark => MenuBorder;
        public override Color SeparatorLight => MenuBorder;
    }

    public void Dispose()
    {
        disposed = true;
        Menu.Dispose();
    }
}

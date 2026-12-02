using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace QuietTranslate;

internal sealed partial class SettingsWindow : Window
{
    private readonly Settings draft;
    private readonly Action<Settings> save;
    private readonly List<Action> changes = new(), lookChanges = new();
    private readonly Dictionary<string, string> pendingKeys = new();
    private readonly CancellationTokenSource lifetime = new();
    private static readonly (string Title, string Summary)[] Sections =
    {
        ("划词与快捷键", "选择划词的触发方式，集中修改快捷键。"),
        ("气泡与按钮", "先预览，再调整字号、颜色和背景透明度。"),
        ("翻译服务", "选择普通翻译或 AI 模型，并测试连接。"),
        ("截图识别", "选择图片文字识别服务和语言。"),
        ("应用规则", "按应用设置划词行为和默认源语言。"),
        ("输入翻译", "设置自动翻译的等待时间、默认语言和置顶。"),
        ("常规", "管理开机启动和界面主题。"),
    };
    private static int GeneralPage => Sections.Length - 1;
    private readonly StackPanel[] pages = Sections.Select(_ => new StackPanel()).ToArray();
    private readonly Button[] nav = new Button[Sections.Length];
    private readonly ScrollViewer pageScroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly TextBlock title = new(), subtitle = Ui.Hint(""), notice = Ui.Hint(""), shortcutNotice = Ui.Hint("点击快捷键框后录入；Esc 取消。单键推荐 Pause，也可用 Alt+P。" );
    private readonly List<TextBox> shortcutBoxes = new();
    private readonly List<TextBlock> shortcutStates = new();
    private Hotkeys? runtimeHotkeys;
    private readonly HashSet<Hotkey> originalHotkeys = new();
    private readonly BubbleView preview;
    private readonly Border buttonPreview = new();
    private readonly TextBlock appearanceHint = Ui.Hint("");
    private readonly ServiceEditor service, ocr;
    private bool night;
    private int currentPage = -1;
    private readonly Dictionary<int, double> pageOffsets = new();
    private readonly List<Button> themeButtons = new();
    private IntPtr keyboardHook;
    private Native.HookProc? keyboardProc;
    private bool recordingActive;
    internal event Action<bool>? RecordingChanged;

    public SettingsWindow(Settings settings, Action<Settings> save, bool? dark = null,
        bool? launchAtSignIn = null, Func<bool, string>? saveStartup = null)
    {
        draft = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(settings))!; this.save = save; night = dark ?? Ui.ResolveTheme(draft.Theme);
        foreach (var text in Hotkeys.Choices(settings)) try { originalHotkeys.Add(Hotkey.Parse(text)); } catch (ArgumentException) { }
        Icon = AppIcons.Image; Title = "轻译 · 设置"; Width = Math.Min(920, SystemParameters.WorkArea.Width); Height = Math.Min(770, SystemParameters.WorkArea.Height - 24); MinWidth = 660; MinHeight = 460; UseLayoutRounding = true; WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"); FontSize = 13; Ui.Apply(this, night); Ui.Bind(this, BackgroundProperty, "Bg"); Ui.Bind(this, ForegroundProperty, "Text");
        notice.Name = "SettingsNotice";
        async Task CopyField(TextBox field)
        {
            if (ClipboardWriter.IsBusy) return;
            var token = lifetime.Token; string snapshot = field.SelectedText; notice.Text = "正在复制…";
            bool copied = await ClipboardWriter.CopyAsync(snapshot);
            if (!token.IsCancellationRequested && notice.Text == "正在复制…") notice.Text = copied ? "已复制" : "未复制：剪贴板被占用或已更新，请重试";
        }
        CommandManager.AddPreviewCanExecuteHandler(this, (_, e) =>
        {
            if ((e.OriginalSource as TextBox ?? Keyboard.FocusedElement as TextBox) is not TextBox field) return;
            if (e.Command == ApplicationCommands.Copy || e.Command == ApplicationCommands.Cut) e.CanExecute = field.SelectionLength > 0 && (e.Command == ApplicationCommands.Copy || !field.IsReadOnly);
            else if (e.Command == ApplicationCommands.Paste) e.CanExecute = !field.IsReadOnly && Native.IsClipboardFormatAvailable(13);
            else return;
            e.Handled = true;
        });
        PreviewKeyDown += async (_, e) =>
        {
            if (!recordingActive && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C && Keyboard.FocusedElement is TextBox field && field.SelectionLength > 0)
            { e.Handled = true; await CopyField(field); }
        };
        // Intercept before TextBox's class handler performs synchronous OLE copy/flush.
        CommandManager.AddPreviewExecutedHandler(this, async (_, e) =>
        {
            if (e.Command != ApplicationCommands.Copy || (e.OriginalSource as TextBox ?? Keyboard.FocusedElement as TextBox) is not TextBox field || field.SelectionLength == 0) return;
            e.Handled = true;
            await CopyField(field);
        });
        var root = new Grid(); root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(172) }); root.ColumnDefinitions.Add(new ColumnDefinition()); Content = root;
        var sidebar = new DockPanel { Margin = new Thickness(16, 26, 16, 20) }; var sideBorder = new Border { Child = sidebar, BorderThickness = new Thickness(0, 0, 1, 0) }; Ui.Bind(sideBorder, Border.BackgroundProperty, "Surface"); Ui.Bind(sideBorder, Border.BorderBrushProperty, "Line"); root.Children.Add(sideBorder);
        var brand = new StackPanel { Margin = new Thickness(6, 0, 0, 22) };
        var brandRow = new StackPanel { Orientation = Orientation.Horizontal };
        brandRow.Children.Add(new Image { Source = AppIcons.Image, Width = 27, Height = 27, Margin = new Thickness(0, 0, 8, 0) });
        brandRow.Children.Add(new TextBlock { Text = "轻译", FontSize = 23, FontWeight = FontWeights.SemiBold });
        brand.Children.Add(brandRow);
        var version = typeof(App).Assembly.GetName().Version?.ToString(3);
        brand.Children.Add(Ui.Hint(Edition.Label + "  " + version)); DockPanel.SetDock(brand, Dock.Top); sidebar.Children.Add(brand);
        var navigation = new StackPanel(); sidebar.Children.Add(new ScrollViewer { Content = navigation, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        var order = new[] { GeneralPage, 2, 3, 0, 5, 1, 4 }.Concat(Enumerable.Range(6, GeneralPage - 6));
        foreach (int page in order)
        {
            nav[page] = new Button
            {
                Content = Sections[page].Title,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 9, 10, 9),
                Margin = new Thickness(0, 0, 0, 6),
                Name = page == GeneralPage ? "GeneralTab" : page == 0 ? "SelectionTab" : page == 1 ? "AppearanceTab" : page == 2 ? "ServiceTab" : "Page" + page
            };
            nav[page].Click += (_, _) => ShowPage(page);
            navigation.Children.Add(nav[page]);
        }
        var right = new DockPanel(); Grid.SetColumn(right, 1); root.Children.Add(right);
        var heading = new StackPanel { Margin = new Thickness(26, 22, 26, 14) }; title.FontSize = 24; title.FontWeight = FontWeights.SemiBold; heading.Children.Add(title); heading.Children.Add(subtitle); DockPanel.SetDock(heading, Dock.Top); right.Children.Add(heading);
        var footer = new StackPanel { Margin = new Thickness(26, 12, 26, 16) }; notice.MinHeight = 18; footer.Children.Add(notice); var apply = new Button { Content = "保存并应用", Name = "SaveSettings", MinWidth = 150, HorizontalAlignment = HorizontalAlignment.Right, Background = new SolidColorBrush(Ui.Color("#247A85")), Foreground = Brushes.White, Margin = new Thickness(0, 10, 0, 0) }; footer.Children.Add(apply); DockPanel.SetDock(footer, Dock.Bottom); right.Children.Add(footer);
        Ui.Bind(apply, Control.BackgroundProperty, "Accent"); Ui.Bind(apply, Control.ForegroundProperty, "OnAccent");
        var content = new StackPanel { Margin = new Thickness(26, 0, 26, 0) }; foreach (var p in pages) content.Children.Add(p); pageScroll.Content = content; right.Children.Add(pageScroll);

        var startup = Card(GeneralPage, "开机启动");
        bool canManageStartup = saveStartup != null;
        var launch = new CheckBox { Name = "LaunchAtSignIn", Content = "登录 Windows 后自动启动", IsChecked = launchAtSignIn == true, IsEnabled = canManageStartup };
        var startupStatus = Ui.Hint(canManageStartup
            ? "登录后在托盘运行。移动程序后，可在新位置重新应用。"
            : "当前运行环境无法修改 Windows 启动项。");
        startupStatus.Margin = new Thickness(0, 8, 0, 0);
        var applyStartup = new Button { Name = "ApplyStartupSettings", Content = "应用启动设置", IsEnabled = canManageStartup, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        applyStartup.Click += (_, _) =>
        {
            if (saveStartup == null) return;
            try { startupStatus.Text = saveStartup(launch.IsChecked == true); Ui.Bind(startupStatus, TextBlock.ForegroundProperty, "Accent"); }
            catch (Exception ex) { startupStatus.Text = "启动设置未能应用。 " + ex.Message; Ui.Bind(startupStatus, TextBlock.ForegroundProperty, "Warning"); }
        };
        startup.Children.Add(launch);
        startup.Children.Add(applyStartup);
        startup.Children.Add(startupStatus);
        var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 0) }; Card(GeneralPage, "界面主题").Children.Add(themeRow);
        foreach (var pair in new[] { (ThemeMode.System, "系统"), (ThemeMode.Light, "浅色"), (ThemeMode.Dark, "深色") })
        {
            var mode = pair.Item1; var button = new Button { Content = pair.Item2, Name = "Theme" + mode, FontSize = 13, Padding = new Thickness(14, 7, 14, 7), BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 8, 0), ToolTip = "界面主题 · 预览后保存并应用" };
            themeButtons.Add(button); themeRow.Children.Add(button);
            button.Click += (_, _) => { draft.Theme = mode; night = Ui.ResolveTheme(mode); Ui.RefreshTheme(this, night); preview?.SetTheme(night); UpdatePreview(); UpdateThemeButtons(); notice.Text = "正在预览主题，点击保存并应用后全局生效。"; };
        }
        UpdateThemeButtons();
        var selection = Card(0, "划词按钮");
        selection.Children.Add(Ui.Hint("选中文字后，鼠标附近出现「译」。点击按钮或按划词快捷键开始翻译。"));
        Toggle(selection, "划词后显示浮动翻译按钮", draft.SelectionButtonEnabled, v => draft.SelectionButtonEnabled = v, "SelectionButtonEnabled");
        var keys = Card(0, "全局快捷键"); Shortcut(keys, "选中文字 → 翻译", draft.SelectionHotkey, v => draft.SelectionHotkey = v, "SelectionShortcut"); Shortcut(keys, "截图 → OCR 翻译", draft.ScreenshotHotkey, v => draft.ScreenshotHotkey = v, "ScreenshotShortcut"); Shortcut(keys, "总暂停 / 恢复", draft.PauseHotkey, v => draft.PauseHotkey = v, "PauseShortcut"); Shortcut(keys, "输入翻译栏：打开 / 关闭", draft.ManualHotkey, v => draft.ManualHotkey = v, "ManualShortcut"); shortcutNotice.Name = "ShortcutNotice";
        keys.Children.Add(shortcutNotice);
        var shortcutPreset = new Button { Name = "LowConflictShortcuts", Content = "换用低冲突组合", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 8) };
        keys.Children.Add(shortcutPreset);
        keys.Children.Add(Ui.Hint("按上方顺序填入 Ctrl+Alt+Shift 与功能键组合。已占用时会尝试备用键，实际按键显示在各项下方。"));
        shortcutPreset.Click += (_, _) =>
        {
            StopRecording();
            for (int i = 0; i < shortcutBoxes.Count; i++)
                if (!string.IsNullOrWhiteSpace(shortcutBoxes[i].Text)) { var key = Hotkeys.Preset(i + 1); shortcutBoxes[i].Text = Hotkey.Format(key.Modifiers, key.Key); }
            ValidateHotkeys(); notice.Text = "已填入低冲突组合；点击保存并应用后生效，停用项保持停用。";
        };
        var showcase = Card(1, "外观预览"); preview = new BubbleView(draft.BubbleOpacity, draft.BubbleFontSize, draft.BubbleTextColor, night, () => { }, () => { }) { Name = "BubblePreview" }; preview.Text = "今晚八点见，资料已发到频道里。\n需要帮助的话，随时告诉我。";
        var previewRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 12) }; previewRow.Children.Add(preview); buttonPreview.Margin = new Thickness(12, 0, 0, 0); buttonPreview.VerticalAlignment = VerticalAlignment.Center; previewRow.Children.Add(buttonPreview); showcase.Children.Add(previewRow);
        var examples = new WrapPanel();
        foreach (var pair in new[] { ("单词", "你好"), ("短句", "今晚八点见，资料已发到频道里。"), ("段落", "今晚八点见，资料已发到频道里。需要帮助的话，随时告诉我。\n这段示例用来查看较长译文的换行与留白，文字只在本机预览，不发送给翻译服务。") })
        { var p = pair; var example = new Button { Content = p.Item1, Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 8) }; example.Click += (_, _) => { preview.Text = p.Item2; UpdatePreview(); }; examples.Children.Add(example); }
        showcase.Children.Add(examples);
        var bubble = Card(1, "译文气泡配色");
        Toggle(bubble, "智能配色 · 按底色协调文字和图标，改善低对比配色", draft.BubbleSmartColors, v => draft.BubbleSmartColors = v, "BubbleSmartColors", look: true);
        Slider(bubble, "背景透明度", (1 - draft.BubbleOpacity) * 100, 0, 100, v => draft.BubbleOpacity = 1 - v / 100, "BubbleTransparency", true);
        var foregroundHex = Color(bubble, "文字颜色 · 留空自动匹配底色", draft.BubbleTextColor, v => draft.BubbleTextColor = v, "BubbleColorHex");
        var backgroundHex = Color(bubble, "背景颜色 · 留空跟随明暗主题", draft.BubbleBackgroundColor, v => draft.BubbleBackgroundColor = v, "BubbleBackgroundHex");
        var borderHex = Color(bubble, "边框颜色 · 留空自动协调", draft.BubbleBorderColor, v => draft.BubbleBorderColor = v, "BubbleBorderHex");
        var palettes = new WrapPanel();
        foreach (var pair in new[] { ("跟随主题", ""), ("纸白", "#FAFBFD"), ("墨黑", "#20222F"), ("雾青", "#E8F3F1") })
        { var p = pair; var preset = new Button { Content = p.Item1, Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 8, 8) }; preset.Click += (_, _) => { foregroundHex.Text = ""; backgroundHex.Text = p.Item2; borderHex.Text = ""; }; palettes.Children.Add(preset); }
        bubble.Children.Add(palettes); bubble.Children.Add(appearanceHint);
        Toggle(bubble, "显示边框", draft.BubbleBorderVisible, v => draft.BubbleBorderVisible = v, look: true);
        Toggle(bubble, "边框透明度跟随背景", draft.BubbleBorderOpacity < 0, v => { if (v) draft.BubbleBorderOpacity = -1; else if (draft.BubbleBorderOpacity < 0) draft.BubbleBorderOpacity = draft.BubbleOpacity; }, look: true);
        Slider(bubble, "独立边框透明度（取消跟随后生效）", draft.BubbleBorderOpacity < 0 ? (1 - draft.BubbleOpacity) * 100 : (1 - draft.BubbleBorderOpacity) * 100, 0, 100, v => { if (draft.BubbleBorderOpacity >= 0) draft.BubbleBorderOpacity = 1 - v / 100; }, "BorderTransparency", true);
        var reading = Card(1, "阅读与滚动");
        Slider(reading, "译文字号", draft.BubbleFontSize, 12, 22, v => draft.BubbleFontSize = v, "BubbleFontSize", true);
        Slider(reading, "滚轮速度（% · 较小更细腻）", draft.WheelScrollSpeed * 100, 25, 150, v => draft.WheelScrollSpeed = v / 100, "WheelScrollSpeed", true);
        var buttonLook = Card(1, "划词按钮 · 独立定制"); Text(buttonLook, "按钮文字（1–2 个字符）", draft.ButtonLabel, v => { if (v.Length is < 1 or > 2) throw new ArgumentException("按钮文字需为 1–2 个字符。"); draft.ButtonLabel = v; }, "ButtonLabel", true);
        Color(buttonLook, "按钮底色", draft.ButtonBackground, v => draft.ButtonBackground = v.Length == 0 ? "#247A85" : v, "ButtonBackgroundHex"); Color(buttonLook, "按钮文字颜色", draft.ButtonForeground, v => draft.ButtonForeground = v.Length == 0 ? "#FFFFFF" : v, "ButtonForegroundHex"); Color(buttonLook, "按钮边框颜色", draft.ButtonBorderColor, v => draft.ButtonBorderColor = v.Length == 0 ? "#247A85" : v, "ButtonBorderColorHex");
        Slider(buttonLook, "按钮透明度", (1 - draft.ButtonOpacity) * 100, 0, 95, v => draft.ButtonOpacity = 1 - v / 100, "ButtonTransparency", true); Slider(buttonLook, "按钮大小", draft.ButtonSize, 28, 56, v => draft.ButtonSize = v, "ButtonSize", true); Slider(buttonLook, "圆角", draft.ButtonRadius, 0, 28, v => draft.ButtonRadius = v, "ButtonRadius", true);
        Toggle(buttonLook, "显示按钮边框", draft.ButtonBorderVisible, v => draft.ButtonBorderVisible = v, look: true); Toggle(buttonLook, "轻微阴影", draft.ButtonShadow, v => draft.ButtonShadow = v, look: true);
        var placement = Card(1, "划词按钮位置");
        Choice(placement, "按钮位置", new[] { "选区右侧", "选区右上", "鼠标附近" }, draft.ButtonPosition, v => draft.ButtonPosition = v); Number(placement, "水平间距（0–80）", draft.ButtonOffsetX, 0, 80, v => draft.ButtonOffsetX = v); Number(placement, "垂直偏移（-80–80）", draft.ButtonOffsetY, -80, 80, v => draft.ButtonOffsetY = v);

        service = new ServiceEditor(draft, false, pendingKeys);
        var translationServiceCard = Card(2, "翻译服务配置"); translationServiceCard.Children.Add(service);
        var test = new Button { Content = "测试当前翻译服务", HorizontalAlignment = HorizontalAlignment.Left, Name = "TestTranslation" }; translationServiceCard.Children.Add(test);
        test.Click += async (_, _) => { test.IsEnabled = false; try { service.Validate(); notice.Text = "正在发送一条测试翻译…"; using var api = new TranslationService(); await api.TranslateAsync(service.Provider, service.Config, service.Secret(), "Hello, world!", _ => { }, lifetime.Token); notice.Text = "翻译成功。保存并应用即可使用。"; } catch (OperationCanceledException) { } catch (Exception ex) { notice.Text = ex.Message; } finally { test.IsEnabled = true; } };
        var ocrIntro = Card(3, "识别语言"); ocrIntro.Children.Add(Ui.Hint("Windows 本地 OCR 在电脑上识别图片。选择云端 OCR 时，框选图像会发送给所选服务，识别出的文字再交给翻译服务。"));
        LanguageChoice(ocrIntro, "识别语言提示", draft.OcrLanguage, true, v => draft.OcrLanguage = v);
        ocr = new ServiceEditor(draft, true, pendingKeys);
        var ocrServiceCard = Card(3, "OCR 服务"); ocrServiceCard.Children.Add(ocr);
        var ocrTest = new Button { Content = "用示例图测试 OCR", HorizontalAlignment = HorizontalAlignment.Left }; ocrServiceCard.Children.Add(ocrTest);
        ocrTest.Click += async (_, _) => { ocrTest.IsEnabled = false; try { ocr.Validate(); notice.Text = "正在识别本程序生成的 Hello World 示例图…"; using var image = new System.Drawing.Bitmap(480, 90); using (var g = System.Drawing.Graphics.FromImage(image)) using (var font = new System.Drawing.Font("Arial", 24)) { g.Clear(System.Drawing.Color.White); g.DrawString("Hello World", font, System.Drawing.Brushes.Black, 8, 12); } using var api = new OcrService(); var result = await api.RecognizeAsync(ocr.OcrProvider, ocr.Config, ocr.OcrProvider == OcrProvider.Windows ? "" : ocr.Secret(), image, lifetime.Token); notice.Text = "识别成功：" + result; } catch (OperationCanceledException) { } catch (Exception ex) { notice.Text = ex.Message; } finally { ocrTest.IsEnabled = true; } };

        BuildRules();
        var compatibility = new StackPanel();
        Card(4, "取词兼容").Children.Add(new Expander { Header = "高级取词设置", Content = compatibility });
        Number(compatibility, "复制等待上限（300–2500 毫秒）", draft.CopyWaitMs, 300, 2500, v => draft.CopyWaitMs = v);
        Number(compatibility, "兼容选区按钮显示时间（3–60 秒）", draft.CompatibilityTimeout, 3, 60, v => draft.CompatibilityTimeout = v);
        var manual = Card(5, "停止输入后自动翻译"); Number(manual, "停顿时间（300–2000 毫秒）", draft.AutoTranslateDelay, 300, 2000, v => draft.AutoTranslateDelay = v);
        LanguageChoice(manual, "默认源语言", draft.ManualSource, true, v => draft.ManualSource = v); LanguageChoice(manual, "默认目标语言", draft.ManualTarget, false, v => draft.ManualTarget = v); Toggle(manual, "输入翻译栏始终置顶", draft.ManualTopmost, v => draft.ManualTopmost = v);
        Toggle(manual, "总暂停时也关闭输入翻译快捷键", draft.PauseManual, v => draft.PauseManual = v);
        manual.Children.Add(Ui.Hint("输入法确认文字后才开始计时。Ctrl+Enter 立即翻译，Enter 换行。再次按输入栏快捷键或按 Esc 关闭并清空内容。"));
        var word = Card(5, "孤词释义");
        word.Children.Add(Ui.Hint("按翻译服务设置。输入栏可选择与划词不同的服务，请打开输入栏正在使用的服务来设置。"));
        var openWordSettings = new Button { Content = "前往翻译服务", Name = "OpenWordService", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        openWordSettings.Click += (_, _) => ShowPage(2);
        word.Children.Add(openWordSettings);
        UpdatePreview(); ShowPage(GeneralPage);
        apply.Click += (_, _) =>
        {
            try
            {
                foreach (var change in changes) change();
                foreach (var change in lookChanges) change();
                if (!ValidateHotkeys()) return;
                if (!ValidateService(service, 2) || !ValidateService(ocr, 3)) return;
                var value = JsonSerializer.Deserialize<Settings>(JsonSerializer.Serialize(draft))!;
                Credentials.SaveChanges(pendingKeys, () => save(value));
                pendingKeys.Clear(); service.MarkSaved(); ocr.MarkSaved();
                originalHotkeys.Clear(); foreach (var box in shortcutBoxes.Where(b => !string.IsNullOrWhiteSpace(b.Text))) originalHotkeys.Add(Hotkey.Parse(box.Text));
                notice.Text = "已保存并立即生效。设置可以保持打开，切到其他应用即可翻译。";
            }
            catch (Exception ex) { notice.Text = ex.Message; }
        };
        Closed += (_, _) => { StopRecording(); lifetime.Cancel(); keyCleanup(); lifetime.Dispose(); };
        void keyCleanup() { pendingKeys.Clear(); notice.Text = ""; Content = null; }
    }
    private bool ValidateService(ServiceEditor editor, int page)
    {
        try { editor.CommitForSave(); return true; }
        catch (Exception ex) { ShowPage(page); notice.Text = Sections[page].Title + " · " + ex.Message; return false; }
    }
    private void BuildRules()
    {
        var panel = Card(4, "选择应用，设置前台行为"); panel.Children.Add(Ui.Hint("轻译根据前台应用切换规则。游戏可设为「自动暂停」，无法显示划词按钮的应用可试用「兼容选区」。"));
        var process = new TextBox { Margin = new Thickness(0, 8, 0, 8) }; panel.Children.Add(process);
        var pick = new Button { Content = "选窗口：点击后 3 秒内切到目标应用", HorizontalAlignment = HorizontalAlignment.Left }; panel.Children.Add(pick);
        pick.Click += async (_, _) => { pick.IsEnabled = false; WindowState = WindowState.Minimized; try { await Task.Delay(3000, lifetime.Token); Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out uint id); using var p = Process.GetProcessById((int)id); if (id != Environment.ProcessId) process.Text = p.ProcessName; } catch (OperationCanceledException) { return; } catch { notice.Text = "无法读取目标应用，请手动填写程序名。"; } finally { if (!lifetime.IsCancellationRequested) { WindowState = WindowState.Normal; Activate(); pick.IsEnabled = true; } } };
        var modes = new ComboBox { ItemsSource = new[] { "正常使用", "仅快捷键", "自动暂停", "兼容选区（可能误弹按钮）" }, SelectedIndex = 0, Margin = new Thickness(0, 12, 0, 12) }; panel.Children.Add(modes);
        var langs = new ComboBox { ItemsSource = ApiSupport.Languages.Select(ApiSupport.LanguageName).ToArray(), SelectedIndex = 0 }; panel.Children.Add(Ui.Hint("此应用的源语言（默认自动；纯汉字日文可指定日语）")); panel.Children.Add(langs);
        var list = new ListBox { MinHeight = 100, MaxHeight = 220, Margin = new Thickness(0, 12, 0, 12) }; Ui.Bind(list, Control.BackgroundProperty, "Input"); Ui.Bind(list, Control.ForegroundProperty, "Text"); panel.Children.Add(list);
        void Refresh() { list.ItemsSource = draft.AppRules.Select(r => r.ProcessName + " · " + modes.Items[Enum.IsDefined(r.Mode) ? (int)r.Mode : 0] + " · " + ApiSupport.LanguageName(r.SourceLanguage)).ToArray(); }
        list.SelectionChanged += (_, _) => { int i = list.SelectedIndex; if (i >= 0 && i < draft.AppRules.Count) { var r = draft.AppRules[i]; process.Text = r.ProcessName; modes.SelectedIndex = Enum.IsDefined(r.Mode) ? (int)r.Mode : 0; langs.SelectedIndex = Array.IndexOf(ApiSupport.Languages, r.SourceLanguage); } };
        var actions = new WrapPanel(); var add = new Button { Content = "加入 / 更新规则", Margin = new Thickness(0, 0, 8, 0) }; add.Click += (_, _) => { string name = App.NormalizeProcessName(process.Text); if (name.Length == 0) { notice.Text = "请先选择应用。"; return; } draft.AppRules.RemoveAll(r => r.ProcessName.Equals(name, StringComparison.OrdinalIgnoreCase)); draft.AppRules.Add(new() { ProcessName = name, Mode = (AppMode)modes.SelectedIndex, SourceLanguage = ApiSupport.Languages[Math.Max(0, langs.SelectedIndex)] }); Refresh(); notice.Text = "规则已加入草稿，保存并应用后生效。"; }; actions.Children.Add(add);
        var remove = new Button { Content = "删除选中规则" }; remove.Click += (_, _) => { int i = list.SelectedIndex; if (i >= 0 && i < draft.AppRules.Count) draft.AppRules.RemoveAt(i); Refresh(); }; actions.Children.Add(remove); panel.Children.Add(actions); Refresh();
    }
    private void UpdateThemeButtons()
    {
        for (int i = 0; i < themeButtons.Count; i++)
        {
            Ui.Bind(themeButtons[i], Control.BackgroundProperty, (int)draft.Theme == i ? "AccentSoft" : "Surface");
            Ui.Bind(themeButtons[i], Control.ForegroundProperty, (int)draft.Theme == i ? "Accent" : "Muted");
        }
    }
    internal void ShowPage(int page)
    {
        if (currentPage == page) return;
        if (currentPage >= 0) pageOffsets[currentPage] = pageScroll.VerticalOffset;
        currentPage = page;
        for (int i = 0; i < pages.Length; i++)
        {
            pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
            Ui.Bind(nav[i], Button.BackgroundProperty, i == page ? "AccentSoft" : "Surface");
            Ui.Bind(nav[i], Button.ForegroundProperty, i == page ? "Accent" : "Text");
        }
        title.Text = Sections[page].Title;
        subtitle.Text = Sections[page].Summary;
        pageScroll.ScrollToVerticalOffset(pageOffsets.GetValueOrDefault(page));
    }
    private StackPanel Card(int page, string name) { var panel = new StackPanel(); panel.Children.Add(new TextBlock { Text = name, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) }); pages[page].Children.Add(Ui.Card(panel)); return panel; }
    private void Text(StackPanel panel, string label, string value, Action<string> set, string name = "", bool look = false)
    {
        var box = new TextBox { Text = value, Margin = new Thickness(0, 6, 0, 12), Name = name }; panel.Children.Add(Ui.Hint(label)); panel.Children.Add(box); (look ? lookChanges : changes).Add(() => set(box.Text.Trim())); if (look) box.TextChanged += (_, _) => UpdatePreview();
    }
    private void Number(StackPanel panel, string label, int value, int min, int max, Action<int> set) => Text(panel, label, value.ToString(), text => { if (!int.TryParse(text, out int n) || n < min || n > max) throw new ArgumentException(label + "超出范围。"); set(n); });
    private void Toggle(StackPanel panel, string label, bool value, Action<bool> set, string name = "", bool look = false)
    {
        var box = new CheckBox { Content = label, IsChecked = value, Name = name }; panel.Children.Add(box); (look ? lookChanges : changes).Add(() => set(box.IsChecked == true)); if (look) { box.Checked += (_, _) => UpdatePreview(); box.Unchecked += (_, _) => UpdatePreview(); }
    }
    private void Slider(StackPanel panel, string label, double value, double min, double max, Action<double> set, string name, bool look)
    {
        var hint = Ui.Hint(label + " · " + Math.Round(value)); var slider = new Slider { Value = value, Minimum = min, Maximum = max, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0, 8, 0, 12), Name = name }; panel.Children.Add(hint); panel.Children.Add(slider); (look ? lookChanges : changes).Add(() => set(slider.Value)); slider.ValueChanged += (_, _) => { hint.Text = label + " · " + Math.Round(slider.Value); if (look) UpdatePreview(); };
    }
    private TextBox Color(StackPanel panel, string label, string value, Action<string> set, string name)
    {
        panel.Children.Add(Ui.Hint(label)); var row = new DockPanel { Margin = new Thickness(0, 6, 0, 12) }; var box = new TextBox { Text = value, Name = name, MaxLength = 7, MinWidth = 110 }; var choose = new Button { Content = "选颜色", Margin = new Thickness(8, 0, 0, 0) }; DockPanel.SetDock(choose, Dock.Right); row.Children.Add(choose); row.Children.Add(box); panel.Children.Add(row); lookChanges.Add(() => set(Settings.NormalizeTextColor(box.Text))); box.TextChanged += (_, _) => UpdatePreview();
        choose.Click += (_, _) => { using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true }; try { if (box.Text.Length > 0) dialog.Color = System.Drawing.ColorTranslator.FromHtml(box.Text); } catch { } if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) box.Text = $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}"; };
        return box;
    }
    private void UpdatePreview()
    {
        if (preview == null) return;
        try { foreach (var change in lookChanges) change(); preview.ApplyAppearance(draft); preview.Width = preview.FittingWidth(350); preview.SetHeightLimit(190); appearanceHint.Text = preview.ColorAdjusted ? "已根据底色调整文字颜色，保持清晰；关闭智能配色可保留手选原色。" : "自动颜色会匹配底色；高透明度的实际可读性仍受底图影响。"; var face = SelectionButtonWindow.CreateFace(draft); buttonPreview.Background = face.Background; buttonPreview.BorderBrush = face.BorderBrush; buttonPreview.BorderThickness = face.BorderThickness; buttonPreview.CornerRadius = face.CornerRadius; buttonPreview.Effect = face.Effect; buttonPreview.Width = buttonPreview.Height = draft.ButtonSize; buttonPreview.Child = new TextBlock { Text = draft.ButtonLabel, Foreground = new SolidColorBrush(SelectionButtonWindow.TextColor(draft)), FontSize = draft.ButtonSize * .4, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; } catch (ArgumentException) { appearanceHint.Text = "颜色格式为 #RRGGBB，当前预览保留上次有效配色。"; }
    }
    private void Choice(StackPanel panel, string label, string[] values, int selected, Action<int> set) { var box = new ComboBox { ItemsSource = values, SelectedIndex = Math.Clamp(selected, 0, values.Length - 1), Margin = new Thickness(0, 6, 0, 12) }; panel.Children.Add(Ui.Hint(label)); panel.Children.Add(box); changes.Add(() => set(box.SelectedIndex)); }
    private void LanguageChoice(StackPanel panel, string label, string selected, bool auto, Action<string> set) { var langs = ApiSupport.Languages.Where(l => auto || l != "auto").ToArray(); Choice(panel, label, langs.Select(ApiSupport.LanguageName).ToArray(), Math.Max(0, Array.IndexOf(langs, selected)), i => set(langs[i])); }
    private void Shortcut(StackPanel panel, string label, string value, Action<string> set, string name)
    {
        int id = shortcutBoxes.Count + 1;
        var box = new TextBox { Text = value, Name = name, IsReadOnly = true, Cursor = Cursors.Hand };
        panel.Children.Add(Ui.Hint(label)); var row = new DockPanel { Margin = new Thickness(0, 6, 0, 2) }; panel.Children.Add(row);
        if (id != 3)
        {
            string last = value;
            var toggle = new Button { Content = "停用／恢复", Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(6, 0, 0, 0) };
            DockPanel.SetDock(toggle, Dock.Right); row.Children.Add(toggle);
            toggle.Click += (_, _) => { StopRecording(); if (string.IsNullOrWhiteSpace(box.Text)) box.Text = string.IsNullOrWhiteSpace(last) ? Hotkeys.Choices(new Settings())[id - 1] : last; else { last = box.Text; box.Text = ""; } ValidateHotkeys(); };
        }
        row.Children.Add(box); var state = Ui.Hint(""); state.Margin = new Thickness(0, 0, 0, 8); panel.Children.Add(state); shortcutStates.Add(state);
        shortcutBoxes.Add(box); changes.Add(() => set(box.Text)); AttachRecorder(box);
    }
    internal void ReportHotkeys(Hotkeys? keys)
    {
        if (keys == null) return;
        runtimeHotkeys = keys;
        for (int i = 0; i < shortcutStates.Count; i++) shortcutStates[i].Text = keys.Status(i + 1);
    }
    private void AttachRecorder(TextBox box)
    {
        string previous = box.Text;
        void Record(uint vk, uint mods)
        {
            if (!box.IsKeyboardFocused) return;
            if (vk == 0x1B) { box.Text = previous; Keyboard.ClearFocus(); return; }
            string text = Hotkey.Format(mods, vk); try { Hotkey.Parse(text); } catch { shortcutNotice.Text = "使用组合键或单独的 Pause / F1–F11。"; return; }
            box.Text = previous = text; Keyboard.ClearFocus(); ValidateHotkeys();
        }
        box.GotKeyboardFocus += (_, _) =>
        {
            StopRecording(); recordingActive = true; RecordingChanged?.Invoke(true); previous = box.Text; box.Text = "请按快捷键…";
            keyboardProc = (int code, IntPtr message, IntPtr data) => { if (code >= 0 && message.ToInt32() is 0x100 or 0x104) { uint vk = (uint)Marshal.ReadInt32(data); if (vk is not (0x09 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5)) { uint mods = (Native.Down(0x11) ? 2u : 0) | (Native.Down(0x12) ? 1u : 0) | (Native.Down(0x10) ? 4u : 0) | (Native.Down(0x5B) || Native.Down(0x5C) ? 8u : 0); Dispatcher.BeginInvoke(new Action(() => Record(vk, mods))); return new IntPtr(1); } } return Native.CallNextHookEx(keyboardHook, code, message, data); };
            keyboardHook = Native.SetWindowsHookEx(13, keyboardProc, Native.GetModuleHandle(null), 0);
        };
        box.LostKeyboardFocus += (_, _) => { StopRecording(); if (box.Text == "请按快捷键…") box.Text = previous; };
        box.PreviewKeyDown += (_, e) => { var key = e.Key == Key.System ? e.SystemKey : e.Key; if (key == Key.Tab) return; e.Handled = true; if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return; uint mods = (uint)Keyboard.Modifiers; uint mapped = ((mods & 2) != 0 ? 2u : 0) | ((mods & 1) != 0 ? 1u : 0) | ((mods & 4) != 0 ? 4u : 0) | ((mods & 8) != 0 ? 8u : 0); Record((uint)KeyInterop.VirtualKeyFromKey(key), mapped); };
    }
    private void StopRecording() { if (keyboardHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(keyboardHook); keyboardHook = IntPtr.Zero; } keyboardProc = null; if (recordingActive) { recordingActive = false; RecordingChanged?.Invoke(false); } }
    private bool ValidateHotkeys()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(shortcutBoxes.Single(b => b.Name == "PauseShortcut").Text)) throw new ArgumentException("请保留总暂停／恢复快捷键。");
            var keys = shortcutBoxes.Where(b => !string.IsNullOrWhiteSpace(b.Text)).Select(b => new { Box = b, Key = Hotkey.Parse(b.Text) }).ToArray();
            if (keys.Select(x => x.Key).Distinct().Count() != keys.Length) throw new ArgumentException("不同功能的快捷键不能重复。");
            bool occupied = keys.Any(x => !originalHotkeys.Contains(x.Key) && !Hotkeys.Available(x.Key));
            shortcutNotice.Text = occupied ? "部分按键已被占用；仍可保存，应用会分配备用键并显示实际按键。" : "快捷键格式有效，保存时检查冲突并分配备用键。";
            if (runtimeHotkeys != null) ReportHotkeys(runtimeHotkeys);
            return true;
        }
        catch (Exception ex) { shortcutNotice.Text = ex.Message; ShowPage(0); return false; }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.VisualBasic.FileIO;
using Forms = System.Windows.Forms;

namespace ReviewWidget
{
    sealed partial class Widget : Window
    {
        static readonly Brush Ink = Paint("#142B30");
        static readonly Brush Muted = Paint("#486169");
        static readonly Brush Accent = WidgetPalette.Brush("Accent");
        static readonly Brush Surface = WidgetPalette.Brush("Surface");
        static readonly Brush White = Brushes.White;
        static readonly Brush Hover = WidgetPalette.Brush("Hover");
        static readonly Brush BorderColor = WidgetPalette.Brush("Border");
        static readonly Brush Header = WidgetPalette.Brush("Header");
        static readonly Brush HeaderButton = WidgetPalette.Brush("Button");
        static readonly Brush HeaderMuted = WidgetPalette.Brush("HeaderText");
        static readonly Brush ButtonText = WidgetPalette.Brush("ButtonText");
        static readonly Brush ActiveTab = WidgetPalette.Brush("ActiveTab");
        static readonly Brush TabHover = WidgetPalette.Brush("TabHover");
        static readonly Brush ErrorColor = WidgetPalette.Brush("Error");
        static readonly Brush DangerBackground = WidgetPalette.Brush("Danger");
        static readonly Brush DangerHover = WidgetPalette.Brush("DangerHover");
        static readonly CultureInfo Chinese = CultureInfo.GetCultureInfo("zh-CN");
        static readonly ControlTemplate HomeworkCardTemplate = CreateHomeworkCardTemplate();

        static readonly string DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TodaySchedule");
        readonly string importList;
        readonly List<string> imports = new List<string>();
        readonly TextBlock dateLabel = Label("", 13, HeaderMuted);
        readonly TextBlock progress = Label("", 13, Accent, true);
        readonly TextBlock feedback = Label("", 12, Muted);
        readonly StackPanel taskList = new StackPanel();
        readonly ScrollViewer scroll;
        readonly Button toggle;
        readonly Button import;
        readonly Button template;
        readonly Button add;
        readonly Button generateSchedule;
        readonly Button todayTab;
        readonly WrapPanel expandedOptions;
        readonly Button startupButton;
        readonly TextBlock startupFeedback = Label("", 12, Muted);
        readonly StartupShortcut startup = new StartupShortcut(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
            typeof(Widget).Assembly.Location);
        readonly TabControl sectionTabs;
        readonly Button homeworkRefresh;
        readonly Button homeworkLogin;
        readonly HomeworkClient homework;
        readonly Forms.NotifyIcon tray;
        readonly System.Drawing.Icon trayIcon;
        readonly List<HomeworkItem> pendingHomework = new List<HomeworkItem>();
        readonly DispatcherTimer timer;
        readonly LocalSchedule local;
        bool expanded;
        bool historyExpanded;
        bool saving;
        string lastRender;
        string sourceWarning;
        string message;
        bool messageIsError;
        string hoveredWorkbook;
        bool showingHomework;
        bool refreshingHomework;
        bool homeworkNeedsLogin;
        bool openingHomeworkPage;
        bool openingHomeworkSubmission;
        string homeworkError;
        DateTimeOffset nextHomeworkRefresh;
        string lastHomeworkRender;

        [STAThread]
        public static void Main()
        {
            bool first;
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\ReviewWidget-36D8D228-Show"))
            using (var instance = new Mutex(true, @"Local\ReviewWidget-36D8D228", out first))
            {
                if (!first)
                {
                    show.Set();
                    return;
                }
                System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12;
                var app = new Application();
                var window = new Widget();
                var listener = ThreadPool.RegisterWaitForSingleObject(show, (state, timedOut) =>
                    window.Dispatcher.BeginInvoke(new Action(window.RestoreFromTray)), null, Timeout.Infinite, false);
                try { app.Run(window); }
                finally { listener.Unregister(null); }
            }
        }

        Widget()
        {
            Title = "今日日程";
            using (var iconFile = typeof(Widget).Assembly.GetManifestResourceStream("ReviewWidget.Icon.ico"))
                Icon = new IconBitmapDecoder(iconFile, BitmapCreateOptions.None, BitmapCacheOption.OnLoad)
                    .Frames.OrderByDescending(frame => frame.PixelWidth).First();
            using (var iconFile = typeof(Widget).Assembly.GetManifestResourceStream("ReviewWidget.Icon.ico"))
            using (var loadedIcon = new System.Drawing.Icon(iconFile, 32, 32))
                trayIcon = (System.Drawing.Icon)loadedIcon.Clone();
            tray = new Forms.NotifyIcon { Text = "今日日程", Icon = trayIcon };
            var trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Items.Add("打开今日日程", null, (sender, args) => RestoreFromTray());
            trayMenu.Items.Add("退出", null, (sender, args) => Close());
            tray.ContextMenuStrip = trayMenu;
            tray.MouseClick += (sender, args) => { if (args.Button == Forms.MouseButtons.Left) RestoreFromTray(); };
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            Topmost = true;
            ShowInTaskbar = true;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            UseLayoutRounding = true;
            SizeToContent = SizeToContent.Height;
            WindowStartupLocation = WindowStartupLocation.Manual;
            themeSettings = WidgetPalette.Read(themePath);
            ApplyTheme(themeSettings);

            importList = Path.Combine(DataDirectory, "imports.txt");
            try
            {
                Directory.CreateDirectory(DataDirectory);
                if (File.Exists(importList))
                    imports.AddRange(File.ReadAllLines(importList).Where(line => !string.IsNullOrWhiteSpace(line))
                        .Distinct(StringComparer.OrdinalIgnoreCase));
            }
            catch (IOException)
            {
                message = "读取导入列表失败。";
                messageIsError = true;
            }
            try
            {
                local = new LocalSchedule(Path.Combine(DataDirectory, "temporary-schedule.xml"));
            }
            catch (Exception ex)
            {
                message = "读取临时日程失败。" + ex.Message;
                messageIsError = true;
            }

            var shell = new DockPanel { LastChildFill = true };
            Content = new Border
            {
                Child = shell, Background = Surface, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(13)
            };

            var heading = new DockPanel { LastChildFill = true };
            var header = new StackPanel();
            header.Children.Add(heading);
            var banner = new Border
            {
                Child = header, Background = Header, CornerRadius = new CornerRadius(12, 12, 0, 0),
                Padding = new Thickness(16, 13, 12, 13)
            };
            DockPanel.SetDock(banner, Dock.Top);
            shell.Children.Add(banner);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            heading.Children.Add(actions);
            toggle = IconButton("", "展开");
            toggle.Click += (sender, args) => SetExpanded(!expanded);
            actions.Children.Add(toggle);
            var settings = IconButton("⚙", "设置");
            settings.Click += ShowSettings;
            actions.Children.Add(settings);
            var minimize = ButtonFor("−");
            AutomationProperties.SetName(minimize, "最小化到系统托盘");
            minimize.ToolTip = "最小化到系统托盘";
            minimize.Click += (sender, args) => MinimizeToTray();
            actions.Children.Add(minimize);
            var close = ButtonFor("×");
            AutomationProperties.SetName(close, "关闭小组件");
            close.ToolTip = "关闭小组件";
            close.Click += (sender, args) => Close();
            actions.Children.Add(close);

            var tabsRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 9, 0, 0) };
            header.Children.Add(tabsRow);
            todayTab = ButtonFor("今日日程");
            todayTab.Margin = new Thickness(0, 0, 5, 0);
            todayTab.Click += (sender, args) => sectionTabs.SelectedIndex = 0;
            DockPanel.SetDock(todayTab, Dock.Left);
            tabsRow.Children.Add(todayTab);
            var pluginStrip = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
            tabsRow.Children.Add(pluginStrip);
            var tabPanel = new FrameworkElementFactory(typeof(StackPanel));
            tabPanel.SetValue(Panel.IsItemsHostProperty, true);
            tabPanel.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            var tabScroll = new FrameworkElementFactory(typeof(ScrollViewer));
            tabScroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            tabScroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            tabScroll.SetValue(ScrollViewer.FocusableProperty, false);
            tabScroll.AppendChild(tabPanel);
            sectionTabs = new TabControl
            {
                Template = new ControlTemplate(typeof(TabControl)) { VisualTree = tabScroll }
            };
            RebuildPluginTabs(null);
            pluginStrip.Children.Add(sectionTabs);
            var addPlugin = IconButton("+", "添加插件");
            addPlugin.Click += AddPlugin;
            pluginStrip.Children.Add(addPlugin);

            var dateStrip = new Border
            {
                Background = Brushes.Transparent, Cursor = Cursors.SizeAll, Child = dateLabel,
                Padding = new Thickness(0, 5, 0, 0), ToolTip = "拖动小组件"
            };
            dateStrip.MouseLeftButtonDown += (sender, args) => DragMove();
            heading.Children.Add(dateStrip);

            expandedOptions = new WrapPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(11, 10, 16, 0), Visibility = Visibility.Collapsed
            };
            add = ButtonFor("新增日程");
            add.Click += AddLocalTask;
            expandedOptions.Children.Add(add);
            template = ButtonFor("新建模板");
            template.Click += CreateTemplate;
            expandedOptions.Children.Add(template);
            import = ButtonFor("导入日程XLSX");
            import.Click += ImportPlans;
            expandedOptions.Children.Add(import);
            generateSchedule = ButtonFor("自然语言生成日程");
            generateSchedule.Click += (sender, args) => ShowScheduleChat(false);
            expandedOptions.Children.Add(generateSchedule);
            startupFeedback.VerticalAlignment = VerticalAlignment.Center;
            startupFeedback.Visibility = Visibility.Collapsed;
            startupButton = ButtonFor("设为开机自启动");
            startupButton.ToolTip = "登录 Windows 后自动打开今日日程";
            startupButton.Click += (sender, args) => ToggleStartup();
            DockPanel.SetDock(expandedOptions, Dock.Top);
            shell.Children.Add(expandedOptions);

            homework = new HomeworkClient(this);
            InitializeStudy();
            homeworkRefresh = ButtonFor("刷新");
            homeworkRefresh.Click += async (sender, args) => await RefreshHomeworkAsync();
            expandedOptions.Children.Add(homeworkRefresh);
            homeworkLogin = ButtonFor("登录学习通");
            homeworkLogin.Click += async (sender, args) => await OpenHomeworkAsync(HomeworkClient.ListPage, true);
            expandedOptions.Children.Add(homeworkLogin);
            AddXcpcToolbar();
            expandedOptions.Children.Add(customActions);

            progress.Margin = new Thickness(16, 12, 16, 9);
            DockPanel.SetDock(progress, Dock.Top);
            shell.Children.Add(progress);

            feedback.Margin = new Thickness(16, 0, 16, 12);
            DockPanel.SetDock(feedback, Dock.Bottom);
            shell.Children.Add(feedback);
            taskList.Margin = new Thickness(16, 0, 16, 7);
            scroll = new ScrollViewer { Content = taskList, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            shell.Children.Add(scroll);
            sectionTabs.SelectionChanged += (sender, args) =>
            {
                if (args.Source == sectionTabs) SwitchSection();
            };

            Left = SystemParameters.WorkArea.Right - 380;
            Top = SystemParameters.WorkArea.Top + 24;
            SetExpanded(false);
            SizeChanged += (sender, args) => KeepVisible();
            StateChanged += (sender, args) => { if (WindowState == WindowState.Minimized) MinimizeToTray(); };
            PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape && selectedPlugin != null)
                {
                    sectionTabs.SelectedIndex = 0;
                    args.Handled = true;
                }
                else if (args.Key == Key.Escape && expanded)
                {
                    SetExpanded(false);
                    args.Handled = true;
                }
                else if (args.Key == Key.Enter && hoveredWorkbook != null &&
                    !sectionTabs.IsKeyboardFocusWithin && !(Keyboard.FocusedElement is ButtonBase))
                {
                    args.Handled = true;
                    OpenWorkbook(hoveredWorkbook);
                }
            };
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += async (sender, args) =>
            {
                Refresh();
                var feeds = PollPluginsAsync();
                var training = PollXcpcAsync(false);
                if (!plugins.Homework.Hidden && !homeworkNeedsLogin && DateTimeOffset.Now >= nextHomeworkRefresh)
                    await RefreshHomeworkAsync();
                await feeds;
                await training;
            };
            timer.Start();
            Closed += (sender, args) =>
            {
                timer.Stop();
                homework.Dispose();
                tray.Visible = false;
                tray.Dispose();
                trayMenu.Dispose();
                trayIcon.Dispose();
            };
        }

        void MinimizeToTray()
        {
            tray.Visible = true;
            Hide();
            WindowState = WindowState.Normal;
        }

        void RestoreFromTray()
        {
            Show();
            WindowState = WindowState.Normal;
            tray.Visible = false;
            Activate();
        }

        void SetExpanded(bool value)
        {
            expanded = value;
            var area = SystemParameters.WorkArea;
            double oldWidth = Width;
            double oldLeft = Left;
            double newWidth = Math.Min(value ? 616 : 356, Math.Max(260, area.Width - 24));
            Width = newWidth;
            ResizePluginTabs();
            if (!double.IsNaN(oldWidth))
                Left = oldLeft + oldWidth - newWidth;
            scroll.MaxHeight = Math.Max(120, Math.Min(value ? 650 : 292, area.Height - 220));
            expandedOptions.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeaderActions();
            toggle.Content = ExpandIcon(value);
            toggle.ToolTip = value ? "收起" : "展开";
            AutomationProperties.SetName(toggle, (string)toggle.ToolTip);
            scroll.ScrollToTop();
            lastRender = lastPluginRender = null;
            Refresh();
            KeepVisible();
        }

        void KeepVisible()
        {
            var area = SystemParameters.WorkArea;
            Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
            Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - ActualHeight));
        }

        void Refresh()
        {
            var now = DateTimeOffset.Now;
            var date = ReviewPlan.StudyDate(now.LocalDateTime);
            dateLabel.Text = date.ToString("M月d日 dddd", Chinese);
            if (saving)
                return;
            if (showingHomework)
            {
                RenderHomework();
                return;
            }
            if (selectedPlugin != null)
            {
                RenderPlugin(selectedPlugin);
                return;
            }

            var schedule = new List<Tuple<ReviewPlan, ReviewTask>>();
            var warnings = new List<string>();
            foreach (var path in imports)
            {
                try
                {
                    var plan = ReviewPlan.Load(path);
                    schedule.AddRange(plan.Tasks.Where(task => IncludeSchedule(task, date))
                        .Select(task => Tuple.Create(plan, task)));
                }
                catch (Exception)
                {
                    warnings.Add(Path.GetFileNameWithoutExtension(path));
                }
            }

            sourceWarning = warnings.Count > 0
                ? "暂时无法读取 " + string.Join("、", warnings.Take(2)) +
                    (warnings.Count > 2 ? " 等 " + warnings.Count + " 份日程" : "") : null;
            if (local != null)
            {
                if (local.HasExpired(date))
                {
                    try { local.DeleteExpired(date); }
                    catch (Exception)
                    {
                        sourceWarning = "到期的临时日程清理失败。" +
                            (sourceWarning == null ? "" : "\n" + sourceWarning);
                    }
                }
                schedule.AddRange(local.Tasks.Where(task => IncludeSchedule(task, date))
                    .Select(task => Tuple.Create<ReviewPlan, ReviewTask>(null, task)));
            }
            var today = schedule.Where(entry => entry.Item2.Date == date).ToList();
            var history = schedule.Where(entry => entry.Item2.Date < date).OrderBy(entry => entry.Item2.Date).ToList();
            var pluginItems = ScheduleFromPlugins(date, now);
            var pluginHistory = pluginItems.Where(entry => entry.Historical).ToList();
            ShowFeedback();
            var key = new StringBuilder(date.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
            foreach (var entry in pluginItems)
                key.Append('\0').Append(entry.Key);
            foreach (var entry in schedule)
            {
                var task = entry.Item2;
                var plan = entry.Item1;
                key.Append('\0').Append(plan == null ? "" : plan.Path).Append('\0')
                    .Append(plan == null ? LocalSchedule.Name : plan.Course).Append('\0').Append(task.Row)
                    .Append('\0').Append(task.Date.ToString("yyyyMMdd", CultureInfo.InvariantCulture))
                    .Append('\0').Append(task.TimeLabel).Append('\0').Append(task.Topic)
                    .Append('\0').Append(task.Work).Append('\0').Append(task.Check).Append(task.Done).Append(task.CanCheck);
            }
            string current = key.ToString();
            if (current == lastRender)
                return;
            lastRender = current;

            int actionable = today.Count(entry => entry.Item2.CanCheck);
            int finished = today.Count(entry => entry.Item2.CanCheck && entry.Item2.Done);
            int linked = pluginItems.Count - pluginHistory.Count;
            progress.Text = actionable > 0 ? "已完成 " + finished + " / " + actionable :
                today.Count > 0 ? "今日无需打卡" : linked == 0 ? "今日无安排" : "";
            if (linked > 0)
                progress.Text += (progress.Text.Length == 0 ? "" : " · ") + "插件日程 " + linked + " 项";
            hoveredWorkbook = null;
            taskList.Children.Clear();
            foreach (var entry in pluginItems.Where(item => !item.Historical))
                taskList.Children.Add(entry.Card());
            if (history.Count + pluginHistory.Count > 0)
            {
                var header = new Button
                {
                    Content = (historyExpanded ? "▾  " : "▸  ") + "历史日程 · " + (history.Count + pluginHistory.Count) + " 项待完成",
                    Background = White, BorderBrush = BorderColor, BorderThickness = new Thickness(1),
                    Foreground = Accent, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand,
                    Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 0, 0, 8)
                };
                header.Click += (sender, args) =>
                {
                    historyExpanded = !historyExpanded;
                    lastRender = null;
                    Refresh();
                };
                taskList.Children.Add(header);
                if (historyExpanded)
                {
                    foreach (var entry in pluginHistory) taskList.Children.Add(entry.Card());
                    foreach (var entry in history)
                        taskList.Children.Add(TaskCard(entry.Item1, entry.Item2, true));
                }
            }
            else
                historyExpanded = false;
            if (today.Count == 0 && linked == 0)
            {
                taskList.Children.Add(new Border
                {
                    Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 7),
                    Child = Label(warnings.Count == 0 ? "复习表里没有这一天的日程。" : "已读到的复习表没有这一天的日程。", 13, Muted)
                });
                return;
            }
            foreach (var entry in today)
            {
                var plan = entry.Item1;
                var task = entry.Item2;
                taskList.Children.Add(TaskCard(plan, task));
            }
        }

        internal static bool IncludeSchedule(ReviewTask task, DateTime date)
        {
            return task.Date == date || (task.Date < date && task.CanCheck && !task.Done);
        }

        FrameworkElement TaskCard(ReviewPlan plan, ReviewTask task, bool historical = false)
        {
            string courseName = plan == null ? LocalSchedule.Name : plan.Course;
            var details = new StackPanel();
            var course = Label(historical ? task.Date.ToString("yyyy-MM-dd", Chinese) + " · " + courseName : courseName,
                12, Accent, true);
            details.Children.Add(course);
            var topic = expanded ? task.Topic : task.Topic.Replace("\r", "").Replace("\n", "  /  ");
            var title = Label(topic, expanded ? 17 : 13, Ink, true);
            title.Margin = new Thickness(0, 4, 0, 0);
            details.Children.Add(title);
            if (expanded)
            {
                if (task.CanCheck)
                    AddDetail(details, task.TimeLabel, Muted, true, 6);
                AddDetail(details, task.Work, Ink, false, 8);
                if (!string.IsNullOrEmpty(task.Check))
                {
                    AddDetail(details, "打勾前确认", Accent, true, 9);
                    AddDetail(details, task.Check, Muted, false, 2);
                }
            }

            var layout = new DockPanel { LastChildFill = true };
            CheckBox check = null;
            if ((expanded || historical) && task.CanCheck)
            {
                check = new CheckBox
                {
                    Content = "完成", IsChecked = task.Done, Foreground = Accent, FontSize = 14,
                    FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(12, 3, 0, 0), Padding = new Thickness(5, 0, 0, 0), Cursor = Cursors.Hand
                };
                AutomationProperties.SetName(check, courseName + " " + task.Topic + " 完成");
                bool restoring = false;
                RoutedEventHandler changed = (sender, args) =>
                {
                    if (restoring)
                        return;
                    var done = check.IsChecked == true;
                    restoring = true;
                    check.IsChecked = task.Done;
                    restoring = false;
                    if (plan == null)
                        SaveLocalCompletion(task, done);
                    else
                        Save(plan, task, done);
                };
                check.Checked += changed;
                check.Unchecked += changed;
                DockPanel.SetDock(check, Dock.Right);
                layout.Children.Add(check);
            }
            else
            {
                var badge = Label(task.CanCheck ? (task.Done ? "已完成" : "待完成") : "无需打卡", 11, Muted);
                badge.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(badge, Dock.Right);
                layout.Children.Add(badge);
            }
            layout.Children.Add(details);
            var card = new Border
            {
                Background = White, BorderBrush = BorderColor, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(12, expanded ? 12 : 9, 12, expanded ? 12 : 9),
                Margin = new Thickness(0, 0, 0, 7), Child = layout
            };
            Action updateHighlight = () =>
            {
                bool active = card.IsMouseOver || card.IsKeyboardFocusWithin;
                card.Background = active ? Hover : White;
                card.BorderBrush = active ? Accent : BorderColor;
            };
            bool pressed = false;
            card.MouseEnter += (sender, args) =>
            {
                updateHighlight();
                hoveredWorkbook = plan == null ? null : plan.Path;
            };
            card.MouseLeave += (sender, args) =>
            {
                pressed = false;
                updateHighlight();
                hoveredWorkbook = null;
            };
            card.IsKeyboardFocusWithinChanged += (sender, args) => updateHighlight();
            if (plan != null)
            {
                card.Focusable = true;
                KeyboardNavigation.SetIsTabStop(card, true);
                AutomationProperties.SetName(card, "打开 " + courseName + " 的工作簿");
                card.Cursor = Cursors.Hand;
                card.MouseLeftButtonDown += (sender, args) =>
                {
                    if (check != null && check.IsMouseOver)
                        return;
                    pressed = true;
                    card.Focus();
                };
                card.MouseLeftButtonUp += (sender, args) =>
                {
                    if (!pressed || (check != null && check.IsMouseOver))
                        return;
                    pressed = false;
                    OpenWorkbook(plan.Path);
                };
                card.KeyDown += (sender, args) =>
                {
                    if (args.Key == Key.Enter && card.IsKeyboardFocused)
                    {
                        args.Handled = true;
                        OpenWorkbook(plan.Path);
                    }
                };
            }
            return card;
        }

        void OpenWorkbook(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetMessage("无法打开工作簿。" + ex.Message, true);
            }
        }

        void UpdateHeaderActions()
        {
            var visibility = selectedPlugin == null ? Visibility.Visible : Visibility.Collapsed;
            import.Visibility = visibility;
            template.Visibility = visibility;
            add.Visibility = visibility;
            generateSchedule.Visibility = visibility;
            homeworkRefresh.Visibility = showingHomework ? Visibility.Visible : Visibility.Collapsed;
            homeworkLogin.Visibility = showingHomework ? Visibility.Visible : Visibility.Collapsed;
            UpdateXcpcToolbar();
            UpdateCustomToolbar();
            todayTab.Background = selectedPlugin == null ? ActiveTab : HeaderButton;
            todayTab.Foreground = selectedPlugin == null ? Ink : ButtonText;
        }

        void RefreshStartupLabel()
        {
            try
            {
                startupButton.Content = startup.IsEnabled() ? "取消开机自启动" : "设为开机自启动";
                startupButton.IsEnabled = true;
            }
            catch (Exception)
            {
                startupButton.IsEnabled = false;
                ShowStartupFeedback("无法读取自启动设置", ErrorColor);
            }
        }

        void ToggleStartup()
        {
            try
            {
                bool enabled = startup.Toggle();
                startupButton.Content = enabled ? "取消开机自启动" : "设为开机自启动";
                ShowStartupFeedback(enabled ? "已开启自启动" : "已关闭自启动", Accent);
            }
            catch (InvalidOperationException ex)
            {
                ShowStartupFeedback(ex.Message, ErrorColor);
            }
            catch (Exception)
            {
                ShowStartupFeedback("无法更改自启动设置", ErrorColor);
            }
        }

        void ShowStartupFeedback(string messageText, Brush color)
        {
            startupFeedback.Text = messageText;
            startupFeedback.Foreground = color;
            startupFeedback.Visibility = Visibility.Visible;
        }

        async Task RefreshHomeworkAsync()
        {
            if (plugins.Homework.Hidden || refreshingHomework || openingHomeworkPage)
            {
                RenderHomework();
                return;
            }
            refreshingHomework = true;
            homeworkError = null;
            RenderHomework();
            try
            {
                var items = await homework.ReadAsync();
                homeworkNeedsLogin = items == null;
                if (items != null)
                {
                    var previous = pendingHomework.ToLookup(item => item.Identity, StringComparer.Ordinal);
                    foreach (var item in items)
                    {
                        var prior = previous[item.Identity].FirstOrDefault();
                        if (prior != null) item.RetainDeadline(prior);
                    }
                }
                pendingHomework.Clear();
                if (items != null)
                    pendingHomework.AddRange(items.OrderBy(item => item.EndsAt ?? DateTimeOffset.MaxValue)
                        .ThenBy(item => item.Title, StringComparer.CurrentCulture));
                if (items != null && StudyEnabled)
                    RunStudyQueue();
            }
            catch (Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException)
            {
                homeworkError = "此电脑需要 Microsoft Edge WebView2 运行时。";
            }
            catch (IOException ex)
            {
                homeworkError = ex.Message;
            }
            catch (Exception)
            {
                homeworkError = "读取学习通失败，可点击刷新重试。";
            }
            finally
            {
                refreshingHomework = false;
                nextHomeworkRefresh = DateTimeOffset.Now.AddSeconds(60);
                Refresh();
            }
        }

        async Task OpenHomeworkAsync(Uri page, bool signIn, HomeworkItem item = null)
        {
            if (openingHomeworkPage)
                return;
            openingHomeworkPage = true;
            try
            {
                await homework.ShowPageAsync(page, signIn, StudyConfigured ? item : null);
            }
            catch (Exception ex)
            {
                homeworkError = ex is Microsoft.Web.WebView2.Core.WebView2RuntimeNotFoundException
                    ? "请先安装 Microsoft Edge WebView2 运行时，再登录学习通。"
                    : "无法打开学习通页面，请稍后重试。";
                if (showingHomework) RenderHomework();
                else SetMessage(homeworkError, true);
                return;
            }
            finally { openingHomeworkPage = false; }
            if (!plugins.Homework.Hidden)
                await RefreshHomeworkAsync();
        }

        async Task OpenHomeworkSubmissionAsync(HomeworkItem item)
        {
            if (openingHomeworkSubmission || item.Page == null) return;
            openingHomeworkSubmission = true;
            try { OpenPluginPage(await homework.ResolveSubmissionPageAsync(item.Page)); }
            finally { openingHomeworkSubmission = false; }
        }

        void RenderHomework()
        {
            if (!showingHomework)
                return;
            var now = DateTimeOffset.Now;
            homeworkRefresh.IsEnabled = !refreshingHomework;
            progress.Text = refreshingHomework && pendingHomework.Count == 0 ? "正在读取学习通…" :
                homeworkNeedsLogin ? "学习通作业" : "待提交 " + pendingHomework.Count + " 项";
            feedback.Text = homeworkError ?? "";
            feedback.Foreground = ErrorColor;
            feedback.Visibility = feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            string key = string.Join("\0", pendingHomework.Select(item =>
                item.Link + "\0" + item.Title + "\0" + item.Course + "\0" + item.FormatCountdown(now))) +
                "\0" + homeworkNeedsLogin + refreshingHomework + homeworkError + "\0" + studyViewVersion;
            if (key == lastHomeworkRender)
                return;
            lastHomeworkRender = key;
            taskList.Children.Clear();
            if (pendingHomework.Count == 0)
            {
                var hint = refreshingHomework ? "" : homeworkNeedsLogin ? "展开后可登录学习通并同步作业。" :
                    homeworkError == null ? "当前没有待提交的作业。" : "";
                if (hint.Length != 0)
                {
                    var label = Label(hint, 13, Muted);
                    label.Margin = new Thickness(0, 3, 0, 9);
                    taskList.Children.Add(label);
                }
                return;
            }
            foreach (var item in pendingHomework)
                taskList.Children.Add(HomeworkCard(item, now));
        }

        FrameworkElement HomeworkCard(HomeworkItem item, DateTimeOffset now)
        {
            var detail = new StackPanel { Margin = new Thickness(12, 9, 12, 9) };
            if (!string.IsNullOrEmpty(item.Course))
                AddDetail(detail, item.Course, Accent, true, 0);
            AddDetail(detail, item.Title, Ink, true, 3);
            var countdown = Label(item.FormatCountdown(now), 12, Muted);
            countdown.Margin = new Thickness(0, 5, 0, 0);
            if (item.EndsAt.HasValue)
                countdown.ToolTip = "约 " + item.EndsAt.Value.ToLocalTime().ToString("M月d日 HH:mm", Chinese) + " 截止";
            detail.Children.Add(countdown);

            if (item.Page == null)
                return AddStudyActions(item, new Border
                {
                    Child = detail, Background = White, BorderBrush = BorderColor, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9), Margin = new Thickness(0, 0, 0, 7)
                });

            var card = new Button
            {
                Content = detail, Background = White, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 7),
                Template = HomeworkCardTemplate, ToolTip = "打开学习通作业页面"
            };
            AutomationProperties.SetName(card, "打开作业 " + item.Title);
            card.Click += async (sender, args) => await OpenHomeworkSubmissionAsync(item);
            return AddStudyActions(item, card);
        }

        static ControlTemplate CreateHomeworkCardTemplate()
        {
            var border = new FrameworkElementFactory(typeof(Border), "CardSurface");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
            foreach (var property in new[] { BackgroundProperty, BorderBrushProperty, BorderThicknessProperty })
                border.SetValue(property, new TemplateBindingExtension(property));
            border.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
            {
                var highlight = new Trigger { Property = property, Value = true };
                highlight.Setters.Add(new Setter(Border.BackgroundProperty, Hover, "CardSurface"));
                highlight.Setters.Add(new Setter(Border.BorderBrushProperty, Accent, "CardSurface"));
                template.Triggers.Add(highlight);
            }
            return template;
        }

        void Save(ReviewPlan plan, ReviewTask task, bool done)
        {
            if (saving)
                return;
            if (task.Date > ReviewPlan.StudyDate(DateTime.Now))
            {
                SetMessage("已切换到新一天的日程。", false);
                Refresh();
                return;
            }
            saving = true;
            taskList.IsEnabled = false;
            expandedOptions.IsEnabled = false;
            toggle.IsEnabled = false;
            SetMessage("正在写入 " + plan.Course + "…", false);
            var worker = new Thread(() =>
            {
                string error = null;
                try { ExcelSync.Write(plan, task, done); }
                catch (InvalidOperationException ex) { error = ex.Message; }
                catch (COMException) { error = "Excel 写入失败。请检查文件占用、只读状态或工作表保护后重试。"; }
                catch (Exception ex) { error = "写入失败。" + ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    saving = false;
                    taskList.IsEnabled = true;
                    expandedOptions.IsEnabled = true;
                    toggle.IsEnabled = true;
                    SetMessage(error ?? (done ? "已同步到 " + plan.Course : "已取消完成并同步到 " + plan.Course), error != null);
                    Refresh();
                }));
            });
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        void SaveLocalCompletion(ReviewTask task, bool done)
        {
            var date = ReviewPlan.StudyDate(DateTime.Now);
            if (task.Date <= date && task.Date > date.AddDays(-10))
            {
                try
                {
                    local.SetDone(task, done);
                    SetMessage(done ? "已完成临时日程" : "已取消完成临时日程", false);
                }
                catch (Exception ex)
                {
                    SetMessage("保存临时日程失败。" + ex.Message, true);
                }
            }
            Refresh();
        }

        void AddLocalTask(object sender, RoutedEventArgs args)
        {
            if (local == null)
            {
                SetMessage("无法读取本地临时日程。", true);
                return;
            }
            var dialog = DialogWindow("新增单日日程", 440);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label("新增单日日程", 20, Ink, true));
            AddDetail(body, "日期", Muted, true, 12);
            var today = ReviewPlan.StudyDate(DateTime.Now);
            var date = new DatePicker
            {
                SelectedDate = today, DisplayDateStart = today, Language = System.Windows.Markup.XmlLanguage.GetLanguage("zh-CN"),
                FirstDayOfWeek = DayOfWeek.Monday, Margin = new Thickness(0, 4, 0, 0)
            };
            AutomationProperties.SetName(date, "日期");
            body.Children.Add(date);
            AddDetail(body, "任务", Muted, true, 11);
            var topic = new TextBox { Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(5), MaxLength = 100 };
            AutomationProperties.SetName(topic, "任务");
            body.Children.Add(topic);
            AddDetail(body, "备注（选填）", Muted, true, 11);
            var notes = new TextBox
            {
                Margin = new Thickness(0, 4, 0, 0), Padding = new Thickness(5), MaxLength = 500,
                AcceptsReturn = true, Height = 68, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            AutomationProperties.SetName(notes, "备注");
            body.Children.Add(notes);
            AddDetail(body, "只在所选日期显示，启动时会清理已满 10 天的记录。", Muted, false, 10);
            var error = Label("", 12, ErrorColor);
            body.Children.Add(error);
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var save = ButtonFor("保存");
            var cancel = ButtonFor("取消");
            save.IsDefault = true;
            cancel.IsCancel = true;
            actions.Children.Add(save);
            actions.Children.Add(cancel);
            body.Children.Add(actions);
            save.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(topic.Text) || !date.SelectedDate.HasValue ||
                    date.SelectedDate.Value.Date < ReviewPlan.StudyDate(DateTime.Now))
                {
                    error.Text = "请填写任务，并选择今天或之后的有效日期。";
                    return;
                }
                try
                {
                    local.Add(date.SelectedDate.Value.Date, topic.Text.Trim(), notes.Text.Trim());
                }
                catch (Exception ex)
                {
                    error.Text = "保存失败。" + ex.Message;
                    return;
                }
                dialog.Close();
                SetMessage("已新增临时日程", false);
                Refresh();
            };
            dialog.Loaded += (s, e) => topic.Focus();
            dialog.ShowDialog();
        }

        void ManagePlans(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("管理日程", 560);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label("管理日程", 20, Ink, true));
            var list = new ListBox
            {
                Margin = new Thickness(0, 12, 0, 0), BorderBrush = BorderColor,
                MaxHeight = 350, Padding = new Thickness(3)
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            body.Children.Add(list);
            var result = Label("", 12, Muted);
            result.Margin = new Thickness(0, 9, 0, 0);
            body.Children.Add(result);

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 12, 0, 0)
            };
            var remove = ButtonFor("删除日程", DangerBackground, ErrorColor);
            var close = ButtonFor("关闭");
            close.IsCancel = true;
            actions.Children.Add(remove);
            actions.Children.Add(close);
            body.Children.Add(actions);

            Action reload = () =>
            {
                list.Items.Clear();
                foreach (var path in imports)
                {
                    string name = Path.GetFileNameWithoutExtension(path);
                    try { name = ReviewPlan.Load(path).Course; }
                    catch (Exception) { }
                    var summary = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
                    summary.Children.Add(Label(name, 14, Ink, true));
                    AddDetail(summary, path, Muted, false, 3);
                    var item = new ListBoxItem { Content = summary, Tag = path };
                    AutomationProperties.SetName(item, name);
                    list.Items.Add(item);
                }
                if (local != null)
                {
                    var date = ReviewPlan.StudyDate(DateTime.Now);
                    foreach (var task in local.Tasks.Where(entry => entry.Date > date.AddDays(-10))
                        .OrderByDescending(entry => entry.Date))
                    {
                        var summary = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
                        summary.Children.Add(Label(task.Topic, 14, Ink, true));
                        string dateText = task.Date.ToString("yyyy-MM-dd", Chinese);
                        string status = task.Date < date ? "已归档" : task.Date == date ? "今日" : "待到期";
                        AddDetail(summary, LocalSchedule.Name + "  ·  " + dateText + "  ·  " + status, Muted, false, 3);
                        AddDetail(summary, task.Work, Muted, false, 3);
                        var item = new ListBoxItem { Content = summary, Tag = task };
                        AutomationProperties.SetName(item, task.Topic);
                        list.Items.Add(item);
                    }
                }
                if (list.Items.Count == 0)
                    result.Text = "小组件中没有已添加的日程。";
                remove.IsEnabled = list.SelectedItem != null;
            };
            list.SelectionChanged += (s, e) => remove.IsEnabled = list.SelectedItem != null;
            remove.Click += (s, e) =>
            {
                var item = (ListBoxItem)list.SelectedItem;
                string name = AutomationProperties.GetName(item);
                var temporary = item.Tag as ReviewTask;
                if (temporary != null)
                {
                    if (ConfirmDelete(dialog, "删除日程", "要删除临时日程「" + name + "」吗？", "确认", "取消") != true)
                        return;
                    try
                    {
                        local.Delete(temporary);
                        reload();
                        result.Foreground = Muted;
                        result.Text = "已删除临时日程。";
                        Refresh();
                    }
                    catch (Exception ex)
                    {
                        result.Text = "删除失败。" + ex.Message;
                        result.Foreground = ErrorColor;
                    }
                    return;
                }

                var path = (string)item.Tag;
                if (ConfirmDelete(dialog, "删除日程", "要从小组件中移除「" + name + "」的全部日程吗？",
                    "确认", "取消") != true)
                    return;
                bool? deleteFile = ConfirmDelete(dialog, "是否同时删除 XLSX",
                    "要把下面的文件移到回收站吗？\n" + path, "同时删除 XLSX", "仅移除日程");
                if (!deleteFile.HasValue)
                    return;

                var nextImports = imports.Where(file => !string.Equals(file, path, StringComparison.OrdinalIgnoreCase)).ToList();
                try
                {
                    SaveSources(nextImports);
                }
                catch (Exception ex)
                {
                    result.Text = "删除日程失败。" + ex.Message;
                    result.Foreground = ErrorColor;
                    return;
                }
                reload();
                result.Text = "已移除「" + name + "」的日程。";
                result.Foreground = Muted;
                if (deleteFile.Value && File.Exists(path))
                {
                    try
                    {
                        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                        result.Text = "已移除「" + name + "」，XLSX 已移到回收站。";
                    }
                    catch (Exception ex)
                    {
                        result.Text = "日程已移除，XLSX 删除失败。" + ex.Message;
                        result.Foreground = ErrorColor;
                    }
                }
                Refresh();
            };
            reload();
            dialog.ShowDialog();
        }

        Window DialogWindow(string title, double width, Window owner = null)
        {
            return new Window
            {
                Owner = owner ?? this, Title = title, Width = width, Background = Surface,
                SizeToContent = SizeToContent.Height, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = FontFamily, Topmost = true
            };
        }

        bool? ConfirmDelete(Window owner, string title, string text, string confirm, string cancel)
        {
            var dialog = DialogWindow(title, 450, owner);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label(title, 18, Ink, true));
            AddDetail(body, text, Muted, false, 8);
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 15, 0, 0)
            };
            var accept = ButtonFor(confirm, DangerBackground, ErrorColor);
            var decline = ButtonFor(cancel);
            bool? result = null;
            accept.Click += (sender, args) => { result = true; dialog.Close(); };
            decline.Click += (sender, args) => { result = false; dialog.Close(); };
            actions.Children.Add(accept);
            actions.Children.Add(decline);
            body.Children.Add(actions);
            dialog.Loaded += (sender, args) => decline.Focus();
            dialog.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape)
                {
                    args.Handled = true;
                    dialog.Close();
                }
            };
            dialog.ShowDialog();
            return result;
        }

        void CreateTemplate(object sender, RoutedEventArgs args)
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存新的复习日程模板", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = "study-plan.xlsx", DefaultExt = ".xlsx", AddExtension = true, OverwritePrompt = false
            };
            if (dialog.ShowDialog(this) != true)
                return;
            if (File.Exists(dialog.FileName))
            {
                SetMessage("该文件已存在，请为模板使用新的文件名。", true);
                return;
            }
            try
            {
                using (var source = typeof(Widget).Assembly.GetManifestResourceStream("ReviewWidget.Template.xlsx"))
                using (var target = new FileStream(dialog.FileName, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    source.CopyTo(target);
            }
            catch (Exception ex)
            {
                SetMessage("创建模板失败。" + ex.Message, true);
                return;
            }
            try
            {
                RegisterImports(new[] { dialog.FileName });
                SetMessage("已新建并导入模板。填好日程后保存，任务会自动出现。", false);
            }
            catch (Exception ex)
            {
                SetMessage("已生成模板，导入失败。" + ex.Message, true);
            }
            Refresh();
            OpenWorkbook(dialog.FileName);
        }

        void ImportPlans(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "导入复习日程", Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", Multiselect = true,
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var added = new List<string>();
            var errors = new List<string>();
            foreach (var path in dialog.FileNames)
            {
                if (imports.Concat(added).Contains(path, StringComparer.OrdinalIgnoreCase))
                    continue;
                try
                {
                    ReviewPlan.Load(path);
                    added.Add(path);
                }
                catch (Exception ex)
                {
                    errors.Add(Path.GetFileName(path) + "  " + ex.Message);
                }
            }
            if (added.Count > 0)
            {
                try
                {
                    RegisterImports(added);
                }
                catch (Exception ex)
                {
                    SetMessage("保存导入列表失败。" + ex.Message, true);
                    return;
                }
            }
            SetMessage(added.Count > 0 ? "已导入 " + added.Count + " 份日程" :
                errors.Count == 0 ? "所选文件已在小组件中" : "导入失败", errors.Count > 0);
            Refresh();
            if (errors.Count > 0)
                MessageBox.Show(this, string.Join("\n\n", errors), "部分文件未能导入", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        void RegisterImports(IEnumerable<string> added)
        {
            SaveSources(imports.Concat(added).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        }

        void SaveSources(List<string> nextImports)
        {
            Directory.CreateDirectory(DataDirectory);
            string temp = importList + ".tmp";
            File.WriteAllLines(temp, nextImports);
            if (File.Exists(importList))
                File.Replace(temp, importList, null);
            else
                File.Move(temp, importList);
            imports.Clear();
            imports.AddRange(nextImports);
        }

        void SetMessage(string text, bool isError)
        {
            message = text;
            messageIsError = isError;
            ShowFeedback();
        }

        void ShowFeedback()
        {
            feedback.Text = string.Join("\n", new[] { message, sourceWarning }.Where(text => !string.IsNullOrEmpty(text)));
            feedback.Foreground = messageIsError || sourceWarning != null ? ErrorColor : Muted;
            feedback.Visibility = feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        static void AddDetail(Panel parent, string text, Brush color, bool bold, double gap)
        {
            if (text.Length == 0)
                return;
            var line = Label(text, 13, color, bold);
            line.Margin = new Thickness(0, gap, 0, 0);
            parent.Children.Add(line);
        }

        static TextBlock Label(string text, double fontSize, Brush color, bool bold = false)
        {
            return new TextBlock
            {
                Text = text, FontSize = fontSize, Foreground = color, TextWrapping = TextWrapping.Wrap,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal
            };
        }

        static Button ButtonFor(string label, Brush background = null, Brush foreground = null)
        {
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            presenter.SetValue(MarginProperty, new Thickness(9, 4, 9, 4));
            border.AppendChild(presenter);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
            foreach (var property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
            {
                var highlight = new Trigger { Property = property, Value = true };
                highlight.Setters.Add(new Setter(BackgroundProperty, background == null ? Accent : DangerHover));
                template.Triggers.Add(highlight);
            }
            return new Button
            {
                Content = label, Foreground = foreground ?? ButtonText, Background = background ?? HeaderButton, Template = template,
                Margin = new Thickness(5, 0, 0, 0), MinHeight = 30, FontSize = 12, Cursor = Cursors.Hand
            };
        }

        static Button IconButton(string icon, string description)
        {
            var button = ButtonFor(icon);
            button.FontSize = 17;
            button.MinWidth = 32;
            button.ToolTip = description;
            AutomationProperties.SetName(button, description);
            return button;
        }

        static UIElement ExpandIcon(bool expanded)
        {
            string arrows = expanded
                ? "M 3,3 L 7,7 M 3,7 H 7 V 3 M 15,15 L 11,11 M 15,11 H 11 V 15"
                : "M 7,7 L 3,3 M 3,7 V 3 H 7 M 11,11 L 15,15 M 11,15 H 15 V 11";
            return new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(arrows), Width = 18, Height = 18,
                Stroke = ButtonText, StrokeThickness = 1.5, StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
        }

        static TabItem SectionTab(string label)
        {
            var border = new FrameworkElementFactory(typeof(Border), "TabSurface");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
            border.SetValue(TextElement.ForegroundProperty, new TemplateBindingExtension(ForegroundProperty));
            var text = new FrameworkElementFactory(typeof(ContentPresenter));
            text.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            text.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            text.SetValue(MarginProperty, new Thickness(9, 4, 9, 4));
            border.AppendChild(text);
            var template = new ControlTemplate(typeof(TabItem)) { VisualTree = border };

            var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, TabHover, "TabSurface"));
            template.Triggers.Add(hover);
            var active = new Trigger { Property = Selector.IsSelectedProperty, Value = true };
            active.Setters.Add(new Setter(Border.BackgroundProperty, ActiveTab, "TabSurface"));
            active.Setters.Add(new Setter(TextElement.ForegroundProperty, Ink, "TabSurface"));
            template.Triggers.Add(active);

            return new TabItem
            {
                Header = label, Template = template, Background = HeaderButton, Foreground = HeaderMuted,
                MinWidth = 72, MaxWidth = 94, MinHeight = 31, Margin = new Thickness(0, 0, 5, 0),
                ToolTip = label,
                FontSize = 13, FontWeight = FontWeights.SemiBold, Cursor = Cursors.Hand
            };
        }

        static Brush Paint(string hex)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
    }
}

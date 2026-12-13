using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;

namespace ReviewWidget
{
    sealed class PluginStudyItem : StudyItem
    {
        readonly string key;
        public override string Identity { get { return key; } }

        public PluginStudyItem(InstalledPlugin plugin, PluginItem item)
        {
            key = "plugin\n" + plugin.Manifest.Id + "\n" + item.Id;
            Title = item.Title;
            Course = plugin.Manifest.Name;
        }
    }

    sealed class PluginScheduleContribution
    {
        public string Key;
        public bool Historical;
        public Func<FrameworkElement> Card;
    }

    sealed partial class Widget
    {
        readonly PluginRegistry plugins = new PluginRegistry(DataDirectory);
        readonly HashSet<string> pluginStudies = new HashSet<string>();
        InstalledPlugin selectedPlugin;
        bool rebuildingTabs;
        bool refreshingPlugins;
        int pluginVersion;
        string lastPluginRender;
        readonly WrapPanel customActions = new WrapPanel();

        void UpdateCustomToolbar()
        {
            customActions.Children.Clear();
            if (selectedPlugin == null || selectedPlugin.IsBuiltIn)
            {
                customActions.Visibility = Visibility.Collapsed;
                return;
            }
            customActions.Visibility = Visibility.Visible;
            foreach (var action in selectedPlugin.Manifest.Actions ?? new PluginAction[0])
            {
                var control = ButtonFor(action.Title);
                control.Click += (sender, args) => OpenPluginPage(action.Page);
                customActions.Children.Add(control);
            }
            if (selectedPlugin.Manifest.Feed != null)
            {
                var control = ButtonFor("刷新");
                var plugin = selectedPlugin;
                control.Click += async (sender, args) =>
                {
                    plugin.RefreshAfter = default(DateTimeOffset);
                    await PollPluginsAsync();
                };
                customActions.Children.Add(control);
            }
        }

        void RebuildPluginTabs(InstalledPlugin preferred)
        {
            rebuildingTabs = true;
            try
            {
                sectionTabs.Items.Clear();
                sectionTabs.Items.Add(new TabItem { Visibility = Visibility.Collapsed });
                foreach (var plugin in plugins.All.Where(entry => !entry.Hidden))
                {
                    var tab = SectionTab(plugin.Manifest.Name);
                    tab.Tag = plugin;
                    sectionTabs.Items.Add(tab);
                    if (preferred == plugin)
                        sectionTabs.SelectedItem = tab;
                }
                if (sectionTabs.SelectedIndex < 0)
                    sectionTabs.SelectedIndex = 0;
            }
            finally { rebuildingTabs = false; }
            ResizePluginTabs();
        }

        void ResizePluginTabs()
        {
            if (double.IsNaN(Width)) return;
            double available = Math.Max(72, Width - 146);
            sectionTabs.MinWidth = 0;
            sectionTabs.MaxWidth = available;
            if (sectionTabs.Items.Count - 1 > 5)
            {
                sectionTabs.MaxWidth = Math.Min(available, 5 * 82);
                sectionTabs.MinWidth = sectionTabs.MaxWidth;
            }
        }

        async void SwitchSection()
        {
            if (rebuildingTabs)
                return;
            var tab = sectionTabs.SelectedItem as TabItem;
            selectedPlugin = tab == null ? null : tab.Tag as InstalledPlugin;
            showingHomework = selectedPlugin != null && selectedPlugin.IsHomework;
            hoveredWorkbook = null;
            UpdateHeaderActions();
            lastRender = lastHomeworkRender = lastPluginRender = null;
            scroll.ScrollToTop();
            Refresh();
            if (showingHomework)
                await RefreshHomeworkAsync();
            else if (selectedPlugin != null && selectedPlugin.IsXcpc)
                await PollXcpcAsync(false);
            else if (selectedPlugin != null)
                await PollPluginsAsync();
        }

        async Task PollPluginsAsync()
        {
            if (refreshingPlugins)
                return;
            var due = plugins.All.Where(plugin => !plugin.Hidden && !string.IsNullOrEmpty(plugin.Manifest.Feed) &&
                plugin.RefreshAfter <= DateTimeOffset.Now).ToArray();
            if (due.Length == 0)
                return;
            refreshingPlugins = true;
            try { await Task.WhenAll(due.Select(PluginRegistry.RefreshAsync)); }
            finally
            {
                refreshingPlugins = false;
                pluginVersion++;
                Refresh();
            }
        }

        void AddPlugin(object sender, RoutedEventArgs args)
        {
            var dialog = new OpenFileDialog
            {
                Title = "添加插件", Filter = "插件定义 (*.json)|*.json", CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true)
                return;
            try
            {
                var plugin = plugins.Add(dialog.FileName);
                RebuildPluginTabs(plugin);
                SwitchSection();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, PluginError(ex), "添加插件", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void ShowSettings(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("设置", 350);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label("设置", 20, Ink, true));
            foreach (var entry in new[]
            {
                Tuple.Create("管理日程", new RoutedEventHandler(ManagePlans)),
                Tuple.Create("管理插件", new RoutedEventHandler(ManagePlugins)),
                Tuple.Create("大模型 API", new RoutedEventHandler(ShowStudySettings)),
                Tuple.Create("主题与配色", new RoutedEventHandler(ShowThemeSettings))
            })
            {
                var button = ButtonFor(entry.Item1);
                button.Margin = new Thickness(0, 10, 0, 0);
                button.Click += (s, e) =>
                {
                    dialog.Close();
                    entry.Item2(s, e);
                };
                body.Children.Add(button);
            }
            startupButton.Margin = new Thickness(0, 10, 0, 0);
            startupFeedback.Margin = new Thickness(0, 6, 0, 0);
            startupFeedback.Visibility = Visibility.Collapsed;
            body.Children.Add(startupButton);
            body.Children.Add(startupFeedback);
            RefreshStartupLabel();
            try { dialog.ShowDialog(); }
            finally
            {
                body.Children.Remove(startupButton);
                body.Children.Remove(startupFeedback);
            }
        }

        void ManagePlugins(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("管理插件", 450);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label("管理插件", 20, Ink, true));
            var list = new ListBox { Margin = new Thickness(0, 10, 0, 0), MaxHeight = 280 };
            body.Children.Add(list);
            var info = Label(plugins.LoadError ?? "隐藏后，栏目和该插件提供的今日日程都会隐藏。", 12, Muted);
            info.Margin = new Thickness(0, 8, 0, 8);
            body.Children.Add(info);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            body.Children.Add(buttons);
            var hide = ButtonFor("隐藏");
            var remove = ButtonFor("移除", DangerBackground, ErrorColor);
            var close = ButtonFor("关闭");
            close.IsCancel = true;
            buttons.Children.Add(hide);
            buttons.Children.Add(remove);
            buttons.Children.Add(close);
            Func<InstalledPlugin> selection = () =>
            {
                var row = list.SelectedItem as ListBoxItem;
                return row == null ? null : row.Tag as InstalledPlugin;
            };
            list.SelectionChanged += (s, e) =>
            {
                var plugin = selection();
                hide.IsEnabled = plugin != null && plugins.LoadError == null;
                hide.Content = plugin != null && plugin.Hidden ? "显示" : "隐藏";
                remove.IsEnabled = hide.IsEnabled && !plugin.IsBuiltIn;
            };
            Action<InstalledPlugin> reload = current =>
            {
                list.Items.Clear();
                foreach (var plugin in plugins.All)
                {
                    var row = new ListBoxItem
                    {
                        Tag = plugin,
                        Content = (plugin.IsHomework ? "学习通作业" : plugin.Manifest.Name) +
                            (plugin.Hidden ? " · 已隐藏" : " · 已显示")
                    };
                    list.Items.Add(row);
                    if (plugin == current) list.SelectedItem = row;
                }
                if (list.SelectedIndex < 0) list.SelectedIndex = 0;
            };
            hide.Click += (s, e) =>
            {
                var plugin = selection();
                if (plugin == null) return;
                try
                {
                    plugins.SetHidden(plugin, !plugin.Hidden);
                    if (plugin.IsHomework && !plugin.Hidden)
                    {
                        homeworkNeedsLogin = false;
                        nextHomeworkRefresh = default(DateTimeOffset);
                    }
                    RebuildPluginTabs(selectedPlugin);
                    SwitchSection();
                    reload(plugin);
                }
                catch (Exception ex) { info.Text = PluginError(ex); }
            };
            remove.Click += (s, e) =>
            {
                var plugin = selection();
                if (plugin == null || ConfirmDelete(dialog, "移除插件", "要移除「" + plugin.Manifest.Name + "」吗？", "确认", "取消") != true)
                    return;
                try
                {
                    plugins.Remove(plugin);
                    RebuildPluginTabs(selectedPlugin);
                    SwitchSection();
                    reload(null);
                }
                catch (Exception ex) { info.Text = PluginError(ex); }
            };
            reload(null);
            dialog.ShowDialog();
        }

        static string PluginError(Exception error)
        {
            return error is InvalidDataException ? error.Message : "无法保存插件设置，请检查本地目录。";
        }

        void RenderPlugin(InstalledPlugin plugin)
        {
            if (plugin.IsXcpc)
            {
                RenderXcpc();
                return;
            }
            var items = plugin.Items.OrderBy(item => item.Deadline ?? DateTimeOffset.MaxValue).ToList();
            progress.Text = plugin.Manifest.Name + " · " + items.Count + " 项";
            string problem = plugin.Error ?? (items.Count == 0 ? "暂无可显示的项目。" : "");
            feedback.Text = problem;
            feedback.Foreground = plugin.Error == null ? Muted : ErrorColor;
            feedback.Visibility = problem.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            string key = plugin.Manifest.Id + "\0" + pluginVersion + "\0" + studyViewVersion + "\0" + expanded;
            if (key == lastPluginRender)
                return;
            lastPluginRender = key;
            taskList.Children.Clear();
            foreach (var item in items)
                taskList.Children.Add(PluginCard(plugin, item));
        }

        List<PluginScheduleContribution> ScheduleFromPlugins(DateTime date, DateTimeOffset now)
        {
            var cards = new List<PluginScheduleContribution>();
            foreach (var plugin in plugins.All.Where(entry => !entry.Hidden))
            {
                if (plugin.IsHomework)
                {
                    foreach (var item in pendingHomework.Where(item => ChaoxingSchedule.Include(item, now)))
                        cards.Add(new PluginScheduleContribution
                        {
                            Key = "homework:" + item.Identity + "\0" + item.Link + "\0" + item.Title +
                                "\0" + item.Course + "\0" + item.FormatCountdown(now),
                            Card = () => HomeworkScheduleCard(item, now)
                        });
                }
                else if (plugin.IsXcpc)
                    cards.AddRange(XcpcSchedule(date));
                else
                    foreach (var item in plugin.Items.Where(item => item.IsToday(date, now, plugin.Manifest.Schedule))
                        .OrderBy(item => item.Deadline ?? DateTimeOffset.MaxValue))
                        cards.Add(new PluginScheduleContribution
                        {
                            Key = plugin.Manifest.Id + ":" + item.Id + ":" + pluginVersion,
                            Card = () => PluginCard(plugin, item)
                        });
            }
            return cards;
        }

        FrameworkElement HomeworkScheduleCard(HomeworkItem item, DateTimeOffset now)
        {
            string course = string.IsNullOrWhiteSpace(item.Course) ? "学习通作业" : item.Course + " · 学习通作业";
            var card = LinkedCard(course, item.Title, item.FormatCountdown(now));
            ShowCardMenu(card, () =>
            {
                var record = FindStudy(item);
                StudySource opened;
                bool noQuestions = record != null && record.Status == "skipped" ||
                    openedQuestions.TryGetValue(item.Identity, out opened) && opened.NonQuestion && !opened.HasInput;
                var view = ViewSolution(record, noQuestions ? "此作业无需题目解析。" : "解析 PDF 尚未生成。");
                var submit = new MenuItem { Header = "去提交", IsEnabled = item.Page != null };
                submit.Click += async (sender, args) => await OpenHomeworkSubmissionAsync(item);
                return new[] { view, submit };
            });
            return card;
        }

        FrameworkElement PluginCard(InstalledPlugin plugin, PluginItem item)
        {
            string detail = item.Deadline.HasValue ? item.Deadline.Value.ToLocalTime().ToString("M月d日 HH:mm", Chinese) + " 截止" :
                item.Date ?? "";
            if (!string.IsNullOrWhiteSpace(item.Details))
                detail += (detail.Length == 0 ? "" : "\n") + item.Details;
            var card = LinkedCard(plugin.Manifest.Name, item.Title, detail);
            var study = new PluginStudyItem(plugin, item);
            bool hasQuestions = item.Questions != null && item.Questions.Length > 0;
            if (hasQuestions)
            {
                ShowCardMenu(card, () =>
                {
                    var record = FindStudy(study);
                    var actions = new List<MenuItem> { ViewSolution(record,
                        record != null && record.Status == "skipped" ? "此项目无需题目解析。" : "解析 PDF 尚未生成。") };
                    if (record == null || record.Status == "failed" || record.Status == "requested" ||
                        record.Status == "answered" && !File.Exists(record.Pdf))
                    {
                        var generate = new MenuItem
                        {
                            Header = record == null ? "使用大模型生成解析" :
                                record.Status == "answered" ? "导出解析 PDF" : "重试解析",
                            IsEnabled = !pluginStudies.Contains(study.Identity)
                        };
                        generate.Click += async (s, e) => await GeneratePluginStudyAsync(plugin, item, study, record);
                        actions.Add(generate);
                    }
                    if (item.Page != null)
                    {
                        var open = new MenuItem { Header = "打开网页" };
                        open.Click += (s, e) => OpenPluginPage(item.Page);
                        actions.Add(open);
                    }
                    return actions;
                });
            }
            else if (item.Page != null)
                card.Click += (s, e) => OpenPluginPage(item.Page);
            else
            {
                card.Focusable = false;
                card.IsHitTestVisible = false;
                card.Cursor = Cursors.Arrow;
            }
            return card;
        }

        Button LinkedCard(string source, string title, string text)
        {
            var details = new StackPanel { Margin = new Thickness(12, 9, 12, 9) };
            AddDetail(details, source, Accent, true, 0);
            AddDetail(details, title, Ink, true, 4);
            AddDetail(details, text, Muted, false, 4);
            var card = new Button
            {
                Content = details, Template = HomeworkCardTemplate, Background = White, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 0, 7)
            };
            AutomationProperties.SetName(card, source + " " + title);
            return card;
        }

        static void ShowCardMenu(Button card, Func<IEnumerable<MenuItem>> actions)
        {
            var menu = new ContextMenu { PlacementTarget = card, Placement = PlacementMode.Bottom };
            menu.Opened += (sender, args) =>
            {
                menu.Items.Clear();
                foreach (var item in actions()) menu.Items.Add(item);
            };
            card.ContextMenu = menu;
            card.Click += (sender, args) => menu.IsOpen = true;
        }

        void OpenPluginPage(Uri page)
        {
            try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception)
            {
                MessageBox.Show(this, "无法打开插件网页。", "打开网页", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        StudyRecord FindStudy(StudyItem item)
        {
            try { return studyStore.Load(item); }
            catch (Exception) { return null; }
        }

        MenuItem ViewSolution(StudyRecord record, string unavailable)
        {
            bool ready = record != null && record.Status == "answered" && File.Exists(record.Pdf);
            var view = new MenuItem { Header = "查看解析", IsEnabled = ready, ToolTip = ready ? null : unavailable };
            ToolTipService.SetShowOnDisabled(view, true);
            if (ready) view.Click += (s, e) => OpenWorkbook(record.Pdf);
            return view;
        }

        async Task GeneratePluginStudyAsync(InstalledPlugin plugin, PluginItem item, StudyItem study, StudyRecord existing)
        {
            if (existing != null && existing.Status == "answered")
            {
                await ExportStudyAsync(study, existing);
                return;
            }
            if (!StudyConfigured)
                ShowStudySettings(null, null);
            if (!StudyConfigured || plugin.Hidden || !plugins.All.Contains(plugin))
                return;
            if (MessageBox.Show(this, "将把此项目的题目文本发送给已配置的模型服务，可能产生费用。继续生成吗？",
                "生成解析", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes ||
                !pluginStudies.Add(study.Identity))
                return;
            try
            {
                var saved = studyStore.Load(study);
                if (saved != null && saved.Status != "failed" && saved.Status != "requested")
                    return;
                var settings = studySettings;
                var source = new StudySource { Questions = item.Questions, Description = item.Details };
                var files = new List<StudyFile>();
                var record = new StudyRecord { Status = "requested", Title = study.Title, Course = study.Course, Model = settings.Model };
                studyStore.Save(study, record);
                try
                {
                    var answer = await StudySolutions.RequestAsync(settings, study, source, files);
                    record = StudySolutions.MakeRecord(study, settings.Model, source, files, answer);
                    studyStore.Save(study, record);
                    if (record.Status == "answered") await ExportStudyAsync(study, record);
                }
                catch (Exception ex)
                {
                    record.Status = "failed";
                    studyStore.Save(study, record);
                    throw new IOException(ex is IOException ? ex.Message : "模型请求未完成。");
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex is IOException ? ex.Message : "无法保存插件解析。",
                    "生成解析", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                pluginStudies.Remove(study.Identity);
                StudyViewChanged();
            }
        }
    }
}

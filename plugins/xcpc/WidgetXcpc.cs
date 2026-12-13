using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ReviewWidget
{
    sealed partial class Widget
    {
        readonly XcpcClient xcpc = new XcpcClient(DataDirectory);
        OjBrowser ojBrowser;
        readonly List<Button> xcpcActions = new List<Button>();
        DateTimeOffset nextXcpcRefresh;
        Task xcpcSync;
        List<TrainingProgress> xcpcProgress;
        int xcpcRevision;
        bool xcpcContestsExpanded;
        bool triedQojRecovery;
        Action updateOjBindingStatus;

        void AddXcpcToolbar()
        {
            ojBrowser = new OjBrowser(this, Path.Combine(DataDirectory, "OjSessions"));
            xcpc.ReadOjSession = ojBrowser.ReadAsync;
            AddXcpcButton("绑定OJ", BindJudges);
            AddXcpcButton("导入刷题计划XLSX", ImportTraining);
            AddXcpcButton("刷题模板", SaveTrainingTemplate);
            AddXcpcButton("自然语言生成日程", (sender, args) => ShowScheduleChat(true));
            AddXcpcButton("刷新", async (sender, args) => await PollXcpcAsync(true));
        }

        void AddXcpcButton(string name, RoutedEventHandler click)
        {
            var control = ButtonFor(name);
            control.Click += click;
            xcpcActions.Add(control);
            expandedOptions.Children.Add(control);
        }

        void UpdateXcpcToolbar()
        {
            foreach (var button in xcpcActions)
                button.Visibility = selectedPlugin != null && selectedPlugin.IsXcpc ? Visibility.Visible : Visibility.Collapsed;
        }

        void BindJudges(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("绑定OJ", 480);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = new ScrollViewer { Content = body, MaxHeight = SystemParameters.WorkArea.Height - 90,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            body.Children.Add(Label("绑定公开 OJ 账号", 19, Ink, true));
            var fields = new Dictionary<string, TextBox>();
            var statuses = new Dictionary<string, Tuple<TextBlock, TextBlock, Button>>();
            var feedbackLabel = Label("", 12, ErrorColor);
            foreach (var entry in new[]
            {
                Tuple.Create(XcpcClient.Codeforces, "Codeforces 用户名"),
                Tuple.Create(XcpcClient.AtCoder, "AtCoder 用户名"),
                Tuple.Create(XcpcClient.Qoj, "QOJ 用户名或主页链接"),
                Tuple.Create(XcpcClient.Luogu, "洛谷 UID 或主页链接"),
                Tuple.Create(XcpcClient.Nowcoder, "牛客 UID 或主页链接"),
                Tuple.Create(XcpcClient.Extra, "扩展 OJ HTTPS 数据源（可选）")
            })
            {
                string source = entry.Item1;
                var label = Label(entry.Item2, 13, Ink, true);
                label.Margin = new Thickness(0, 10, 0, 3);
                body.Children.Add(label);
                var field = new TextBox { Text = xcpc.Settings.Account(source) ?? "", Padding = new Thickness(5) };
                System.Windows.Automation.AutomationProperties.SetName(field, entry.Item2);
                fields.Add(source, field);
                body.Children.Add(field);
                var submissions = Label("", 12, Muted);
                var contests = Label("", 12, Muted);
                submissions.Margin = contests.Margin = new Thickness(0, 3, 0, 0);
                body.Children.Add(submissions);
                body.Children.Add(contests);
                var controls = new WrapPanel { Margin = new Thickness(-5, 5, 0, 0) };
                var records = ButtonFor("查看通过记录");
                records.Click += (s, e) => ShowOjRecords(source, dialog);
                controls.Children.Add(records);
                if (source == XcpcClient.Qoj || source == XcpcClient.Nowcoder)
                {
                    var login = ButtonFor("登录" + XcpcClient.OjName(source));
                    login.Click += async (s, e) =>
                    {
                        try
                        {
                            await ojBrowser.OpenLoginAsync(source, dialog);
                            if (!dialog.IsVisible) return;
                            if (source == XcpcClient.Qoj)
                            {
                                string account = await ojBrowser.FindQojAccountAsync();
                                if (account != null)
                                {
                                    if (xcpcSync != null) await xcpcSync;
                                    field.Text = account;
                                    if (xcpc.BindQojSession(account))
                                    {
                                        await PollXcpcAsync(true);
                                        return;
                                    }
                                }
                            }
                            feedbackLabel.Text = "请核对账号，保存后可重新同步。";
                        }
                        catch (Exception)
                        {
                            feedbackLabel.Text = "暂时无法确认站点登录状态，可填写用户名后保存。";
                        }
                    };
                    controls.Children.Insert(0, login);
                }
                body.Children.Add(controls);
                statuses.Add(source, Tuple.Create(submissions, contests, records));
            }
            AddDetail(body, "公开赛历来自各站公告。「个人提交」按已绑定账号读取。扩展地址用于其他 OJ，可留空。", Muted, false, 7);
            var sourceHelp = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            var example = ButtonFor("复制接口示例");
            var documentation = ButtonFor("查看接口说明");
            sourceHelp.Children.Add(example);
            sourceHelp.Children.Add(documentation);
            body.Children.Add(sourceHelp);
            feedbackLabel.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(feedbackLabel);
            example.Click += (s, e) =>
            {
                try
                {
                    var now = DateTimeOffset.Now;
                    Clipboard.SetText(new JavaScriptSerializer().Serialize(new
                    {
                        submissions = new[] { new { id = "p123", judge = "MyOJ", title = "树上路径",
                            acceptedAt = XcpcClient.Epoch(now.AddHours(-1)), rating = 2100, tags = new[] { "树形DP" },
                            url = "https://example.org/problems/p123" } },
                        contests = new[] { new { judge = "MyOJ", title = "周末练习赛",
                            start = XcpcClient.Epoch(now.AddDays(2)), url = "https://example.org/contests/42" } }
                    }));
                    feedbackLabel.Foreground = Accent;
                    feedbackLabel.Text = "接口示例已复制。数据接口需要返回这种 JSON。";
                }
                catch (Exception)
                {
                    feedbackLabel.Foreground = ErrorColor;
                    feedbackLabel.Text = "剪贴板暂不可用，可从接口说明复制示例。";
                }
            };
            documentation.Click += (s, e) =>
            {
                string localDoc = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "plugins", "xcpc", "README.md");
                if (File.Exists(localDoc)) OpenWorkbook(localDoc);
                else OpenPluginPage(new Uri("https://github.com/ToiletWater1234/today-schedule/blob/main/plugins/xcpc/README.md"));
            };
            var save = ButtonFor("保存并同步");
            save.HorizontalAlignment = HorizontalAlignment.Right;
            save.Click += async (s, e) =>
            {
                save.IsEnabled = false;
                feedbackLabel.Foreground = ErrorColor;
                try
                {
                    if (xcpcSync != null)
                    {
                        feedbackLabel.Text = "正在等待当前同步完成…";
                        await xcpcSync;
                    }
                    xcpc.Bind(new XcpcSettings
                    {
                        Codeforces = fields[XcpcClient.Codeforces].Text.Trim(),
                        AtCoder = fields[XcpcClient.AtCoder].Text.Trim(),
                        Qoj = fields[XcpcClient.Qoj].Text.Trim(),
                        Luogu = fields[XcpcClient.Luogu].Text.Trim(),
                        Nowcoder = fields[XcpcClient.Nowcoder].Text.Trim(),
                        ExtraFeed = fields[XcpcClient.Extra].Text.Trim()
                    });
                    foreach (var field in fields)
                        field.Value.Text = xcpc.Settings.Account(field.Key) ?? "";
                    feedbackLabel.Text = "";
                    XcpcChanged();
                    await PollXcpcAsync(true);
                }
                catch (Exception ex) { feedbackLabel.Text = ex.Message; return; }
                finally { save.IsEnabled = true; }
            };
            body.Children.Add(save);
            string lastQoj = xcpc.Settings.Qoj ?? "";
            updateOjBindingStatus = () =>
            {
                string currentQoj = xcpc.Settings.Qoj ?? "";
                var qojField = fields[XcpcClient.Qoj];
                if (qojField.Text == lastQoj && currentQoj != lastQoj)
                {
                    lastQoj = currentQoj;
                    qojField.Text = currentQoj;
                }
                lastQoj = currentQoj;
                foreach (var entry in statuses)
                    UpdateOjStatus(entry.Key, entry.Value, fields[entry.Key].Text.Trim());
            };
            foreach (var field in fields)
                field.Value.TextChanged += (s, e) => { if (updateOjBindingStatus != null) updateOjBindingStatus(); };
            try
            {
                updateOjBindingStatus();
                dialog.ShowDialog();
            }
            finally { updateOjBindingStatus = null; }
        }

        async void ImportTraining(object sender, RoutedEventArgs args)
        {
            var picker = new OpenFileDialog { Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", CheckFileExists = true };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                if (xcpcSync != null) await xcpcSync;
                xcpc.Import(picker.FileName);
                XcpcChanged();
                await PollXcpcAsync(true);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "导入刷题计划", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        void SaveTrainingTemplate(object sender, RoutedEventArgs args)
        {
            var picker = new SaveFileDialog
            {
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", FileName = "xcpc-training.xlsx", AddExtension = true
            };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                using (var resource = typeof(Widget).Assembly.GetManifestResourceStream(XcpcClient.Template))
                using (var file = File.Create(picker.FileName)) resource.CopyTo(file);
                OpenWorkbook(picker.FileName);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "保存刷题模板", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        async Task PollXcpcAsync(bool force)
        {
            if (!plugins.All.Any(plugin => plugin.IsXcpc && !plugin.Hidden) || xcpcSync != null || xcpc.Busy ||
                !force && DateTimeOffset.Now < nextXcpcRefresh) return;
            nextXcpcRefresh = DateTimeOffset.Now.AddMinutes(10);
            var sync = SyncXcpcAccountsAsync(force);
            xcpcSync = sync;
            XcpcChanged();
            try { await sync; }
            finally
            {
                xcpcSync = null;
                XcpcChanged();
            }
        }

        async Task SyncXcpcAccountsAsync(bool force)
        {
            if (string.IsNullOrEmpty(xcpc.Settings.Qoj) && xcpc.Settings.RecoverQojSession != false &&
                xcpc.LoadError == null && (force || !triedQojRecovery))
            {
                triedQojRecovery = true;
                try
                {
                    if (xcpc.BindQojSession(await ojBrowser.FindQojAccountAsync())) XcpcChanged();
                }
                catch (Exception) { }
            }
            await xcpc.RefreshAsync(StudyConfigured ? studySettings : null);
        }

        void XcpcChanged()
        {
            xcpcRevision++;
            xcpcProgress = null;
            Refresh();
            if (updateOjBindingStatus != null) updateOjBindingStatus();
        }

        IEnumerable<TrainingProgress> CachedXcpcProgress()
        {
            return xcpcProgress ?? (xcpcProgress = xcpc.Progress());
        }

        IEnumerable<PluginScheduleContribution> XcpcSchedule(DateTime date)
        {
            foreach (var result in CachedXcpcProgress().Where(row => !row.Done && row.Plan.Start <= date))
            {
                bool historical = result.Plan.End < date;
                yield return new PluginScheduleContribution
                {
                    Key = "xcpc:" + result.Plan.Id + ":" + xcpcRevision + ":" + historical,
                    Historical = historical,
                    Card = () => TrainingCard(result)
                };
            }
        }

        FrameworkElement TrainingCard(TrainingProgress result)
        {
            var plan = result.Plan;
            string summary = string.Join("\n", plan.Goals.Select((goal, i) =>
                (goal.Topic.Length == 0 ? "题数" : goal.Topic) +
                (goal.Minimum > 0 ? " · ≥" + goal.Minimum : "") +
                (goal.Judge.Length > 0 ? " · " + goal.Judge : "") + " " + result.Counts[i] + "/" + goal.Count));
            var card = LinkedCard("XCPC 刷题 · " + plan.Start.ToString("M/d") + "–" + plan.End.ToString("M/d"), plan.Name, summary);
            card.Click += (sender, args) => OpenWorkbook(plan.Workbook);
            return card;
        }

        void RenderXcpc()
        {
            var now = DateTimeOffset.Now;
            var range = xcpc.Contests.Where(contest => contest.Start >= XcpcClient.Epoch(now) &&
                contest.Start <= XcpcClient.Epoch(now.AddDays(7))).OrderBy(contest => contest.Start).ToList();
            progress.Text = "公开比赛 · 未来七天 " + range.Count + " 场";
            feedback.Text = xcpc.LoadError ?? xcpc.Error ?? "";
            feedback.Foreground = ErrorColor;
            feedback.Visibility = feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            string key = "xcpc:" + xcpcRevision + ":" + range.Count;
            if (lastPluginRender == key) return;
            lastPluginRender = key;
            taskList.Children.Clear();
            if (range.Count > 0) taskList.Children.Add(ContestCard(range[0]));
            if (range.Count > 1)
            {
                var more = new StackPanel { Margin = new Thickness(0, 7, 0, 0) };
                foreach (var contest in range.Skip(1))
                    more.Children.Add(ContestCard(contest));
                string expandLabel = "展开更多比赛（" + (range.Count - 1) + " 场）";
                const string collapseLabel = "收起更多比赛";
                var expander = new Expander
                {
                    Header = xcpcContestsExpanded ? collapseLabel : expandLabel,
                    Content = more, IsExpanded = xcpcContestsExpanded,
                    Foreground = Accent, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7)
                };
                expander.Expanded += (sender, args) =>
                {
                    xcpcContestsExpanded = true;
                    expander.Header = collapseLabel;
                };
                expander.Collapsed += (sender, args) =>
                {
                    xcpcContestsExpanded = false;
                    expander.Header = expandLabel;
                };
                taskList.Children.Add(expander);
            }
            else xcpcContestsExpanded = false;
            var plans = CachedXcpcProgress().ToList();
            if (plans.Count > 0) AddDetail(taskList, "刷题计划", Accent, true, 10);
            foreach (var result in plans)
                taskList.Children.Add(TrainingCard(result));
        }

        FrameworkElement ContestCard(OjContest contest)
        {
            var card = LinkedCard(contest.Judge, contest.Title ?? "线上比赛",
                XcpcClient.FromEpoch(contest.Start).ToLocalTime().ToString("M月d日 HH:mm", Chinese));
            var link = XcpcClient.Page(contest.Url);
            if (link != null) card.Click += (sender, args) => OpenPluginPage(link);
            return card;
        }

        void UpdateOjStatus(string source, Tuple<TextBlock, TextBlock, Button> row, string draft)
        {
            var now = DateTimeOffset.Now;
            int recent = xcpc.RecentProblems(source, now).Count();
            string submissionDetail = source == XcpcClient.Luogu ? "共 " + xcpc.LuoguTotal +
                " 道公开过题，近 7 天观察到新增 " + recent + " 道" : "近 7 天通过 " + recent + " 题";
            var examined = xcpc.ExaminedSubmissions(source);
            if (examined.HasValue) submissionDetail = "本轮读取 " + examined.Value + " 条，" + submissionDetail;
            string saved = xcpc.Settings.Account(source) ?? "";
            bool edited = !string.Equals(saved, draft, StringComparison.Ordinal);
            row.Item1.Text = "个人提交 · " + (edited ? "保存后同步" : saved.Length == 0 ? "未绑定" :
                SyncStatus(source, false, submissionDetail));
            row.Item1.Foreground = edited || xcpc.SyncError(source, false) == null ? Muted : ErrorColor;
            int count = xcpc.Contests.Count(contest => contest.Start >= XcpcClient.Epoch(now) &&
                contest.Start <= XcpcClient.Epoch(now.AddDays(7)) && (source == XcpcClient.Extra ?
                    !XcpcClient.OfficialSources.Contains(contest.Judge, StringComparer.OrdinalIgnoreCase) : contest.Judge == source));
            row.Item2.Text = source == XcpcClient.Extra && saved.Length == 0 ? "" :
                (source == XcpcClient.Extra ? "接口赛历 · " : "公开赛历 · ") + SyncStatus(source, true, "未来七天 " + count + " 场");
            row.Item2.Visibility = string.IsNullOrEmpty(row.Item2.Text) ? Visibility.Collapsed : Visibility.Visible;
            row.Item2.Foreground = xcpc.SyncError(source, true) == null ? Muted : ErrorColor;
            row.Item3.Visibility = !edited && recent > 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        void ShowOjRecords(string source, Window owner)
        {
            var dialog = DialogWindow(XcpcClient.OjName(source) + "通过记录", 490, owner);
            var cards = new StackPanel { Margin = new Thickness(15) };
            dialog.Content = new ScrollViewer { Content = cards, MaxHeight = Math.Min(540, SystemParameters.WorkArea.Height - 80),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            foreach (var problem in xcpc.RecentProblems(source, DateTimeOffset.Now).Take(20))
            {
                var card = LinkedCard(problem.Judge, string.IsNullOrWhiteSpace(problem.Title) ? problem.Id : problem.Title,
                    XcpcClient.FromEpoch(problem.AcceptedAt).ToLocalTime().ToString("M月d日 HH:mm", Chinese) +
                    (problem.ObservedSince > 0 ? " 发现过题" : " 通过") +
                    (problem.Rating.HasValue ? " · 难度 " + problem.Rating.Value : ""));
                var page = XcpcClient.Page(problem.Url);
                if (page != null) card.Click += (sender, args) => OpenPluginPage(page);
                cards.Children.Add(card);
            }
            dialog.ShowDialog();
        }

        string SyncStatus(string source, bool contests, string detail)
        {
            var last = xcpc.LastSuccessfulSync(source, contests);
            string failure = xcpc.SyncError(source, contests);
            string time = last.HasValue ? last.Value.ToLocalTime().ToString("M/d HH:mm", Chinese) : "";
            if (xcpcSync != null || xcpc.Busy) return last.HasValue ? "同步中 · 上次成功 " + time : "同步中";
            if (failure != null) return "同步失败 · " + failure + (last.HasValue ? " · 已保留 " + time + " 的数据" : "");
            return last.HasValue ? "同步成功 · " + detail + " · " + time : "尚未同步";
        }
    }
}

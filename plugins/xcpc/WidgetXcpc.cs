using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ReviewWidget
{
    sealed partial class Widget
    {
        readonly XcpcClient xcpc = new XcpcClient(DataDirectory);
        readonly List<Button> xcpcActions = new List<Button>();
        DateTimeOffset nextXcpcRefresh;
        Task xcpcSync;
        List<TrainingProgress> xcpcProgress;
        int xcpcRevision;

        void AddXcpcToolbar()
        {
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
            dialog.Content = body;
            body.Children.Add(Label("绑定公开 OJ 账号", 19, Ink, true));
            var fields = new Dictionary<string, TextBox>();
            foreach (var pair in new[]
            {
                Tuple.Create("Codeforces 用户名", xcpc.Settings.Codeforces),
                Tuple.Create("AtCoder 用户名", xcpc.Settings.AtCoder),
                Tuple.Create("扩展 OJ HTTPS 数据源（可选）", xcpc.Settings.ExtraFeed)
            })
            {
                var label = Label(pair.Item1, 13, Ink, true);
                label.Margin = new Thickness(0, 10, 0, 3);
                body.Children.Add(label);
                var field = new TextBox { Text = pair.Item2 ?? "", Padding = new Thickness(5) };
                fields.Add(pair.Item1, field);
                body.Children.Add(field);
            }
            var feedbackLabel = Label("", 12, ErrorColor);
            feedbackLabel.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(feedbackLabel);
            var save = ButtonFor("保存并同步");
            save.HorizontalAlignment = HorizontalAlignment.Right;
            save.Click += async (s, e) =>
            {
                save.IsEnabled = false;
                try
                {
                    if (xcpcSync != null)
                    {
                        feedbackLabel.Text = "正在等待当前同步完成…";
                        await xcpcSync;
                    }
                    xcpc.Bind(new XcpcSettings
                    {
                        Codeforces = fields["Codeforces 用户名"].Text.Trim(),
                        AtCoder = fields["AtCoder 用户名"].Text.Trim(),
                        ExtraFeed = fields["扩展 OJ HTTPS 数据源（可选）"].Text.Trim()
                    });
                }
                catch (Exception ex) { feedbackLabel.Text = ex.Message; return; }
                finally { save.IsEnabled = true; }
                dialog.Close();
                XcpcChanged();
                await PollXcpcAsync(true);
            };
            body.Children.Add(save);
            dialog.ShowDialog();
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
            if (!plugins.All.Any(plugin => plugin.IsXcpc && !plugin.Hidden) || xcpc.Busy ||
                !force && DateTimeOffset.Now < nextXcpcRefresh) return;
            nextXcpcRefresh = DateTimeOffset.Now.AddMinutes(10);
            var sync = xcpc.RefreshAsync(StudyConfigured ? studySettings : null);
            xcpcSync = sync;
            XcpcChanged();
            try { await sync; }
            finally
            {
                xcpcSync = null;
                XcpcChanged();
            }
        }

        void XcpcChanged()
        {
            xcpcRevision++;
            xcpcProgress = null;
            Refresh();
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
            progress.Text = xcpc.Busy ? "正在同步 OJ…" : "未来七天 · " + range.Count + " 场比赛";
            feedback.Text = xcpc.LoadError ?? xcpc.Error ?? "";
            feedback.Foreground = ErrorColor;
            feedback.Visibility = feedback.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            string key = "xcpc:" + xcpcRevision + ":" + range.Count;
            if (lastPluginRender == key) return;
            lastPluginRender = key;
            taskList.Children.Clear();
            foreach (var contest in range)
            {
                var card = LinkedCard(contest.Judge, contest.Title ?? "线上比赛",
                    XcpcClient.FromEpoch(contest.Start).ToLocalTime().ToString("M月d日 HH:mm", Chinese));
                var link = XcpcClient.Page(contest.Url);
                if (link != null) card.Click += (sender, args) => OpenPluginPage(link);
                taskList.Children.Add(card);
            }
            foreach (var result in CachedXcpcProgress())
                taskList.Children.Add(TrainingCard(result));
        }
    }
}

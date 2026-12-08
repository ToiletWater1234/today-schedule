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
        StudySolutions studyStore;
        ModelSettings studySettings;
        bool reviewingHomework;
        bool savingStudyPdf;
        bool studySettingsInvalid;
        int studyViewVersion;
        string studying;
        readonly Dictionary<string, string> studyMessages = new Dictionary<string, string>();
        readonly Dictionary<string, DateTimeOffset> nextStudyProbe = new Dictionary<string, DateTimeOffset>();
        readonly Dictionary<string, StudySource> openedQuestions = new Dictionary<string, StudySource>();
        readonly Dictionary<string, List<StudyFile>> manualFiles = new Dictionary<string, List<StudyFile>>();
        readonly Queue<string> manualStudyQueue = new Queue<string>();
        readonly HashSet<string> manualAwaitingInput = new HashSet<string>();

        bool StudyConfigured { get { return studySettings != null && studySettings.HasConnection; } }
        bool StudyEnabled { get { return StudyConfigured && studySettings.Enabled; } }

        void InitializeStudy()
        {
            studyStore = new StudySolutions(DataDirectory);
            try
            {
                studySettings = studyStore.ReadSettings();
                if (studySettings == null)
                    throw new InvalidDataException();
                if (studySettings.Enabled || !string.IsNullOrEmpty(studySettings.EncryptedKey))
                {
                    studySettings.Address();
                    studySettings.Key();
                }
            }
            catch (Exception)
            {
                studySettingsInvalid = true;
                studySettings = ModelSettings.Preset(null);
            }
            homework.QuestionsOpened += (item, source) =>
            {
                var now = DateTimeOffset.Now;
                bool manual = manualAwaitingInput.Contains(item.Identity) && StudySolutions.CanGenerateManually(item, now);
                if (!StudyConfigured || (!manual && (!StudyEnabled || !StudySolutions.IsDue(item, now))) ||
                    !source.HasInput || source.Incomplete)
                    return;
                openedQuestions[item.Identity] = source;
                nextStudyProbe.Remove(item.Identity);
                if (manual)
                    QueueManualStudy(item);
                else
                    RunStudyQueue();
            };
        }

        void ShowStudySettings(object sender, RoutedEventArgs args)
        {
            var dialog = DialogWindow("作业解析设置", 525);
            var body = new StackPanel { Margin = new Thickness(19) };
            dialog.Content = body;
            body.Children.Add(Label("作业解析设置", 20, Ink, true));
            AddDetail(body, "可在作业卡片上手动生成解析，或在剩余 24 小时以内自动生成。题目和附件会发送给所选服务商，可能产生费用。", Muted, false, 8);
            AddDetail(body, "服务商", Muted, true, 12);
            var provider = new ComboBox
            {
                ItemsSource = ModelSettings.Providers, SelectedItem = studySettings.Provider,
                Margin = new Thickness(0, 3, 0, 0)
            };
            if (provider.SelectedIndex < 0) provider.SelectedIndex = 0;
            body.Children.Add(provider);
            var advanced = new StackPanel();
            AddDetail(advanced, "接口地址（兼容 Chat Completions 或 Responses）", Muted, true, 10);
            var endpoint = new TextBox { Text = studySettings.Endpoint, Padding = new Thickness(4), Margin = new Thickness(0, 3, 0, 0) };
            advanced.Children.Add(endpoint);
            AddDetail(advanced, "模型名称", Muted, true, 8);
            var model = new TextBox { Text = studySettings.Model, Padding = new Thickness(4), Margin = new Thickness(0, 3, 0, 0) };
            advanced.Children.Add(model);
            advanced.Visibility = (string)provider.SelectedItem == ModelSettings.Providers[3] ? Visibility.Visible : Visibility.Collapsed;
            body.Children.Add(advanced);
            AddDetail(body, "API 密钥", Muted, true, 11);
            var key = new PasswordBox { Padding = new Thickness(4), Margin = new Thickness(0, 3, 0, 0) };
            body.Children.Add(key);
            var keyHint = Label("", 12, Muted);
            keyHint.Margin = new Thickness(0, 4, 0, 0);
            body.Children.Add(keyHint);
            Action showKeyHint = () =>
            {
                keyHint.Text = (string)provider.SelectedItem == studySettings.Provider && !string.IsNullOrEmpty(studySettings.EncryptedKey)
                    ? "已保存密钥。留空继续使用，输入新密钥可替换。" : "粘贴所选服务商的密钥。";
            };
            showKeyHint();
            provider.SelectionChanged += (s, e) =>
            {
                string selected = (string)provider.SelectedItem;
                var preset = selected == studySettings.Provider ? studySettings : ModelSettings.Preset(selected);
                endpoint.Text = preset.Endpoint;
                model.Text = preset.Model;
                advanced.Visibility = selected == ModelSettings.Providers[3] ? Visibility.Visible : Visibility.Collapsed;
                key.Clear();
                showKeyHint();
            };
            var enabled = new CheckBox
            {
                Content = "自动生成解析", IsChecked = studySettings.Enabled || !StudyConfigured,
                Margin = new Thickness(0, 12, 0, 0), Foreground = Ink
            };
            body.Children.Add(enabled);
            var error = Label(studySettingsInvalid ? "先前的设置无法读取，可重新保存。" : "", 12, ErrorColor);
            body.Children.Add(error);
            var actions = new DockPanel { Margin = new Thickness(0, 12, 0, 0), LastChildFill = false };
            var folder = ButtonFor("打开解析文件夹");
            folder.Click += (s, e) =>
            {
                try { Directory.CreateDirectory(studyStore.OutputFolder); OpenWorkbook(studyStore.OutputFolder); }
                catch (Exception) { error.Text = "无法打开解析文件夹。"; }
            };
            DockPanel.SetDock(folder, Dock.Left);
            actions.Children.Add(folder);
            var test = ButtonFor("测试连接");
            test.Visibility = (string)provider.SelectedItem == "DeepSeek" ? Visibility.Visible : Visibility.Collapsed;
            provider.SelectionChanged += (s, e) =>
                test.Visibility = (string)provider.SelectedItem == "DeepSeek" ? Visibility.Visible : Visibility.Collapsed;
            DockPanel.SetDock(test, Dock.Left);
            actions.Children.Add(test);
            var cancel = ButtonFor("取消");
            cancel.IsCancel = true;
            DockPanel.SetDock(cancel, Dock.Right);
            actions.Children.Add(cancel);
            var save = ButtonFor("保存");
            save.IsDefault = true;
            DockPanel.SetDock(save, Dock.Right);
            actions.Children.Add(save);
            body.Children.Add(actions);
            Func<ModelSettings> readSettings = () =>
            {
                string chosen = (string)provider.SelectedItem;
                var settings = ModelSettings.Preset(chosen);
                settings.Enabled = enabled.IsChecked == true;
                if (chosen == ModelSettings.Providers[3])
                {
                    settings.Endpoint = endpoint.Text.Trim().TrimEnd('/');
                    settings.Model = model.Text.Trim();
                    if (settings.Endpoint.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
                        settings.Endpoint += "/chat/completions";
                }
                string entered = key.Password.Trim();
                if (entered.Length > 0)
                    settings.SetKey(entered);
                else if (chosen == studySettings.Provider && settings.Endpoint == studySettings.Endpoint)
                    settings.EncryptedKey = studySettings.EncryptedKey;
                return settings;
            };
            test.Click += async (s, e) =>
            {
                test.IsEnabled = save.IsEnabled = provider.IsEnabled = key.IsEnabled = false;
                error.Foreground = Muted;
                error.Text = "正在检查 DeepSeek 账号认证…";
                try
                {
                    await StudySolutions.CheckConnectionAsync(readSettings());
                    error.Foreground = Accent;
                    error.Text = "DeepSeek 认证通过。";
                }
                catch (Exception ex)
                {
                    error.Foreground = ErrorColor;
                    error.Text = StudySolutions.DescribeRequestFailure(ex);
                }
                finally { test.IsEnabled = save.IsEnabled = provider.IsEnabled = key.IsEnabled = true; }
            };
            save.Click += async (s, e) =>
            {
                error.Foreground = ErrorColor;
                try
                {
                    var settings = readSettings();
                    if (settings.Enabled || !string.IsNullOrEmpty(settings.EncryptedKey))
                    {
                        var address = settings.Address();
                        if (string.IsNullOrWhiteSpace(settings.Model) || (!address.IsLoopback && settings.Key().Length == 0))
                            throw new InvalidOperationException("请选择模型并填入该服务商的 API 密钥。");
                    }
                    studyStore.SaveSettings(settings);
                    studySettings = settings;
                    studySettingsInvalid = false;
                }
                catch (InvalidOperationException ex) { error.Text = ex.Message; return; }
                catch (Exception) { error.Text = "保存设置失败，请检查本地存储。"; return; }
                dialog.Close();
                nextStudyProbe.Clear();
                StudyViewChanged();
                if (StudyEnabled)
                    await RefreshHomeworkAsync();
            };
            dialog.ShowDialog();
        }

        void StudyViewChanged()
        {
            studyViewVersion++;
            Refresh();
        }

        async void RunStudyQueue()
        {
            if (reviewingHomework || !StudyConfigured)
                return;
            reviewingHomework = true;
            var attemptedAutomatic = new HashSet<string>();
            try
            {
                while (StudyConfigured)
                {
                    var now = DateTimeOffset.Now;
                    bool manual = manualStudyQueue.Count > 0;
                    HomeworkItem item;
                    if (manual)
                    {
                        string id = manualStudyQueue.Dequeue();
                        item = pendingHomework.FirstOrDefault(value =>
                            value.Identity == id && StudySolutions.CanGenerateManually(value, now));
                        if (item == null)
                            continue;
                    }
                    else
                    {
                        item = StudyEnabled && !plugins.Homework.Hidden ? pendingHomework.FirstOrDefault(value =>
                            !attemptedAutomatic.Contains(value.Identity) && StudySolutions.IsDue(value, now)) : null;
                    }
                    if (item == null)
                        break;
                    attemptedAutomatic.Add(item.Identity);
                    try { await PrepareStudyAsync(studySettings, item, manual); }
                    catch (Exception) { studyMessages[item.Identity] = "无法写入解析记录，请检查本地目录。"; }
                    finally { studying = null; }
                }
            }
            finally
            {
                reviewingHomework = false;
                studying = null;
                StudyViewChanged();
            }
        }

        void QueueManualStudy(HomeworkItem item)
        {
            if (!StudyConfigured)
            {
                ShowStudySettings(null, null);
                if (!StudyConfigured)
                    return;
            }
            if (!StudySolutions.CanGenerateManually(item, DateTimeOffset.Now) ||
                studying == item.Identity || manualStudyQueue.Contains(item.Identity))
                return;
            manualStudyQueue.Enqueue(item.Identity);
            StudyViewChanged();
            RunStudyQueue();
        }

        async Task PrepareStudyAsync(ModelSettings settings, HomeworkItem item, bool manualRequest)
        {
            string id = item.Identity;
            var record = studyStore.Load(item);
            if (record != null)
            {
                manualAwaitingInput.Remove(id);
                if (record.Status == "answered" && record.Problem == null && !File.Exists(record.Pdf))
                    await ExportStudyAsync(item, record);
                return;
            }
            DateTimeOffset next;
            if (!manualRequest && nextStudyProbe.TryGetValue(id, out next) && next > DateTimeOffset.Now)
                return;
            if (manualRequest)
                manualAwaitingInput.Add(id);
            nextStudyProbe[id] = DateTimeOffset.Now.AddMinutes(5);
            studying = id;
            studyMessages.Remove(id);
            StudyViewChanged();

            StudySource source;
            var files = new List<StudyFile>();
            List<StudyFile> manual;
            bool hasManual = manualFiles.TryGetValue(id, out manual);
            try
            {
                if (!openedQuestions.TryGetValue(id, out source))
                    source = item.Page == null ? new StudySource() : await homework.ReadQuestionsAsync(item);
            }
            catch (Exception)
            {
                source = new StudySource();
            }
            try
            {
                if (hasManual)
                    files.AddRange(manual);
                if ((source.Blocked || source.Incomplete) && !hasManual && source.HasInput)
                {
                    studyMessages[id] = "页面题目未能读全，请添加完整的题目截图或附件。";
                    return;
                }
                if (source.NonQuestion && !hasManual && !source.HasInput)
                {
                    studyStore.Save(item, new StudyRecord { Status = "skipped", Title = item.Title, Course = item.Course });
                    manualAwaitingInput.Remove(id);
                    return;
                }
                if (!source.HasInput && !hasManual)
                {
                    studyMessages[id] = "请打开学习通的题目页，或添加题目附件。";
                    return;
                }
                foreach (var attachment in hasManual ? new StudyAttachment[0] : source.Attachments ?? new StudyAttachment[0])
                {
                    int available = StudySolutions.AttachmentLimit - files.Sum(file => file.Data.Length);
                    if (available <= 0) throw new IOException("作业附件总大小超过 24 MB。");
                    files.Add(await homework.ReadAttachmentAsync(attachment, source.SourcePage, available));
                }
                StudySolutions.ValidateFiles(settings, files);
            }
            catch (Exception ex)
            {
                studyMessages[id] = ex is IOException || ex is InvalidOperationException ? ex.Message : "附件暂时无法读取，可添加本地题目文件。";
                return;
            }
            var now = DateTimeOffset.Now;
            bool eligible = manualRequest ? StudySolutions.CanGenerateManually(item, now) :
                StudyEnabled && !plugins.Homework.Hidden && StudySolutions.IsDue(item, now);
            if (!ReferenceEquals(studySettings, settings) || !eligible ||
                !pendingHomework.Any(value => value.Identity == id))
                return;

            record = new StudyRecord
            {
                Status = "requested", Title = item.Title, Course = item.Course, Model = settings.Model
            };
            studyStore.Save(item, record);
            manualAwaitingInput.Remove(id);
            try
            {
                string text = await StudySolutions.RequestAsync(settings, item, source, files);
                record = StudySolutions.MakeRecord(item, settings.Model, source, files, text);
                studyStore.Save(item, record);
            }
            catch (Exception ex)
            {
                record.Status = "failed";
                record.Problem = StudySolutions.DescribeRequestFailure(ex);
                studyStore.Save(item, record);
                return;
            }
            manualFiles.Remove(id);
            openedQuestions.Remove(id);
            if (record.Status == "answered")
                await ExportStudyAsync(item, record);
        }

        async Task ExportStudyAsync(StudyItem item, StudyRecord record)
        {
            if (savingStudyPdf || string.IsNullOrWhiteSpace(record.Text))
                return;
            savingStudyPdf = true;
            try
            {
                if (string.IsNullOrEmpty(record.Pdf))
                    record.Pdf = studyStore.PdfPath(item);
                string temp = record.Pdf + ".tmp.pdf";
                await homework.PrintSolutionAsync(StudySolutions.RenderHtml(record), temp);
                if (File.Exists(record.Pdf)) File.Replace(temp, record.Pdf, null);
                else File.Move(temp, record.Pdf);
                record.Problem = null;
                studyStore.Save(item, record);
            }
            catch (Exception)
            {
                record.Problem = "答案已保存，PDF 导出失败，可重新导出。";
                studyStore.Save(item, record);
            }
            finally
            {
                savingStudyPdf = false;
                StudyViewChanged();
            }
        }

        FrameworkElement AddStudyActions(HomeworkItem item, FrameworkElement card)
        {
            StudyRecord record;
            try { record = studyStore.Load(item); }
            catch (Exception) { return card; }
            var now = DateTimeOffset.Now;
            bool due = StudyEnabled && StudySolutions.IsDue(item, now);
            bool manual = StudySolutions.CanGenerateManually(item, now);
            bool busy = studying == item.Identity || manualStudyQueue.Contains(item.Identity);
            if (record == null && !manual && !busy)
                return card;
            var wrapper = new StackPanel();
            wrapper.Children.Add(card);
            var row = new DockPanel { Margin = new Thickness(6, -1, 6, 9), LastChildFill = true };
            wrapper.Children.Add(row);
            if (record != null && record.Status == "answered")
            {
                var result = ButtonFor(File.Exists(record.Pdf) ? "查看解析 PDF" : "导出解析 PDF");
                result.Click += async (sender, args) =>
                {
                    if (!File.Exists(record.Pdf)) await ExportStudyAsync(item, record);
                    if (File.Exists(record.Pdf)) OpenWorkbook(record.Pdf);
                };
                DockPanel.SetDock(result, Dock.Right);
                row.Children.Add(result);
            }
            else if (manual && record == null && !busy)
            {
                var generate = ButtonFor("手动生成解析");
                generate.Click += (sender, args) => QueueManualStudy(item);
                DockPanel.SetDock(generate, Dock.Right);
                row.Children.Add(generate);
                if (StudyConfigured && (due || studyMessages.ContainsKey(item.Identity) || item.Page == null))
                {
                    var attach = ButtonFor("添加题目附件");
                    attach.Click += (sender, args) => PickStudyFiles(item);
                    DockPanel.SetDock(attach, Dock.Right);
                    row.Children.Add(attach);
                }
            }
            else if (manual && record != null && (record.Status == "failed" || record.Status == "requested") && !busy)
            {
                var retry = ButtonFor("重试解析");
                retry.Click += async (sender, args) =>
                {
                    var settings = studySettings;
                    if (settings != null && StudySolutions.CanCheckConnection(settings))
                    {
                        retry.IsEnabled = false;
                        try { await StudySolutions.CheckConnectionAsync(settings); }
                        catch (Exception ex)
                        {
                            if (ReferenceEquals(settings, studySettings) && ReferenceEquals(record, studyStore.Load(item)))
                            {
                                record.Status = "failed";
                                record.Problem = StudySolutions.DescribeRequestFailure(ex);
                                studyStore.Save(item, record);
                                StudyViewChanged();
                            }
                            return;
                        }
                        finally { retry.IsEnabled = true; }
                        if (!ReferenceEquals(settings, studySettings) || !ReferenceEquals(record, studyStore.Load(item)))
                            return;
                    }
                    if (MessageBox.Show(this, "重新请求模型可能再次计费。现在重试吗？", "作业解析",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                        return;
                    studyStore.Save(item, null);
                    nextStudyProbe.Remove(item.Identity);
                    QueueManualStudy(item);
                };
                DockPanel.SetDock(retry, Dock.Right);
                row.Children.Add(retry);
            }
            string status;
            if (studying == item.Identity) status = "正在准备解析…";
            else if (manualStudyQueue.Contains(item.Identity)) status = "已加入解析队列";
            else if (record != null && record.Status == "skipped") status = "非题目类作业";
            else if (record != null && record.Status == "requested") status = "上次请求未完成";
            else if (record != null) status = record.Problem ?? "";
            else if (!studyMessages.TryGetValue(item.Identity, out status)) status = due ? "等待生成解析" : "";
            var label = Label(status, 11, record != null && record.Problem != null ? ErrorColor : Muted);
            label.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(label);
            return wrapper;
        }

        void PickStudyFiles(HomeworkItem item)
        {
            var dialog = new OpenFileDialog
            {
                Title = "添加题目截图或附件", Multiselect = true, CheckFileExists = true,
                Filter = "常见题目文件|*.pdf;*.doc;*.docx;*.ppt;*.pptx;*.xls;*.xlsx;*.png;*.jpg;*.jpeg;*.gif;*.webp;*.txt;*.md;*.csv;*.tsv"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                if (dialog.FileNames.Sum(path => new FileInfo(path).Length) > StudySolutions.AttachmentLimit)
                    throw new IOException("作业附件总大小超过 24 MB。");
                var files = dialog.FileNames.Select(path => new StudyFile(Path.GetFileName(path), "", File.ReadAllBytes(path))).ToList();
                StudySolutions.ValidateFiles(studySettings, files);
                manualFiles[item.Identity] = files;
                nextStudyProbe.Remove(item.Identity);
                if (manualAwaitingInput.Contains(item.Identity) || !StudyEnabled)
                    QueueManualStudy(item);
                else
                    RunStudyQueue();
            }
            catch (Exception ex)
            {
                studyMessages[item.Identity] = ex is IOException || ex is InvalidOperationException ? ex.Message : "无法读取所选附件。";
                StudyViewChanged();
            }
        }
    }
}

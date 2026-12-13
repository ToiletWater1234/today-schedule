using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ReviewWidget
{
    sealed class HomeworkItem : StudyItem
    {
        public string Status { get; set; }
        public string Remaining { get; set; }
        public string Link { get; set; }
        public DateTimeOffset? EndsAt { get; private set; }
        public Uri Page { get; private set; }
        double deadlineResolution;
        public override string Identity
        {
            get
            {
                if (Page == null) return Course + "\n" + Title;
                var values = System.Web.HttpUtility.ParseQueryString(Page.Query);
                string id = values["workId"] ?? values["taskrefId"] ?? values["homeworkId"] ?? values["id"];
                if (string.IsNullOrEmpty(id)) return Course + "\n" + Title + "\n" + Page.AbsolutePath;
                return id + "\n" + (values["courseId"] ?? Course) + "\n" + (values["clazzId"] ?? values["classId"] ?? "");
            }
        }

        static readonly Regex Countdown = new Regex(@"(\d+)\s*(天|小时|分钟|秒)", RegexOptions.CultureInvariant);
        static readonly HashSet<string> Pending = new HashSet<string>(StringComparer.Ordinal)
        {
            "未提交", "未交", "待提交", "未完成", "待完成", "未作答", "待作答", "作答中",
            "待重做", "打回重做", "被打回", "待订正"
        };

        public static List<HomeworkItem> Read(string json, DateTimeOffset observed)
        {
            var snapshot = new JavaScriptSerializer().Deserialize<HomeworkSnapshot>(json);
            if (snapshot != null && snapshot.RequiresLogin)
                return null;
            if (snapshot == null || !snapshot.Valid || snapshot.Rows == null)
                throw new InvalidDataException("学习通作业列表格式有变化，暂时无法读取。");
            return snapshot.Rows.Where(item => !string.IsNullOrWhiteSpace(item.Title) &&
                Pending.Contains((item.Status ?? "").Trim()))
                .Select(item =>
                {
                    item.Resolve(observed);
                    return item;
                })
                .OrderBy(item => item.EndsAt ?? DateTimeOffset.MaxValue)
                .ThenBy(item => item.Title, StringComparer.CurrentCulture)
                .ToList();
        }

        void Resolve(DateTimeOffset observed)
        {
            Uri link;
            if (!string.IsNullOrWhiteSpace(Link) && Uri.TryCreate(HomeworkClient.ListPage, Link.Trim(), out link) &&
                HomeworkClient.IsChaoxingPage(link))
                Page = link;
            double seconds = 0;
            deadlineResolution = 86400;
            var matches = Countdown.Matches(Remaining ?? "");
            foreach (Match part in matches)
            {
                int count;
                if (!int.TryParse(part.Groups[1].Value, out count))
                    return;
                switch (part.Groups[2].Value)
                {
                    case "天": seconds += count * 86400d; break;
                    case "小时": seconds += count * 3600d; deadlineResolution = Math.Min(deadlineResolution, 3600); break;
                    case "分钟": seconds += count * 60d; deadlineResolution = Math.Min(deadlineResolution, 60); break;
                    case "秒": seconds += count; deadlineResolution = 1; break;
                }
            }
            if (matches.Count > 0 && seconds < 31622400d)
                EndsAt = observed.AddSeconds(seconds);
        }

        internal void RetainDeadline(HomeworkItem previous)
        {
            if (!previous.EndsAt.HasValue)
                return;
            if (EndsAt.HasValue)
            {
                var difference = previous.EndsAt.Value - EndsAt.Value;
                if (difference.TotalSeconds >= -10 && difference.TotalSeconds < deadlineResolution + 10)
                    EndsAt = previous.EndsAt;
            }
            else if ((Remaining ?? "").Contains("截止") || (Remaining ?? "").Contains("超时"))
                EndsAt = previous.EndsAt;
        }

        public string FormatCountdown(DateTimeOffset now)
        {
            if (!EndsAt.HasValue)
                return "未显示截止时间";
            var left = EndsAt.Value - now;
            if (left.TotalSeconds <= 0)
                return "已到截止时间";
            if (left.Days > 0)
                return "剩 " + left.Days + " 天 " + left.Hours + " 小时";
            if (left.Hours > 0)
                return "剩 " + left.Hours + " 小时";
            return left.Minutes > 0 ? "剩 " + left.Minutes + " 分钟" : "不足 1 分钟";
        }
    }

    sealed class HomeworkSnapshot
    {
        public bool Valid { get; set; }
        public bool RequiresLogin { get; set; }
        public List<HomeworkItem> Rows { get; set; }
    }

    sealed class HomeworkClient : IDisposable
    {
        public static readonly Uri ListPage = new Uri("https://mooc1-api.chaoxing.com/work/stu-work");
        readonly Window owner;
        CoreWebView2Environment environment;
        Task<CoreWebView2Environment> initializing;
        CoreWebView2Controller controller;
        CoreWebView2Controller detailController;
        CoreWebView2Controller pdfController;
        Window browserWindow;
        bool disposed;
        public event Action<HomeworkItem, StudySource> QuestionsOpened;

        public HomeworkClient(Window owner)
        {
            this.owner = owner;
        }

        static string ReadScript(string name)
        {
            using (var stream = typeof(HomeworkClient).Assembly.GetManifestResourceStream("ReviewWidget." + name))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }

        async Task<CoreWebView2Environment> EnvironmentAsync()
        {
            if (environment != null)
                return environment;
            if (initializing == null)
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "TodaySchedule", "Chaoxing");
                initializing = CoreWebView2Environment.CreateAsync(null, dir);
            }
            try { return environment = await initializing; }
            finally { initializing = null; }
        }

        public async Task<List<HomeworkItem>> ReadAsync()
        {
            if (controller == null)
            {
                var env = await EnvironmentAsync();
                controller = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).EnsureHandle());
                controller.IsVisible = false;
                Configure(controller.CoreWebView2, false);
            }

            return await ReadListPageAsync(controller.CoreWebView2);
        }

        static async Task<List<HomeworkItem>> ReadListPageAsync(CoreWebView2 web)
        {
            var result = await NavigateAsync(web, () => web.Navigate(ListPage.AbsoluteUri));
            Uri address;
            if (!Uri.TryCreate(web.Source, UriKind.Absolute, out address))
                throw new IOException("暂时无法打开学习通作业页。");
            if (IsLoginPage(address))
                return null;
            if (!result.IsSuccess || !SameListPage(address))
                throw new IOException("暂时无法打开学习通作业页，可点击刷新重试。");
            var observed = DateTimeOffset.Now;
            return HomeworkItem.Read(await web.ExecuteScriptAsync(ReadScript("ReadHomework.js")), observed);
        }

        static bool IsLoginPage(Uri address)
        {
            return IsChaoxingPage(address) && (address.Host == "passport2.chaoxing.com" ||
                address.Host == "passport.chaoxing.com" || address.Host == "passport2-api.chaoxing.com" ||
                address.AbsolutePath.IndexOf("/login", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static async Task<CoreWebView2NavigationCompletedEventArgs> NavigateAsync(CoreWebView2 web, Action navigate, int timeoutSeconds = 25)
        {
            var pageLoaded = new TaskCompletionSource<CoreWebView2NavigationCompletedEventArgs>();
            EventHandler<CoreWebView2NavigationCompletedEventArgs> completed =
                (sender, args) => pageLoaded.TrySetResult(args);
            web.NavigationCompleted += completed;
            try
            {
                navigate();
                if (await Task.WhenAny(pageLoaded.Task, Task.Delay(TimeSpan.FromSeconds(timeoutSeconds))) != pageLoaded.Task)
                {
                    web.Stop();
                    throw new IOException("学习通连接超时，可点击刷新重试。");
                }
                return await pageLoaded.Task;
            }
            finally { web.NavigationCompleted -= completed; }
        }

        async Task<CoreWebView2Controller> HiddenControllerAsync()
        {
            var env = await EnvironmentAsync();
            if (disposed)
                throw new ObjectDisposedException("HomeworkClient");
            var hidden = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).EnsureHandle());
            if (disposed)
            {
                hidden.Close();
                throw new ObjectDisposedException("HomeworkClient");
            }
            hidden.IsVisible = false;
            return hidden;
        }

        static bool IsAnswerPage(Uri page)
        {
            return IsChaoxingPage(page) &&
                Regex.IsMatch(page.AbsolutePath, @"/work/(?:phone/dohomework|dowork|dohomeworknew)/?$", RegexOptions.IgnoreCase);
        }

        public async Task<Uri> ResolveSubmissionPageAsync(Uri entry)
        {
            if (!IsChaoxingPage(entry) ||
                !Regex.IsMatch(entry.AbsolutePath, @"/(?:android/mtaskmsgspecial|work/phone/task-work)/?$", RegexOptions.IgnoreCase))
                return entry;
            CoreWebView2Controller preview = null;
            try
            {
                preview = await HiddenControllerAsync();
                var web = preview.CoreWebView2;
                Configure(web, false);
                if (!(await NavigateAsync(web, () => web.Navigate(entry.AbsoluteUri), 8)).IsSuccess)
                    return entry;
                var page = await ExtractQuestionsAsync(web);
                Uri resume;
                return Uri.TryCreate(page.ResumePage, UriKind.Absolute, out resume) && IsAnswerPage(resume) ? resume : entry;
            }
            catch (Exception) { return entry; }
            finally { if (preview != null) preview.Close(); }
        }

        public async Task<StudySource> ReadQuestionsAsync(HomeworkItem item)
        {
            if (detailController == null)
            {
                detailController = await HiddenControllerAsync();
                Configure(detailController.CoreWebView2, false);
            }
            var web = detailController.CoreWebView2;
            if (!(await NavigateAsync(web, () => web.Navigate(item.Page.AbsoluteUri))).IsSuccess)
                throw new IOException("暂时无法读取学习通作业内容。");
            var source = await ExtractQuestionsAsync(web);
            Uri next;
            if ((source.Questions == null || source.Questions.Length == 0) && !source.Blocked &&
                Uri.TryCreate(source.Next, UriKind.Absolute, out next) && IsChaoxingPage(next) &&
                (await NavigateAsync(web, () => web.Navigate(next.AbsoluteUri))).IsSuccess)
            {
                var detail = await ExtractQuestionsAsync(web);
                detail.QuestionTotal = Math.Max(detail.QuestionTotal, source.QuestionTotal);
                detail.Attachments = JoinAttachments(source.Attachments, detail.Attachments);
                detail.Description = string.Join("\n\n", new[] { source.Description, detail.Description }
                    .Where(value => !string.IsNullOrEmpty(value)).Distinct());
                source = detail;
            }
            Uri pageAddress;
            if (source.Incomplete && source.QuestionPage > 0 && source.QuestionTotal <= 120 &&
                Uri.TryCreate(source.PageAddress, UriKind.Absolute, out pageAddress) && IsChaoxingPage(pageAddress))
                await ReadQuestionPagesAsync(web, source, pageAddress);
            return source;
        }

        static StudyAttachment[] JoinAttachments(StudyAttachment[] first, StudyAttachment[] second)
        {
            return (first ?? new StudyAttachment[0]).Concat(second ?? new StudyAttachment[0])
                .GroupBy(file => file.Url).Select(group => group.FirstOrDefault(file => file.Reference != null) ?? group.First())
                .ToArray();
        }

        static async Task ReadQuestionPagesAsync(CoreWebView2 web, StudySource source, Uri address)
        {
            int count = source.QuestionTotal;
            int initial = source.QuestionPage;
            var questions = new List<string>();
            for (int page = 1; page <= count; page++)
            {
                if (page == initial)
                {
                    questions.AddRange(source.Questions ?? new string[0]);
                    continue;
                }
                var query = System.Web.HttpUtility.ParseQueryString(address.Query);
                query["index"] = (page - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var target = new UriBuilder(address) { Query = query.ToString() }.Uri;
                if (!(await NavigateAsync(web, () => web.Navigate(target.AbsoluteUri))).IsSuccess)
                    return;
                var part = await ExtractQuestionsAsync(web);
                if (part.QuestionPage != page || part.QuestionTotal != count || part.Questions == null || part.Questions.Length == 0)
                    return;
                source.Blocked |= part.Blocked;
                source.Attachments = JoinAttachments(source.Attachments, part.Attachments);
                questions.AddRange(part.Questions);
            }
            source.Questions = questions.ToArray();
        }

        static async Task<StudySource> ExtractQuestionsAsync(CoreWebView2 web)
        {
            Uri current;
            if (!Uri.TryCreate(web.Source, UriKind.Absolute, out current) || !IsChaoxingPage(current) ||
                !current.AbsolutePath.Contains("/work/"))
                return new StudySource();
            var json = await web.ExecuteScriptAsync(ReadScript("ReadQuestions.js"));
            var source = new JavaScriptSerializer().Deserialize<StudySource>(json) ?? new StudySource();
            source.SourcePage = current;
            return source;
        }

        public async Task<StudyFile> ReadAttachmentAsync(StudyAttachment attachment, Uri referer, int byteLimit)
        {
            Uri address;
            if (!Uri.TryCreate(attachment.Url, UriKind.Absolute, out address) || !IsChaoxingPage(address))
                throw new IOException("附件链接不在学习通可访问范围内。");
            var web = (detailController ?? controller).CoreWebView2;
            bool resolving = attachment.Catalog;
            bool catalogDownload = false;
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            using (var client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                for (int redirect = 0; redirect < 5; redirect++)
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get, address))
                    {
                        request.Headers.Referrer = referer == null ? null : new Uri(referer.GetLeftPart(UriPartial.Authority));
                        if (IsChaoxingPage(address))
                        {
                            var cookies = await web.CookieManager.GetCookiesAsync(address.AbsoluteUri);
                            if (cookies.Count > 0)
                                request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", cookies.Select(cookie => cookie.Name + "=" + cookie.Value)));
                        }
                        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead))
                        {
                            int status = (int)response.StatusCode;
                            if (status >= 300 && status < 400 && response.Headers.Location != null)
                            {
                                address = new Uri(address, response.Headers.Location);
                                if (!IsChaoxingPage(address) && !(catalogDownload && IsAttachmentCdn(address)))
                                    throw new IOException("学习通附件需要从站外页面下载。");
                                continue;
                            }
                            if (!response.IsSuccessStatusCode)
                                throw new IOException("学习通附件读取失败（HTTP " + status + "）。");
                            var type = response.Content.Headers.ContentType;
                            if (type != null && type.MediaType.IndexOf("html", StringComparison.OrdinalIgnoreCase) >= 0)
                                throw new IOException("附件链接打开的是预览页，请直接添加附件文件。");
                            var disposition = response.Content.Headers.ContentDisposition;
                            string name = disposition == null ? null : disposition.FileNameStar ?? disposition.FileName;
                            if (string.IsNullOrWhiteSpace(name))
                                name = Path.HasExtension(attachment.Name) ? attachment.Name :
                                    Uri.UnescapeDataString(Path.GetFileName(address.AbsolutePath));
                            using (var stream = await response.Content.ReadAsStreamAsync())
                            using (var buffer = new MemoryStream())
                            using (var deadline = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(30)))
                            {
                                var bytes = new byte[8192];
                                int limit = resolving ? 128 * 1024 : byteLimit;
                                int count;
                                while ((count = await stream.ReadAsync(bytes, 0, bytes.Length, deadline.Token)) != 0)
                                {
                                    if (buffer.Length + count > limit)
                                        throw new IOException("作业附件总大小超过 24 MB。");
                                    buffer.Write(bytes, 0, count);
                                }
                                if (resolving)
                                {
                                    var info = new JavaScriptSerializer().Deserialize<AttachmentCatalog>(Encoding.UTF8.GetString(buffer.ToArray()));
                                    Uri download;
                                    if (info == null || !Uri.TryCreate(info.download, UriKind.Absolute, out download))
                                        throw new IOException("学习通没有提供此附件的下载地址。");
                                    if (download.Scheme == "http")
                                        download = new UriBuilder(download) { Scheme = "https", Port = -1 }.Uri;
                                    if (!IsChaoxingPage(download) && !IsAttachmentCdn(download))
                                        throw new IOException("附件需从学习通以外的页面下载。");
                                    address = download;
                                    resolving = false;
                                    catalogDownload = true;
                                    continue;
                                }
                                return new StudyFile(Path.GetFileName((name ?? "附件").Trim('"')), type == null ? "" : type.MediaType,
                                    buffer.ToArray(), attachment.Reference);
                            }
                        }
                    }
                }
            }
            throw new IOException("学习通附件跳转次数过多。");
        }

        sealed class AttachmentCatalog { public string download { get; set; } }

        static bool IsAttachmentCdn(Uri url)
        {
            return url.Scheme == "https" && url.IsDefaultPort && url.UserInfo.Length == 0 && url.Host == "d0.cldisk.com";
        }

        public async Task PrintSolutionAsync(string html, string path)
        {
            if (pdfController == null)
            {
                pdfController = await HiddenControllerAsync();
                pdfController.CoreWebView2.Settings.IsScriptEnabled = false;
            }
            var web = pdfController.CoreWebView2;
            string localHtml = null;
            try
            {
                Action navigate = () => web.NavigateToString(html);
                if (Encoding.UTF8.GetByteCount(html) >= 1024 * 1024)
                {
                    localHtml = Path.Combine(Path.GetTempPath(), "schedule-print-" + Guid.NewGuid().ToString("N") + ".html");
                    File.WriteAllText(localHtml, html, Encoding.UTF8);
                    navigate = () => web.Navigate(new Uri(localHtml).AbsoluteUri);
                }
                if (!(await NavigateAsync(web, navigate)).IsSuccess)
                    throw new IOException("无法排版解析 PDF。");
                var settings = environment.CreatePrintSettings();
                settings.PageWidth = 8.2677;
                settings.PageHeight = 11.6929;
                settings.MarginTop = settings.MarginBottom = 0.67;
                settings.MarginLeft = settings.MarginRight = 0.72;
                settings.ShouldPrintBackgrounds = true;
                if (!await web.PrintToPdfAsync(path, settings))
                    throw new IOException("无法保存解析 PDF。");
            }
            finally
            {
                if (localHtml != null) File.Delete(localHtml);
            }
        }

        public async Task ShowPageAsync(Uri address, bool signIn, HomeworkItem item = null)
        {
            if (browserWindow != null)
            {
                browserWindow.Activate();
                return;
            }
            var env = await EnvironmentAsync();
            if (browserWindow != null)
                return;
            var browser = new WebView2();
            var area = SystemParameters.WorkArea;
            var dialog = new Window
            {
                Owner = owner, Title = signIn ? "学习通登录" : "学习通作业",
                Width = Math.Min(1000, area.Width - 30), Height = Math.Min(730, area.Height - 30),
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            TextBlock loginStatus = null;
            Button verify = null;
            Button back = null;
            if (signIn)
            {
                var layout = new DockPanel();
                var tools = new DockPanel { Margin = new Thickness(12, 8, 12, 8), LastChildFill = true };
                verify = new Button { Content = "登录完成，刷新作业", Padding = new Thickness(10, 4, 10, 4) };
                DockPanel.SetDock(verify, Dock.Right);
                tools.Children.Add(verify);
                back = new Button { Content = "返回学习通登录页", Padding = new Thickness(10, 4, 10, 4),
                    Margin = new Thickness(0, 0, 6, 0) };
                DockPanel.SetDock(back, Dock.Right);
                tools.Children.Add(back);
                loginStatus = new TextBlock { Text = "正在打开学习通登录页…", TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                tools.Children.Add(loginStatus);
                DockPanel.SetDock(tools, Dock.Top);
                layout.Children.Add(tools);
                layout.Children.Add(browser);
                dialog.Content = layout;
            }
            else dialog.Content = browser;
            browserWindow = dialog;
            var closed = new TaskCompletionSource<bool>();
            dialog.Closed += (sender, args) =>
            {
                browserWindow = null;
                browser.Dispose();
                closed.TrySetResult(true);
            };
            dialog.Show();
            try
            {
                await browser.EnsureCoreWebView2Async(env);
                if (closed.Task.IsCompleted)
                    return;
                var web = browser.CoreWebView2;
                if (signIn)
                {
                    var status = loginStatus;
                    var check = verify;
                    Action closeOnSync = () => dialog.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (dialog.IsVisible) dialog.Close();
                    }));
                    ConfigureLoginWindow(web, env, dialog, status, closeOnSync);
                    back.Click += (sender, args) => web.Navigate(ListPage.AbsoluteUri);
                    check.Click += async (sender, args) =>
                    {
                        check.IsEnabled = false;
                        status.Text = "正在确认作业页可以读取…";
                        CoreWebView2Controller session = null;
                        try
                        {
                            session = await HiddenControllerAsync();
                            Configure(session.CoreWebView2, false);
                            if (await ReadListPageAsync(session.CoreWebView2) != null)
                                closeOnSync();
                            else status.Text = "学习通还未登录。请在下方完成登录，再点击刷新作业。";
                        }
                        catch (Exception) { status.Text = "暂时无法读取作业页。完成站点登录后，可以再试一次。"; }
                        finally
                        {
                            if (session != null) session.Close();
                            check.IsEnabled = true;
                        }
                    };
                }
                else
                {
                    Configure(web, true);
                    if (item != null)
                        web.NavigationCompleted += async (sender, args) =>
                        {
                            if (!args.IsSuccess || QuestionsOpened == null)
                                return;
                            try { QuestionsOpened(item, await ExtractQuestionsAsync(web)); }
                            catch (Exception) { }
                        };
                }
                web.Navigate(address.AbsoluteUri);
                await closed.Task;
            }
            catch (Exception)
            {
                if (closed.Task.IsCompleted)
                    return;
                dialog.Close();
                throw;
            }
        }

        internal static bool IsInteractiveLoginAddress(Uri address)
        {
            return address.AbsoluteUri == "about:blank" ||
                (address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0 &&
                 address.Host.Length > 0);
        }

        static void ConfigureLoginWindow(CoreWebView2 web, CoreWebView2Environment env, Window window,
            TextBlock status, Action closeOnSync)
        {
            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.NavigationStarting += (sender, args) =>
            {
                Uri address;
                args.Cancel = !Uri.TryCreate(args.Uri, UriKind.Absolute, out address) || !IsInteractiveLoginAddress(address);
                if (args.Cancel) status.Text = "该登录地址不可用。可返回学习通并改用手机号、验证码或扫码登录。";
                else if (address.Scheme == Uri.UriSchemeHttps)
                {
                    status.Text = "当前登录站点 " + address.IdnHost;
                    if (window.Title.StartsWith("学习通登录验证", StringComparison.Ordinal))
                        window.Title = "学习通登录验证 · " + address.IdnHost;
                }
            };
            web.NavigationCompleted += async (sender, args) =>
            {
                Uri address;
                if (!args.IsSuccess)
                {
                    if (args.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled)
                        status.Text = "登录页暂时无法加载。可返回学习通登录页后重试。";
                    return;
                }
                if (!Uri.TryCreate(web.Source, UriKind.Absolute, out address) || !SameListPage(address)) return;
                try
                {
                    if (HomeworkItem.Read(await web.ExecuteScriptAsync(ReadScript("ReadHomework.js")), DateTimeOffset.Now) != null)
                        closeOnSync();
                }
                catch (Exception) { status.Text = "已返回作业页。可点击「登录完成，刷新作业」确认同步。"; }
            };
            web.NewWindowRequested += async (sender, args) =>
            {
                args.Handled = true;
                Uri address;
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out address) || !IsInteractiveLoginAddress(address))
                {
                    status.Text = "该登录弹窗地址不可用。可改用学习通的其他登录方式。";
                    return;
                }
                var deferral = args.GetDeferral();
                var browser = new WebView2();
                var popup = new Window
                {
                    Owner = window, Content = browser, Title = "学习通登录验证",
                    Width = window.Width, Height = window.Height,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };
                bool closed = false;
                popup.Closed += (s, e) => { closed = true; browser.Dispose(); };
                try
                {
                    popup.Show();
                    await browser.EnsureCoreWebView2Async(env);
                    if (closed) return;
                    ConfigureLoginWindow(browser.CoreWebView2, env, popup, status, closeOnSync);
                    browser.CoreWebView2.WindowCloseRequested += (s, e) => popup.Close();
                    args.NewWindow = browser.CoreWebView2;
                }
                catch (Exception)
                {
                    status.Text = "无法打开登录弹窗。可改用学习通的其他登录方式。";
                    if (!closed) popup.Close();
                }
                finally { deferral.Complete(); }
            };
        }

        static void Configure(CoreWebView2 web, bool allowPageLinks)
        {
            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreHostObjectsAllowed = false;
            web.NavigationStarting += (sender, args) =>
            {
                Uri target;
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out target) || !IsChaoxingPage(target))
                    args.Cancel = true;
            };
            web.NewWindowRequested += (sender, args) =>
            {
                args.Handled = true;
                Uri target;
                if (allowPageLinks && Uri.TryCreate(args.Uri, UriKind.Absolute, out target) && IsChaoxingPage(target))
                    web.Navigate(target.AbsoluteUri);
            };
        }

        public static bool IsChaoxingPage(Uri uri)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                (uri.Host == "chaoxing.com" || uri.Host.EndsWith(".chaoxing.com", StringComparison.OrdinalIgnoreCase));
        }

        static bool SameListPage(Uri link)
        {
            return IsChaoxingPage(link) && link.Host == ListPage.Host && link.AbsolutePath.TrimEnd('/') == ListPage.AbsolutePath;
        }

        public void Dispose()
        {
            disposed = true;
            if (controller != null)
                controller.Close();
            if (detailController != null)
                detailController.Close();
            if (pdfController != null)
                pdfController.Close();
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ReviewWidget
{
    sealed class OjBrowser
    {
        readonly Window owner;
        readonly string directory;
        readonly Dictionary<string, Task<CoreWebView2Environment>> environments =
            new Dictionary<string, Task<CoreWebView2Environment>>();
        readonly SemaphoreSlim fetches = new SemaphoreSlim(2);
        Window loginWindow;

        public OjBrowser(Window owner, string directory)
        {
            this.owner = owner;
            this.directory = directory;
        }

        static string Domain(string judge)
        {
            return judge == XcpcClient.Qoj ? "qoj.ac" : "nowcoder.com";
        }

        static bool Allowed(string judge, string url)
        {
            Uri uri;
            string domain = Domain(judge);
            return Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == Uri.UriSchemeHttps &&
                (uri.Host == domain || uri.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase));
        }

        async Task<CoreWebView2Environment> EnvironmentForAsync(string judge)
        {
            Task<CoreWebView2Environment> request;
            if (!environments.TryGetValue(judge, out request))
            {
                request = CoreWebView2Environment.CreateAsync(null, Path.Combine(directory, judge));
                environments.Add(judge, request);
            }
            try { return await request; }
            catch { environments.Remove(judge); throw; }
        }

        static void Configure(CoreWebView2 web, string judge)
        {
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsWebMessageEnabled = false;
            web.NavigationStarting += (sender, args) => { args.Cancel = !Allowed(judge, args.Uri); };
            web.NewWindowRequested += (sender, args) =>
            {
                args.Handled = true;
                if (Allowed(judge, args.Uri)) web.Navigate(args.Uri);
            };
        }

        public async Task OpenLoginAsync(string judge, Window parent)
        {
            if (loginWindow != null)
            {
                loginWindow.Activate();
                return;
            }
            var web = new WebView2();
            var area = SystemParameters.WorkArea;
            var dialog = new Window
            {
                Owner = parent, Content = web, Title = "登录" + XcpcClient.OjName(judge), Width = Math.Min(area.Width - 20, 920),
                Height = Math.Min(area.Height - 20, 720), WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            loginWindow = dialog;
            var closed = new TaskCompletionSource<bool>();
            dialog.Closed += (sender, args) => { loginWindow = null; web.Dispose(); closed.TrySetResult(true); };
            dialog.Show();
            try
            {
                var env = await EnvironmentForAsync(judge);
                if (closed.Task.IsCompleted) return;
                await web.EnsureCoreWebView2Async(env);
                if (closed.Task.IsCompleted) return;
                Configure(web.CoreWebView2, judge);
                web.CoreWebView2.Navigate(judge == XcpcClient.Qoj ? "https://qoj.ac/login" :
                    "https://ac.nowcoder.com/acm/contest/vip-index");
                await closed.Task;
            }
            catch
            {
                if (!closed.Task.IsCompleted) dialog.Close();
                throw;
            }
        }

        public async Task<string> ReadAsync(Uri page)
        {
            string judge = page.Host == "qoj.ac" ? XcpcClient.Qoj : XcpcClient.Nowcoder;
            if (!Allowed(judge, page.AbsoluteUri) || !Directory.Exists(Path.Combine(directory, judge))) return null;
            await fetches.WaitAsync();
            CoreWebView2Controller controller = null;
            try
            {
                var env = await EnvironmentForAsync(judge);
                controller = await env.CreateCoreWebView2ControllerAsync(new WindowInteropHelper(owner).EnsureHandle());
                controller.IsVisible = false;
                var web = controller.CoreWebView2;
                Configure(web, judge);
                var ready = new TaskCompletionSource<bool>();
                web.NavigationCompleted += (sender, args) => ready.TrySetResult(args.IsSuccess);
                web.Navigate(page.AbsoluteUri);
                if (await Task.WhenAny(ready.Task, Task.Delay(TimeSpan.FromSeconds(17))) != ready.Task)
                    throw new IOException("登录会话连接超时");
                if (!await ready.Task || !Allowed(judge, web.Source))
                    throw new IOException("登录会话无法访问，请重新打开站点登录");
                string json = await web.ExecuteScriptAsync("document.documentElement.outerHTML");
                return new JavaScriptSerializer { MaxJsonLength = 24 * 1024 * 1024 }.Deserialize<string>(json);
            }
            finally
            {
                if (controller != null) controller.Close();
                fetches.Release();
            }
        }

        public async Task<string> FindQojAccountAsync()
        {
            return QojAccountFromHeader(await ReadAsync(new Uri("https://qoj.ac/contests")));
        }

        internal static string QojAccountFromHeader(string html)
        {
            if (string.IsNullOrEmpty(html)) return null;
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            var links = Regex.Matches(html, @"<a\b[^>]*\bhref=[""'](?<href>[^""']+)[""']", options).Cast<Match>()
                .Select(match => new { match.Index, Path = QojPath(match.Groups["href"].Value) }).ToList();
            var logout = links.FirstOrDefault(link => link.Path == "/logout");
            if (logout == null) return null;
            const string profile = "/user/profile/";
            var profiles = links.Where(link => link.Index < logout.Index && logout.Index - link.Index <= 4200 &&
                    link.Path != null && link.Path.StartsWith(profile, StringComparison.Ordinal) &&
                    link.Path.IndexOf('/', profile.Length) < 0)
                .Select(link => Uri.UnescapeDataString(link.Path.Substring(profile.Length)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (profiles.Length != 1) return null;
            try { return XcpcClient.NormalizeOjAccount(XcpcClient.Qoj, profiles[0]); }
            catch (InvalidDataException) { return null; }
        }

        static string QojPath(string href)
        {
            Uri url;
            return Uri.TryCreate(new Uri("https://qoj.ac/"), WebUtility.HtmlDecode(href), out url) &&
                url.Scheme == Uri.UriSchemeHttps && (url.Host == "qoj.ac" || url.Host == "www.qoj.ac")
                ? url.AbsolutePath.TrimEnd('/') : null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ReviewWidget
{
    sealed class PluginManifest
    {
        public int SchemaVersion { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public string Feed { get; set; }
        public string Schedule { get; set; }
        public PluginItem[] Items { get; set; }
        public PluginAction[] Actions { get; set; }
    }

    sealed class PluginAction
    {
        public string Title { get; set; }
        public string Url { get; set; }
        [ScriptIgnore] public Uri Page { get; set; }
    }

    sealed class PluginItem
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Details { get; set; }
        public string Date { get; set; }
        public string DueAt { get; set; }
        public bool Completed { get; set; }
        public string Url { get; set; }
        public string[] Questions { get; set; }

        [ScriptIgnore] public DateTime? ScheduledDate { get; set; }
        [ScriptIgnore] public DateTimeOffset? Deadline { get; set; }
        [ScriptIgnore] public Uri Page { get; set; }

        public bool IsToday(DateTime date, DateTimeOffset now, string rule)
        {
            if (Completed || rule == "none") return false;
            if (ScheduledDate.HasValue) return ScheduledDate.Value == date;
            if (rule == "rolling-24h")
                return Deadline.HasValue && Deadline.Value > now && Deadline.Value < now.AddHours(24);
            return PluginRegistry.DueOnStudyDay(Deadline, date);
        }
    }

    sealed class PluginFeed
    {
        public PluginItem[] Items { get; set; }
    }

    sealed class InstalledPlugin
    {
        public PluginManifest Manifest { get; set; }
        public bool Hidden { get; set; }
        [ScriptIgnore] public bool IsHomework { get { return Manifest.Id == PluginRegistry.HomeworkId; } }
        [ScriptIgnore] public bool IsXcpc { get { return Manifest.Id == PluginRegistry.XcpcId; } }
        [ScriptIgnore] public bool IsBuiltIn { get { return IsHomework || IsXcpc; } }
        [ScriptIgnore] public PluginItem[] FeedItems { get; set; }
        [ScriptIgnore] public string Error { get; set; }
        [ScriptIgnore] public DateTimeOffset RefreshAfter { get; set; }
        [ScriptIgnore] public IEnumerable<PluginItem> Items
        {
            get { return (FeedItems ?? Manifest.Items ?? new PluginItem[0]).Where(item => !item.Completed); }
        }
    }

    sealed class PluginRegistry
    {
        public const string HomeworkId = "chaoxing";
        public const string XcpcId = "xcpc";
        const int MaxBytes = 256 * 1024;
        const int MaxItems = 200;
        const int MaxPlugins = 20;
        static readonly Regex IdPattern = new Regex(@"\A[a-z0-9][a-z0-9_.-]{0,63}\z", RegexOptions.CultureInvariant);
        static readonly Regex OffsetPattern = new Regex(@"(?:Z|[+-][0-9]{2}:[0-9]{2})\z", RegexOptions.CultureInvariant);
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler
        {
            UseCookies = false, AllowAutoRedirect = false, UseDefaultCredentials = false
        });

        readonly string path;
        readonly List<InstalledPlugin> plugins = new List<InstalledPlugin>();
        static JavaScriptSerializer Json()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaxPlugins * MaxBytes * 2, RecursionLimit = 20 };
        }

        public string LoadError { get; private set; }
        public IEnumerable<InstalledPlugin> All { get { return plugins; } }
        public InstalledPlugin Homework { get { return plugins[0]; } }

        public PluginRegistry(string dataDirectory)
        {
            path = Path.Combine(dataDirectory, "plugins.json");
            plugins.Add(new InstalledPlugin
            {
                Manifest = new PluginManifest { SchemaVersion = 1, Id = HomeworkId, Name = "作业" }
            });
            plugins.Add(new InstalledPlugin
            {
                Manifest = new PluginManifest { SchemaVersion = 1, Id = XcpcId, Name = "XCPC" }
            });
            try
            {
                if (!File.Exists(path))
                    return;
                if (new FileInfo(path).Length > MaxPlugins * MaxBytes * 2)
                    throw new InvalidDataException();
                var saved = Json().Deserialize<InstalledPlugin[]>(File.ReadAllText(path));
                if (saved == null || saved.Length > MaxPlugins + 2 || saved.Any(entry => entry == null || entry.Manifest == null) ||
                    saved.Select(entry => entry.Manifest.Id).Distinct(StringComparer.Ordinal).Count() != saved.Length)
                    throw new InvalidDataException();
                var external = saved.Where(entry => !entry.IsBuiltIn).ToArray();
                foreach (var entry in external)
                    Validate(entry.Manifest);
                Homework.Hidden = saved.Any(entry => entry.IsHomework && entry.Hidden);
                plugins[1].Hidden = saved.Any(entry => entry.IsXcpc && entry.Hidden);
                plugins.AddRange(external);
            }
            catch (Exception)
            {
                LoadError = "无法读取本地插件配置，请检查 plugins.json。";
            }
        }

        public static bool DueOnStudyDay(DateTimeOffset? due, DateTime date)
        {
            var start = new DateTimeOffset(date.Date.AddHours(4));
            return due.HasValue && due.Value > start && due.Value <= start.AddHours(24);
        }

        public InstalledPlugin Add(string file)
        {
            if (plugins.Count - 2 >= MaxPlugins)
                throw new InvalidDataException("最多可添加 " + MaxPlugins + " 个外部插件。");
            string json;
            using (var stream = File.OpenRead(file))
            {
                if (stream.Length > MaxBytes)
                    throw new InvalidDataException("插件 JSON 不能超过 256 KiB。");
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                    json = reader.ReadToEnd();
            }
            PluginManifest manifest;
            try { manifest = Json().Deserialize<PluginManifest>(json); }
            catch (ArgumentException) { throw new InvalidDataException("插件文件不是有效的 JSON。"); }
            Validate(manifest);
            if (plugins.Any(entry => entry.Manifest.Id == manifest.Id))
                throw new InvalidDataException("已添加同一 ID 的插件。");
            var plugin = new InstalledPlugin { Manifest = manifest };
            Save(plugins.Concat(new[] { plugin }));
            plugins.Add(plugin);
            return plugin;
        }

        public void SetHidden(InstalledPlugin plugin, bool hidden)
        {
            bool previous = plugin.Hidden;
            plugin.Hidden = hidden;
            try { Save(plugins); }
            catch
            {
                plugin.Hidden = previous;
                throw;
            }
            if (!hidden)
                plugin.RefreshAfter = default(DateTimeOffset);
        }

        public void Remove(InstalledPlugin plugin)
        {
            if (plugin.IsBuiltIn)
                throw new InvalidOperationException("内置插件可以隐藏。");
            Save(plugins.Where(entry => entry != plugin));
            plugins.Remove(plugin);
        }

        void Save(IEnumerable<InstalledPlugin> value)
        {
            if (LoadError != null)
                throw new IOException(LoadError);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, Json().Serialize(value.ToArray()), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temporary, path, null);
            else File.Move(temporary, path);
        }

        static void Validate(PluginManifest manifest)
        {
            if (manifest == null || manifest.SchemaVersion != 1 || manifest.Id == null ||
                !IdPattern.IsMatch(manifest.Id) || manifest.Id == HomeworkId || manifest.Id == XcpcId ||
                string.IsNullOrWhiteSpace(manifest.Name) || manifest.Name.Trim().Length > 20)
                throw new InvalidDataException("请填写有效的 schemaVersion、id 和 name。");
            manifest.Name = manifest.Name.Trim();
            if ((manifest.Items == null) == string.IsNullOrWhiteSpace(manifest.Feed))
                throw new InvalidDataException("插件需提供 items 或 HTTPS feed，两者选一。");
            if (manifest.Schedule != null && manifest.Schedule != "none" &&
                manifest.Schedule != "date-or-deadline" && manifest.Schedule != "rolling-24h")
                throw new InvalidDataException("schedule 必须是 none、date-or-deadline 或 rolling-24h。");
            if (manifest.Actions != null)
            {
                if (manifest.Actions.Length > 5 || manifest.Actions.Any(action => action == null ||
                    string.IsNullOrWhiteSpace(action.Title) || action.Title.Length > 20))
                    throw new InvalidDataException("actions 最多五项，每项须有不超过 20 字符的标题。");
                foreach (var action in manifest.Actions) action.Page = Https(action.Url);
            }
            if (manifest.Items != null) ValidateItems(manifest.Items);
            else Https(manifest.Feed);
        }

        static void ValidateItems(PluginItem[] items)
        {
            if (items == null || items.Length > MaxItems)
                throw new InvalidDataException("items 必须为数组，最多 200 项。");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in items)
            {
                if (item == null || item.Id == null || !IdPattern.IsMatch(item.Id) || !ids.Add(item.Id) ||
                    string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 200 ||
                    (item.Details ?? "").Length > 2000)
                    throw new InvalidDataException("条目需包含唯一 id 和标题，且符合长度限制。");
                DateTime date;
                if (!string.IsNullOrEmpty(item.Date))
                {
                    if (!DateTime.TryParseExact(item.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                        throw new InvalidDataException("date 必须用 YYYY-MM-DD 格式。");
                    item.ScheduledDate = date;
                }
                DateTimeOffset deadline;
                if (!string.IsNullOrEmpty(item.DueAt))
                {
                    if (!OffsetPattern.IsMatch(item.DueAt) || !DateTimeOffset.TryParse(item.DueAt,
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out deadline))
                        throw new InvalidDataException("dueAt 必须包含时区，例如 2026-12-08T21:00:00+08:00。");
                    item.Deadline = deadline;
                }
                if (!string.IsNullOrEmpty(item.Url))
                    item.Page = Https(item.Url);
                if (item.Questions != null && (item.Questions.Length > 50 ||
                    item.Questions.Any(question => string.IsNullOrWhiteSpace(question) || question.Length > 4000)))
                    throw new InvalidDataException("questions 最多 50 题，每题为 1–4000 字符的纯文本。");
            }
        }

        static Uri Https(string value)
        {
            Uri link;
            if (value == null || value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out link) ||
                link.Scheme != Uri.UriSchemeHttps || link.Host.Length == 0 || link.UserInfo.Length != 0)
                throw new InvalidDataException("feed 和 url 仅支持不含用户名和密码的绝对 HTTPS 地址。");
            return link;
        }

        public static async Task RefreshAsync(InstalledPlugin plugin)
        {
            plugin.RefreshAfter = DateTimeOffset.Now.AddMinutes(1);
            try
            {
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                using (var response = await Http.GetAsync(Https(plugin.Manifest.Feed), HttpCompletionOption.ResponseHeadersRead, timeout.Token))
                {
                    response.EnsureSuccessStatusCode();
                    if (response.Content.Headers.ContentLength > MaxBytes)
                        throw new InvalidDataException("数据源 JSON 不能超过 256 KiB。");
                    using (var input = await response.Content.ReadAsStreamAsync())
                    using (var content = new MemoryStream())
                    {
                        var buffer = new byte[8192];
                        int count;
                        while ((count = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token)) > 0)
                        {
                            if (content.Length + count > MaxBytes)
                                throw new InvalidDataException("数据源 JSON 不能超过 256 KiB。");
                            content.Write(buffer, 0, count);
                        }
                        var feed = Json().Deserialize<PluginFeed>(Encoding.UTF8.GetString(content.ToArray()).TrimStart('\uFEFF'));
                        ValidateItems(feed == null ? null : feed.Items);
                        plugin.FeedItems = feed.Items;
                        plugin.Error = null;
                    }
                }
            }
            catch (Exception ex)
            {
                plugin.Error = ex is InvalidDataException ? ex.Message : "暂时无法读取插件数据源。";
            }
        }
    }
}

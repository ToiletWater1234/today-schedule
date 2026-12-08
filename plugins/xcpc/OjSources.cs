using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ReviewWidget
{
    sealed partial class XcpcClient
    {
        const string QojSite = "https://qoj.ac";
        const string LuoguSite = "https://www.luogu.com.cn";
        const string NowcoderSite = "https://ac.nowcoder.com";
        internal Func<Uri, Task<string>> ReadOjSession;
        const RegexOptions PortalOptions = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

        public static string NormalizeOjAccount(string source, string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return null;
            string value = input.Trim();
            Uri profile;
            if (Uri.TryCreate(value, UriKind.Absolute, out profile) && profile.Scheme == Uri.UriSchemeHttps)
            {
                var segments = profile.AbsolutePath.TrimEnd('/').Split('/');
                if (source == Qoj && profile.Host == "qoj.ac" && segments.Length == 4 && segments[1] == "user" && segments[2] == "profile" ||
                    source == Luogu && (profile.Host == "www.luogu.com.cn" || profile.Host == "www.luogu.com") &&
                        segments.Length == 3 && segments[1] == "user" ||
                    source == Nowcoder && profile.Host == "ac.nowcoder.com" && segments.Length == 5 &&
                        segments[1] == "acm" && segments[2] == "contest" && segments[3] == "profile")
                    value = Uri.UnescapeDataString(segments.Last());
            }
            if (source == Qoj ? Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]{1,40}\z") : Regex.IsMatch(value, @"\A[1-9][0-9]{0,14}\z"))
                return value;
            throw new InvalidDataException(OjName(source) + (source == Qoj ? " 请填写用户名或个人主页链接。" : " 请填写数字 UID 或个人主页链接。"));
        }

        async Task<string> ReadPortal(string url, bool useSession)
        {
            var uri = new Uri(url);
            if (useSession && ReadOjSession != null &&
                (uri.Host == "qoj.ac" || uri.Host == "ac.nowcoder.com"))
            {
                string page = await ReadOjSession(uri);
                if (page != null) return ValidatePortalResponse(page);
            }
            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                request.Headers.UserAgent.ParseAdd("TodaySchedule/1.0 (OJ calendar and public practice data)");
                using (var response = await Http.SendAsync(request))
                {
                    var status = response.StatusCode;
                    if (status == HttpStatusCode.Unauthorized || status == HttpStatusCode.Forbidden ||
                        (int)status >= 300 && (int)status < 400 && response.Headers.Location != null)
                        throw new IOException(uri.Host == "www.luogu.com.cn" ? "站点拒绝访问或需要验证" : "请在站点登录或完成验证后刷新");
                    if ((int)status == 429) throw new IOException("站点请求频率受限");
                    if (!response.IsSuccessStatusCode) throw new IOException("站点返回 HTTP " + (int)status);
                    return ValidatePortalResponse(await response.Content.ReadAsStringAsync());
                }
            }
        }

        static string ValidatePortalResponse(string html)
        {
            if (Regex.IsMatch(html, @"<title[^>]*>\s*(?:Just a moment|Access Denied|安全验证|登录)", PortalOptions) ||
                Regex.IsMatch(html, @"\bid=[""'](?:challenge-form|cf-challenge-running)[""']", PortalOptions))
                throw new IOException("请在站点登录或完成验证后刷新");
            return html;
        }

        static Dictionary<string, object> Object(object value) { return value as Dictionary<string, object>; }
        static object Field(object value, params string[] names)
        {
            var row = Object(value);
            object field;
            if (row != null)
                foreach (string name in names)
                    if (row.TryGetValue(name, out field) && field != null) return field;
            return null;
        }
        static object[] ArrayValue(object value) { return value as object[]; }
        static string Str(object value) { return Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""; }
        static string Text(string html)
        {
            return WebUtility.HtmlDecode(Regex.Replace(html ?? "", "<[^>]*>", "")).Trim();
        }

        static long PortalTime(object data)
        {
            string value = Str(data).Trim();
            long number;
            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
                return number > 100000000000 ? number / 1000 : number;
            if (!Regex.IsMatch(value, @"^\d{4}[-/]\d{1,2}[-/]\d{1,2}[ T]\d", RegexOptions.CultureInvariant)) return 0;
            value = Regex.Replace(value, @"([+-]\d{2})(\d{2})$", "$1:$2");
            DateTimeOffset offset;
            if (Regex.IsMatch(value, @"(?:[+-]\d{2}:\d{2}|Z)$") &&
                DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out offset)) return Epoch(offset);
            DateTime local;
            return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out local)
                ? Epoch(new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Unspecified), TimeSpan.FromHours(8))) : 0;
        }

        const string Rows = @"<tr\b[^>]*>(?<body>.*?)</tr>";
        const string Cells = @"<td\b[^>]*>(?<body>.*?)</td>";
        const string DateToken = @"\b\d{4}[-/]\d{1,2}[-/]\d{1,2}[ T]\d{1,2}:\d{2}(?::\d{2})?(?:Z|[+-]\d{2}:?\d{2})?";
        static long RowTime(string html)
        {
            var date = Regex.Match(html, @"<time\b[^>]*\bdatetime=[""'](?<value>[^""']+)[""']", PortalOptions);
            if (date.Success) return PortalTime(date.Groups["value"].Value);
            return PortalTime(Regex.Match(Text(html), DateToken, PortalOptions).Value);
        }

        static object LuoguData(string html)
        {
            var payload = Regex.Match(html, @"<script\b[^>]*\bid=[""']lentille-context[""'][^>]*>(?<json>.*?)</script>", PortalOptions);
            if (!payload.Success) throw new IOException("洛谷返回的公开页面无法识别");
            var document = Json().DeserializeObject(payload.Groups["json"].Value);
            int code;
            if (int.TryParse(Str(Field(document, "status", "code")), out code) && code >= 400)
                throw new IOException("洛谷页面返回 HTTP " + code);
            return Field(document, "data", "currentData");
        }

        internal static List<SolvedProblem> ParseLuoguPractice(string html, string uid)
        {
            var data = LuoguData(html);
            if (Str(Field(Field(data, "user"), "uid")) != uid) throw new IOException("洛谷未返回对应的用户主页");
            if (Field(data, "privacy") is bool && (bool)Field(data, "privacy"))
                throw new IOException("洛谷过题列表受隐私设置限制");
            var passed = ArrayValue(Field(data, "passed", "passedProblems"));
            if (passed == null) throw new IOException("洛谷未公开该用户的通过题目");
            return passed.Select(row =>
            {
                string id = row as string ?? Str(Field(row, "pid"));
                int difficulty;
                string name = Str(Field(row, "name", "title"));
                return new SolvedProblem { Id = "luogu:" + id, Judge = Luogu, Title = name.Length == 0 ? id : name,
                    Url = LuoguSite + "/problem/" + Uri.EscapeDataString(id),
                    Rating = int.TryParse(Str(Field(row, "difficulty")), out difficulty) && difficulty >= 1 && difficulty <= 8 ? (int?)difficulty : null };
            }).Where(problem => problem.Id.Length > 6).ToList();
        }

        internal static List<OjContest> ParseLuoguContests(string html)
        {
            var contests = Field(LuoguData(html), "contests");
            var rows = ArrayValue(contests) ?? ArrayValue(Field(contests, "result"));
            if (rows == null) throw new IOException("洛谷赛历结构无法识别");
            return rows.Select(row => Contest(Luogu, LuoguSite + "/contest/", Str(Field(row, "id")),
                Str(Field(row, "name", "title")), PortalTime(Field(row, "startTime"))))
                .Where(item => item != null).ToList();
        }

        static OjContest Contest(string judge, string prefix, string id, string title, long start)
        {
            return Regex.IsMatch(id ?? "", @"\A[0-9]+\z") && !string.IsNullOrWhiteSpace(title) && start > 0
                ? new OjContest { Judge = judge, Title = title, Start = start, Url = prefix + id } : null;
        }

        internal static List<OjContest> ParseQojContests(string html)
        {
            var current = Regex.Match(html, @"<h[234]\b[^>]*>\s*(?:Current or upcoming contests|当前或即将开始的比赛|正在进行或即将开始的比赛)\s*</h[234]>(?<body>.*?)(?=<h[234]\b|$)", PortalOptions);
            if (!current.Success) throw new IOException("QOJ 赛历结构无法识别");
            var result = new List<OjContest>();
            foreach (Match row in Regex.Matches(current.Groups["body"].Value, Rows, PortalOptions))
            {
                var cells = Regex.Matches(row.Groups["body"].Value, Cells, PortalOptions);
                if (cells.Count < 2) continue;
                var link = Regex.Match(cells[0].Value, @"<a\b[^>]*href=[""'](?:(?:https?:)?//(?:www\.)?qoj\.ac)?/contest/(?<id>\d+)[""'][^>]*>(?<title>.*?)</a>", PortalOptions);
                var item = Contest(Qoj, QojSite + "/contest/", link.Groups["id"].Value,
                    Text(link.Groups["title"].Value), RowTime(cells[1].Value));
                if (item != null) result.Add(item);
            }
            return result;
        }

        internal static List<OjContest> ParseNowcoderContests(string html)
        {
            if (!html.Contains("platform-item") && !html.Contains("platform-list")) throw new IOException("牛客赛历结构无法识别");
            var result = new List<OjContest>();
            foreach (Match match in Regex.Matches(html, @"<div\b[^>]*\bclass=[""'][^""']*\bplatform-item\b[^""']*[""'][^>]*\bdata-json=[""'](?<json>[^""']+)[""']", PortalOptions))
            {
                var payload = Json().DeserializeObject(WebUtility.HtmlDecode(WebUtility.HtmlDecode(match.Groups["json"].Value)));
                var item = Contest(Nowcoder, NowcoderSite + "/acm/contest/", Str(Field(payload, "contestId", "id")),
                    Str(Field(payload, "contestName", "name")), PortalTime(Field(payload, "contestStartTime", "startTime")));
                if (item != null) result.Add(item);
            }
            if (result.Count == 0 && html.Contains("platform-item") && !html.Contains("暂无比赛"))
                throw new IOException("牛客赛历条目无法识别");
            return result.GroupBy(item => item.Url).Select(group => group.First()).ToList();
        }

        internal sealed class SubmissionPage
        {
            public readonly List<SolvedProblem> Passed = new List<SolvedProblem>();
            public readonly List<long> Dates = new List<long>();
            public bool Next;
        }

        internal static SubmissionPage ParseQojSubmissions(string html, string handle, int pageNumber)
        {
            if (Regex.IsMatch(html, @"<title[^>]*>[^<]*(?:login|登录)", PortalOptions)) throw new IOException("请先登录 QOJ");
            if (!Regex.IsMatch(html, @"(?:Submissions|提交记录)", PortalOptions) || !html.Contains("<tbody"))
                throw new IOException("QOJ 未返回可见提交列表");
            var result = new SubmissionPage();
            foreach (Match row in Regex.Matches(html, Rows, PortalOptions))
            {
                var body = row.Groups["body"].Value;
                if (!Regex.IsMatch(body, @"href=[""'](?:(?:https?:)?//(?:www\.)?qoj\.ac)?/submission/\d+[""']", PortalOptions)) continue;
                var author = Regex.Match(body, @"href=[""'](?:(?:https?:)?//(?:www\.)?qoj\.ac)?/user/profile/(?<name>[^""'/?#]+)[""']", PortalOptions);
                if (!author.Success || !Uri.UnescapeDataString(Text(author.Groups["name"].Value)).Equals(handle, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("QOJ 返回的提交者与绑定账号不一致");
                var cells = Regex.Matches(body, Cells, PortalOptions);
                long date = cells.Cast<Match>().Select(cell => RowTime(cell.Value)).LastOrDefault(value => value > 0);
                if (date == 0) throw new IOException("无法识别 QOJ 提交时间");
                result.Dates.Add(date);
                bool accepted = cells.Cast<Match>().Any(cell =>
                {
                    string verdict = Text(cell.Value);
                    decimal score;
                    return Regex.IsMatch(verdict, @"\A(?:Accepted|AC|通过|答案正确)(?:\s*[✓✔])?\z", PortalOptions) ||
                        Regex.IsMatch(cell.Value, @"uoj-score", PortalOptions) &&
                        decimal.TryParse(verdict, NumberStyles.Number, CultureInfo.InvariantCulture, out score) && score == 100;
                });
                if (!accepted) continue;
                var problem = Regex.Match(body, @"href=[""'](?:(?:https?:)?//(?:www\.)?qoj\.ac)?/(?:contest/\d+/)?problem/(?<id>\d+)[""'][^>]*>(?<name>.*?)</a>", PortalOptions);
                if (!problem.Success) throw new IOException("无法识别 QOJ 提交的题目");
                string id = problem.Groups["id"].Value;
                result.Passed.Add(new SolvedProblem { Judge = Qoj, Id = "qoj:" + id, Title = Text(problem.Groups["name"].Value),
                    AcceptedAt = date, Url = QojSite + "/problem/" + id });
            }
            result.Next = HasNextPage(html, pageNumber);
            return result;
        }

        internal static SubmissionPage ParseNowcoderSubmissions(string html, string uid, int pageNumber)
        {
            if (html.Contains("用户不存在")) throw new IOException("牛客 UID 不存在");
            if (!html.Contains("运行结果") || !html.Contains("提交时间") ||
                !Regex.IsMatch(html, @"/acm/contest/profile/" + Regex.Escape(uid) + @"(?:/|[""'?])", PortalOptions))
                throw new IOException("未取得牛客公开提交列表，请检查 UID 或先登录牛客");
            var result = new SubmissionPage();
            foreach (Match row in Regex.Matches(html, Rows, PortalOptions))
            {
                var body = row.Groups["body"].Value;
                if (!Regex.IsMatch(body, @"submissionId=\d+", PortalOptions)) continue;
                var cells = Regex.Matches(body, Cells, PortalOptions);
                if (cells.Count < 4) throw new IOException("牛客提交列表结构已变化");
                long date = RowTime(cells[cells.Count - 1].Value);
                if (date == 0) throw new IOException("无法识别牛客提交时间");
                result.Dates.Add(date);
                if (!Regex.IsMatch(Text(cells[2].Value), @"\A(?:答案正确|Accepted|AC)\z", PortalOptions)) continue;
                var problem = Regex.Match(cells[1].Value, @"href=[""'](?<path>/acm/(?:problem/\d+|contest/\d+/[A-Za-z0-9]+))[""'][^>]*>(?<name>.*?)</a>", PortalOptions);
                if (!problem.Success) throw new IOException("无法识别牛客提交的题目");
                var link = problem.Groups["path"].Value;
                result.Passed.Add(new SolvedProblem { Judge = Nowcoder, Id = "nowcoder:" + link, Title = Text(problem.Groups["name"].Value),
                    AcceptedAt = date, Url = NowcoderSite + link });
            }
            result.Next = HasNextPage(html, pageNumber);
            return result;
        }

        static bool HasNextPage(string html, int page)
        {
            return Regex.IsMatch(html, @"href=[""'][^""']*(?:[?&]|&amp;)page=" + (page + 1) + @"(?:[&#""'])", PortalOptions);
        }

        async Task<Tuple<List<SolvedProblem>, int?>> PortalSubmissions(string source, string account, long earliest)
        {
            if (source == Luogu)
                return Tuple.Create(ParseLuoguPractice(await ReadPortal(LuoguSite + "/user/" + account + "/practice", false), account),
                    (int?)null);
            var items = new List<SolvedProblem>();
            int examined = 0;
            for (int page = 1; page <= 80; page++)
            {
                string url = source == Qoj ? QojSite + "/submissions?submitter=" + Uri.EscapeDataString(account) + "&page=" + page :
                    NowcoderSite + "/acm/contest/profile/" + account + "/practice-coding?pageSize=20&statusTypeFilter=-1&searchProblemText=&orderType=DESC&page=" + page;
                string html = await ReadPortal(url, true);
                var read = source == Qoj ? ParseQojSubmissions(html, account, page) : ParseNowcoderSubmissions(html, account, page);
                items.AddRange(read.Passed.Where(record => record.AcceptedAt >= earliest));
                examined += read.Dates.Count;
                if (!read.Next || read.Dates.Any(date => date < earliest)) return Tuple.Create(items, (int?)examined);
                if (read.Dates.Count == 0) throw new IOException("站点分页没有返回可核对的记录");
                await Task.Delay(850);
            }
            throw new IOException("提交量超过本次可读取的分页范围");
        }

        async Task<List<OjContest>> PortalContests(string source)
        {
            if (source == Qoj) return ParseQojContests(await ReadPortal(QojSite + "/contests", true));
            if (source == Luogu) return ParseLuoguContests(await ReadPortal(LuoguSite + "/contest/list?page=1", false));
            return ParseNowcoderContests(await ReadPortal(NowcoderSite + "/acm/contest/vip-index", false));
        }

        async Task<string> ReadPublicProblem(SolvedProblem problem, Uri link)
        {
            string mark;
            switch (link.Host)
            {
                case "atcoder.jp": mark = "id=\"task-statement\""; break;
                case "codeforces.com": mark = "class=\"problem-statement\""; break;
                case "qoj.ac": mark = "problem-content"; break;
                case "ac.nowcoder.com": mark = "question-content"; break;
                case "www.luogu.com.cn": mark = null; break;
                default: return "";
            }
            string html = await ReadPortal(link.AbsoluteUri, link.Host == "qoj.ac");
            if (link.Host == "www.luogu.com.cn")
            {
                var content = Field(Field(LuoguData(html), "problem"), "content");
                return string.Join("\n", new[] { "background", "description", "formatI", "formatO" }
                    .Select(key => Str(Field(content, key))).Where(text => text.Length > 0));
            }
            if (!problem.Rating.HasValue && link.Host == "qoj.ac")
            {
                var rating = Regex.Match(html,
                    @"id=[""']difficulty-badge[""'][\s\S]{0,1100}?id=[""']difficulty-progress[""'][\s\S]{0,400}?aria-valuenow=[""'](?<value>10|[0-9])[""']",
                    PortalOptions);
                if (rating.Success) problem.Rating = int.Parse(rating.Groups["value"].Value, CultureInfo.InvariantCulture);
            }
            if (!problem.Rating.HasValue && link.Host == "ac.nowcoder.com")
            {
                var rating = Regex.Match(html, @"(?:data-(?:star|difficulty)=|""(?:star|difficulty)""\s*:\s*)[""']?(?<value>[1-5])(?:[""']|\b)", PortalOptions);
                if (rating.Success) problem.Rating = int.Parse(rating.Groups["value"].Value, CultureInfo.InvariantCulture);
            }
            int start = html.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
            return start < 0 ? "" : Text(html.Substring(start, Math.Min(14000, html.Length - start)));
        }

        static string DifficultyScale(string judge)
        {
            return judge == Qoj ? "QOJ 原生 0 至 10 档" : judge == Luogu ? "洛谷原生 1 至 8 档" :
                judge == Nowcoder ? "牛客竞赛练习题原生 1 至 5 星" : judge + " 原生难度单位";
        }

        static bool ValidEstimatedRating(string judge, int? value)
        {
            return value.HasValue && (judge == Qoj ? value >= 0 && value <= 10 :
                judge == Luogu ? value >= 1 && value <= 8 : judge == Nowcoder ? value >= 1 && value <= 5 :
                value >= 1 && value <= 5000);
        }
    }
}

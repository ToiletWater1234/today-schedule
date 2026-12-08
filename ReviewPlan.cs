using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace ReviewWidget
{
    sealed class ReviewTask
    {
        public int Row;
        public DateTime Date;
        public int? Amount;
        public bool UsesHandouts;
        public string Topic;
        public string Work;
        public string Check;
        public bool Done;

        public bool CanCheck { get { return UsesHandouts ? Amount.GetValueOrDefault() > 0 : Amount != 0; } }
        public string TimeLabel
        {
            get { return !Amount.HasValue ? "" : UsesHandouts ? "Day " + Amount + " 讲义" : Amount + " 分钟"; }
        }
    }

    sealed class ReviewPlan
    {
        public const string SheetName = "复习日程";
        public const string DoneMark = "✓";
        public const string OpenMark = "☐";
        public readonly string Path;
        public string Course { get; private set; }
        public readonly List<ReviewTask> Tasks = new List<ReviewTask>();

        static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";

        ReviewPlan(string path, string course)
        {
            Path = path;
            Course = course;
        }

        public static DateTime StudyDate(DateTime systemTime)
        {
            return systemTime.AddHours(-4).Date;
        }

        public static ReviewPlan Load(string path)
        {
            var plan = new ReviewPlan(path, System.IO.Path.GetFileNameWithoutExtension(path)
                .Replace("两周复习日程", "").Replace("复习日程", "").Trim());
            if (plan.Course.Length == 0)
                plan = new ReviewPlan(path, System.IO.Path.GetFileNameWithoutExtension(path));
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var workbook = ReadPart(archive, "xl/workbook.xml");
                var sheet = workbook.Root.Element(Sheet + "sheets").Elements(Sheet + "sheet")
                    .FirstOrDefault(item => (string)item.Attribute("name") == SheetName);
                if (sheet == null)
                    throw new InvalidDataException("找不到「复习日程」工作表。");

                var properties = workbook.Root.Element(Sheet + "workbookPr");
                var epoch = properties == null ? null : (string)properties.Attribute("date1904");
                bool date1904 = epoch == "1" || epoch == "true";
                var links = ReadPart(archive, "xl/_rels/workbook.xml.rels");
                var relation = links.Root.Elements(Package + "Relationship")
                    .First(item => (string)item.Attribute("Id") == (string)sheet.Attribute(Relations + "id"));
                var baseUri = new Uri("https://xlsx.local/xl/workbook.xml");
                var sheetPath = new Uri(baseUri, (string)relation.Attribute("Target"));
                var table = ReadPart(archive, Uri.UnescapeDataString(sheetPath.AbsolutePath.TrimStart('/')));

                var strings = archive.GetEntry("xl/sharedStrings.xml") == null ? new string[0] :
                    ReadPart(archive, "xl/sharedStrings.xml").Root.Elements(Sheet + "si").Select(StringText).ToArray();
                var merges = table.Root.Element(Sheet + "mergeCells") ?? new XElement("empty");
                var mergedRanges = new HashSet<string>(merges.Elements(Sheet + "mergeCell")
                    .Select(cell => (string)cell.Attribute("ref")));
                var rows = table.Root.Element(Sheet + "sheetData").Elements(Sheet + "row");
                bool foundHeader = false;
                bool usesHandouts = false;
                foreach (var row in rows)
                {
                    int number = (int)row.Attribute("r");
                    if (mergedRanges.Contains("A" + number + ":G" + number))
                        continue;
                    var cells = new string[7];
                    foreach (var cell in row.Elements(Sheet + "c"))
                    {
                        string address = (string)cell.Attribute("r");
                        if (address == null || address.Length < 2 || address[0] < 'A' ||
                            address[0] > 'G' || !char.IsDigit(address[1]))
                            continue;
                        cells[address[0] - 'A'] = CellValue(cell, strings).Trim();
                    }

                    if (!foundHeader)
                    {
                        if (number > 20)
                            break;
                        if (number == 2 && cells[0] == "课程名称" && !string.IsNullOrWhiteSpace(cells[1]))
                            plan.Course = cells[1];
                        foundHeader = (cells[0] == "日期" || cells[0] == "最晚掌握日") &&
                            cells[1] == "星期" && (cells[2] == "分钟" || cells[2] == "讲义") &&
                            cells[3] == "章节与主题" && cells[4] == "当天学习内容" &&
                            cells[5] == "打勾前确认" && cells[6] == "完成";
                        usesHandouts = cells[2] == "讲义";
                        continue;
                    }

                    if (cells.All(string.IsNullOrEmpty))
                        continue;

                    DateTime date;
                    int? amount;
                    if (!TryDate(cells[0], date1904, out date))
                        throw new InvalidDataException("第 " + number + " 行的日期无效。");
                    if (!TryAmount(cells[2], out amount))
                        throw new InvalidDataException("第 " + number + " 行的分钟数或讲义编号必须是非负整数。");
                    if (string.IsNullOrWhiteSpace(cells[3]))
                        throw new InvalidDataException("第 " + number + " 行缺少章节与主题。");
                    if (!string.IsNullOrEmpty(cells[6]) && cells[6] != OpenMark && cells[6] != DoneMark)
                        throw new InvalidDataException("第 " + number + " 行的完成状态须为 ✓、☐ 或空白。");

                    plan.Tasks.Add(new ReviewTask
                    {
                        Row = number, Date = date, Amount = amount, UsesHandouts = usesHandouts,
                        Topic = cells[3], Work = cells[4] ?? "", Check = cells[5] ?? "", Done = cells[6] == DoneMark
                    });
                }

                if (!foundHeader)
                    throw new InvalidDataException("前 20 行内找不到规定的 A–G 列表头。");
            }
            return plan;
        }

        internal static bool TryDate(string raw, bool date1904, out DateTime date)
        {
            date = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(raw))
                return false;
            var culture = CultureInfo.InvariantCulture;
            DateTime parsed;
            if ((raw.Length >= 11 && raw[10] == 'T' &&
                DateTime.TryParseExact(raw.Substring(0, 10), "yyyy-MM-dd", culture, DateTimeStyles.None, out parsed)) ||
                DateTime.TryParseExact(raw, new[] { "yyyy-M-d", "yyyy/M/d" }, culture, DateTimeStyles.None, out parsed))
            {
                date = parsed.Date;
                return true;
            }
            double serial;
            if (!double.TryParse(raw, NumberStyles.Float, culture, out serial) ||
                double.IsNaN(serial) || serial < 0 || serial >= 2957000)
                return false;
            date = DateTime.FromOADate(serial + (date1904 ? 1462 : (serial < 60 ? 1 : 0))).Date;
            return true;
        }

        internal static bool TryAmount(string raw, out int? amount)
        {
            amount = null;
            if (string.IsNullOrWhiteSpace(raw))
                return true;
            int parsed;
            if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) || parsed < 0)
                return false;
            amount = parsed;
            return true;
        }

        internal static XDocument ReadPart(ZipArchive archive, string path)
        {
            var entry = archive.GetEntry(path);
            if (entry == null)
                throw new InvalidDataException("工作簿文件结构不完整。");
            using (var stream = entry.Open())
                return XDocument.Load(stream);
        }

        internal static string StringText(XElement node)
        {
            if (node == null)
                return "";
            return string.Concat(node.Elements(Sheet + "t").Concat(
                node.Elements(Sheet + "r").Elements(Sheet + "t")).Select(text => text.Value));
        }

        internal static string CellValue(XElement cell, string[] strings)
        {
            string value = (string)cell.Element(Sheet + "v") ?? "";
            switch ((string)cell.Attribute("t"))
            {
                case "s": return strings[int.Parse(value, CultureInfo.InvariantCulture)];
                case "inlineStr": return StringText(cell.Element(Sheet + "is"));
                default: return value;
            }
        }
    }

    sealed class LocalSchedule
    {
        public const string Name = "临时日程";
        readonly string path;
        public List<ReviewTask> Tasks { get; private set; }

        public LocalSchedule(string path)
        {
            this.path = path;
            Tasks = new List<ReviewTask>();
            if (!File.Exists(path))
                return;
            foreach (var node in XDocument.Load(path).Root.Elements("task"))
            {
                Tasks.Add(new ReviewTask
                {
                    Row = (int)node.Attribute("id"),
                    Date = DateTime.ParseExact((string)node.Attribute("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Done = (bool)node.Attribute("done"),
                    Topic = (string)node.Element("title"),
                    Work = (string)node.Element("notes") ?? "",
                    Check = ""
                });
            }
        }

        public bool HasExpired(DateTime date)
        {
            return Tasks.Any(task => task.Date <= date.AddDays(-10));
        }

        public void DeleteExpired(DateTime date)
        {
            Save(Tasks.Where(task => task.Date > date.AddDays(-10)).ToList());
        }

        public void Add(DateTime date, string title, string notes)
        {
            int id = Tasks.Count == 0 ? 1 : Tasks.Max(task => task.Row) + 1;
            var next = new List<ReviewTask>(Tasks);
            next.Add(new ReviewTask { Date = date, Topic = title, Work = notes, Check = "", Row = id });
            Save(next);
        }

        public void Delete(ReviewTask task)
        {
            Save(Tasks.Where(entry => entry.Row != task.Row).ToList());
        }

        public void SetDone(ReviewTask task, bool done)
        {
            Save(Tasks.Select(entry => entry.Row != task.Row ? entry : new ReviewTask
            {
                Row = entry.Row, Date = entry.Date, Topic = entry.Topic, Work = entry.Work, Check = "", Done = done
            }).ToList());
        }

        void Save(List<ReviewTask> next)
        {
            string temp = path + ".tmp";
            new XDocument(new XElement("schedule", next.Select(task => new XElement("task",
                new XAttribute("id", task.Row),
                new XAttribute("date", task.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XAttribute("done", task.Done), new XElement("title", task.Topic),
                new XElement("notes", task.Work))))).Save(temp);
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
            Tasks = next;
        }
    }

    static class ExcelSync
    {
        public static void Write(ReviewPlan plan, ReviewTask task, bool done)
        {
            var com = new Stack<object>();
            dynamic excel = null;
            dynamic book = null;
            bool ownsExcel = false;
            bool ownsBook = false;
            try
            {
                // A saved workbook already open in this Excel session can be updated in place.
                try { excel = Track(com, Marshal.GetActiveObject("Excel.Application")); }
                catch (COMException) { }
                if (excel != null)
                {
                    dynamic openBooks = Track(com, excel.Workbooks);
                    int count = openBooks.Count;
                    for (int i = 1; i <= count; i++)
                    {
                        dynamic candidate = Track(com, openBooks.Item[i]);
                        if (string.Equals((string)candidate.FullName, plan.Path, StringComparison.OrdinalIgnoreCase))
                        {
                            book = candidate;
                            break;
                        }
                    }
                }
                if (book == null)
                {
                    Type excelType = Type.GetTypeFromProgID("Excel.Application");
                    if (excelType == null)
                        throw new InvalidOperationException("写回任务需要安装桌面版 Microsoft Excel。");
                    excel = Track(com, Activator.CreateInstance(excelType));
                    ownsExcel = true;
                    excel.DisplayAlerts = false;
                    excel.AutomationSecurity = 3;
                    excel.EnableEvents = false;
                    dynamic files = Track(com, excel.Workbooks);
                    book = Track(com, files.Open(plan.Path, UpdateLinks: 0, ReadOnly: false,
                        IgnoreReadOnlyRecommended: true, Notify: false, AddToMru: false));
                    ownsBook = true;
                }

                if ((bool)book.ReadOnly)
                    throw new InvalidOperationException("工作簿被占用或以只读方式打开。关闭占用后可以重试。");
                if (!ownsBook && !(bool)book.Saved)
                    throw new InvalidOperationException("Excel 有未保存的修改。保存工作簿后可以重试。");

                dynamic sheets = Track(com, book.Worksheets);
                dynamic sheet = Track(com, sheets.Item[ReviewPlan.SheetName]);
                dynamic row = Track(com, sheet.Range["A" + task.Row, "G" + task.Row]);
                var values = (object[,])row.Value2;
                DateTime actualDate;
                int? amount;
                if (!ReviewPlan.TryDate(Text(values[1, 1]), (bool)book.Date1904, out actualDate) ||
                    actualDate != task.Date || Text(values[1, 4]) != Text(task.Topic) ||
                    Text(values[1, 5]) != Text(task.Work) || Text(values[1, 6]) != Text(task.Check) ||
                    !ReviewPlan.TryAmount(Text(values[1, 3]), out amount) || amount != task.Amount || !task.CanCheck)
                    throw new InvalidOperationException("表中的任务已更改，请核对刷新后的日程再勾选。");

                dynamic status = Track(com, sheet.Range["G" + task.Row]);
                object original = status.Value2;
                string previous = Text(original);
                if ((bool)status.HasFormula || (previous != "" && previous != ReviewPlan.OpenMark && previous != ReviewPlan.DoneMark))
                    throw new InvalidOperationException("该完成单元格的内容已更改，请检查表格。");
                string target = done ? ReviewPlan.DoneMark : ReviewPlan.OpenMark;
                if (previous == target)
                    return;
                try
                {
                    status.Value2 = target;
                    sheet.Calculate();
                    book.Save();
                }
                catch (COMException)
                {
                    if (!ownsBook)
                    {
                        status.Value2 = original;
                        sheet.Calculate();
                    }
                    throw;
                }
            }
            finally
            {
                if (ownsBook)
                    CleanUp(() => book.Close(false));
                if (ownsExcel)
                    CleanUp(() => excel.Quit());
                while (com.Count > 0)
                    Marshal.ReleaseComObject(com.Pop());
            }
        }

        static object Track(Stack<object> stack, object reference)
        {
            stack.Push(reference);
            return reference;
        }

        static string Text(object value)
        {
            return (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "").Trim()
                .Replace("\r\n", "\n").Replace('\r', '\n');
        }

        static void CleanUp(Action operation)
        {
            try { operation(); }
            catch (COMException) { }
        }
    }
}

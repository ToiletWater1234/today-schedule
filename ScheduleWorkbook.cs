using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace ReviewWidget
{
    static class ScheduleWorkbook
    {
        static readonly XNamespace Sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace Package = "http://schemas.openxmlformats.org/package/2006/relationships";

        static string Worksheet(ZipArchive file, string name, out bool date1904)
        {
            var book = ReviewPlan.ReadPart(file, "xl/workbook.xml");
            var properties = book.Root.Element(Sheet + "workbookPr");
            string epoch = properties == null ? null : (string)properties.Attribute("date1904");
            date1904 = epoch == "1" || epoch == "true";
            var sheet = book.Root.Element(Sheet + "sheets").Elements(Sheet + "sheet")
                .FirstOrDefault(entry => (string)entry.Attribute("name") == name);
            if (sheet == null) throw new InvalidDataException("缺少工作表「" + name + "」。");
            var links = ReviewPlan.ReadPart(file, "xl/_rels/workbook.xml.rels");
            var relation = links.Root.Elements(Package + "Relationship").First(entry =>
                (string)entry.Attribute("Id") == (string)sheet.Attribute(Rel + "id"));
            return Uri.UnescapeDataString(new Uri(new Uri("https://xlsx.local/xl/workbook.xml"),
                (string)relation.Attribute("Target")).AbsolutePath.TrimStart('/'));
        }

        public static List<string[]> Read(string path, string sheetName, string[] header, out bool date1904)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var file = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                var sheet = ReviewPlan.ReadPart(file, Worksheet(file, sheetName, out date1904));
                var strings = file.GetEntry("xl/sharedStrings.xml") == null ? new string[0] :
                    ReviewPlan.ReadPart(file, "xl/sharedStrings.xml").Root.Elements(Sheet + "si").Select(ReviewPlan.StringText).ToArray();
                var result = new List<string[]>();
                bool found = false;
                foreach (var row in sheet.Root.Element(Sheet + "sheetData").Elements(Sheet + "row"))
                {
                    var cells = Enumerable.Repeat("", header.Length).ToArray();
                    foreach (var cell in row.Elements(Sheet + "c"))
                    {
                        string address = (string)cell.Attribute("r") ?? "";
                        int index = address.Length >= 2 && char.IsDigit(address[1]) ? address[0] - 'A' : -1;
                        if (index >= 0 && index < cells.Length) cells[index] = ReviewPlan.CellValue(cell, strings).Trim();
                    }
                    if (!found) found = cells.SequenceEqual(header);
                    else if (cells.Any(value => value.Length > 0)) result.Add(cells);
                }
                if (!found) throw new InvalidDataException("表头应为「" + string.Join("、", header) + "」。");
                return result;
            }
        }

        public static void Write(string template, string sheetName, string path, int afterRow, string course, string[][] rows)
        {
            using (var data = new MemoryStream())
            {
                using (var original = typeof(Widget).Assembly.GetManifestResourceStream(template))
                {
                    if (original == null) throw new InvalidOperationException("内置模板不存在。");
                    original.CopyTo(data);
                }
                data.Position = 0;
                using (var file = new ZipArchive(data, ZipArchiveMode.Update, true))
                {
                    bool date1904;
                    string sheetPath = Worksheet(file, sheetName, out date1904);
                    var sheet = ReviewPlan.ReadPart(file, sheetPath);
                    var table = sheet.Root.Element(Sheet + "sheetData");
                    var example = table.Elements(Sheet + "row").FirstOrDefault(row => (int)row.Attribute("r") > afterRow);
                    var styles = example == null ? new string[0] :
                        example.Elements(Sheet + "c").Take(8).Select(cell => (string)cell.Attribute("s")).ToArray();
                    table.Elements(Sheet + "row").Where(row => (int)row.Attribute("r") > afterRow).Remove();
                    if (course != null)
                    {
                        var row = table.Elements(Sheet + "row").Single(entry => (int)entry.Attribute("r") == 2);
                        var old = row.Elements(Sheet + "c").FirstOrDefault(cell => (string)cell.Attribute("r") == "B2");
                        row.Elements(Sheet + "c").Where(cell => (string)cell.Attribute("r") == "B2").Remove();
                        row.Elements(Sheet + "c").First().AddAfterSelf(Cell(2, 1, course, old == null ? null : (string)old.Attribute("s")));
                    }
                    for (int i = 0; i < rows.Length; i++)
                    {
                        int number = i + afterRow + 1;
                        table.Add(new XElement(Sheet + "row", new XAttribute("r", number),
                            example == null ? null : example.Attributes().Where(attribute => attribute.Name.LocalName != "r"),
                            rows[i].Select((value, column) => Cell(number, column, value, styles.ElementAtOrDefault(column)))));
                    }
                    var dimension = sheet.Root.Element(Sheet + "dimension");
                    if (dimension != null && rows.Length > 0)
                        dimension.SetAttributeValue("ref", "A1:" + (char)('A' + rows[0].Length - 1) + (afterRow + rows.Length));
                    file.GetEntry(sheetPath).Delete();
                    using (var output = file.CreateEntry(sheetPath).Open()) sheet.Save(output);
                }
                File.WriteAllBytes(path, data.ToArray());
            }
        }

        static XElement Cell(int row, int column, string value, string style)
        {
            return new XElement(Sheet + "c", new XAttribute("r", ((char)('A' + column)).ToString() + row.ToString(CultureInfo.InvariantCulture)),
                style == null ? null : new XAttribute("s", style), new XAttribute("t", "inlineStr"), new XElement(Sheet + "is", new XElement(Sheet + "t",
                    new XAttribute(XNamespace.Xml + "space", "preserve"), value ?? "")));
        }
    }
}

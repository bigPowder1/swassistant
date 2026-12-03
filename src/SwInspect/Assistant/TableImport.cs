using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace SwInspect.Assistant
{
    // Reads a spreadsheet the user already has (.xlsx or .csv) into rows of cell text, so its columns can be
    // mapped onto the parameter sheet. No Excel needed. Formulas come in as their last calculated value.
    public static class TableImport
    {
        public sealed class Table
        {
            public string Name;
            public List<List<string>> Rows = new List<List<string>>();
        }

        public static List<Table> Read(string fileName, byte[] data)
        {
            string ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
            if (ext == ".csv" || ext == ".txt")
                return new List<Table> { Csv(Path.GetFileNameWithoutExtension(fileName), Encoding.UTF8.GetString(data)) };
            if (ext == ".xlsx" || ext == ".xlsm")
                return Xlsx(data);
            throw new InvalidOperationException($"Can't read {ext} files; use .xlsx or .csv. (Older .xls files can be saved as .xlsx from Excel.)");
        }

        static Table Csv(string name, string text)
        {
            var t = new Table { Name = name };
            char sep = text.Split('\n').FirstOrDefault()?.Count(c => c == ';') > text.Split('\n').FirstOrDefault()?.Count(c => c == ',') ? ';' : ',';
            foreach (var line in text.Replace("\r", "").Split('\n'))
            {
                if (line.Length == 0) continue;
                var cells = new List<string>();
                var cur = new StringBuilder();
                bool quoted = false;
                for (int i = 0; i < line.Length; i++)
                {
                    char c = line[i];
                    if (quoted)
                    {
                        if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                        else if (c == '"') quoted = false;
                        else cur.Append(c);
                    }
                    else if (c == '"') quoted = true;
                    else if (c == sep) { cells.Add(cur.ToString()); cur.Clear(); }
                    else cur.Append(c);
                }
                cells.Add(cur.ToString());
                t.Rows.Add(cells);
            }
            return t;
        }

        static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        static readonly XNamespace Pkg = "http://schemas.openxmlformats.org/package/2006/relationships";

        static List<Table> Xlsx(byte[] data)
        {
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            {
                XDocument Load(string path)
                {
                    var e = zip.GetEntry(path);
                    if (e == null) return null;
                    using (var s = e.Open()) return XDocument.Load(s);
                }

                var shared = Load("xl/sharedStrings.xml")?.Root.Elements(S + "si")
                    .Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList() ?? new List<string>();
                var rels = Load("xl/_rels/workbook.xml.rels")?.Root.Elements(Pkg + "Relationship")
                    .ToDictionary(r => (string)r.Attribute("Id"), r => (string)r.Attribute("Target")) ?? new Dictionary<string, string>();
                var tables = new List<Table>();
                foreach (var sheet in Load("xl/workbook.xml").Root.Element(S + "sheets").Elements(S + "sheet"))
                {
                    if (!rels.TryGetValue((string)sheet.Attribute(R + "id"), out string target)) continue;
                    target = target.TrimStart('/');
                    var doc = Load(target.StartsWith("xl/") ? target : "xl/" + target);
                    if (doc == null) continue;
                    var table = new Table { Name = (string)sheet.Attribute("name") };
                    foreach (var row in doc.Descendants(S + "row"))
                    {
                        var cells = new List<string>();
                        foreach (var c in row.Elements(S + "c"))
                        {
                            int col = Column((string)c.Attribute("r"));
                            while (cells.Count < col) cells.Add("");
                            string type = (string)c.Attribute("t"), v = c.Element(S + "v")?.Value;
                            string text = type == "s" && int.TryParse(v, out int idx) && idx < shared.Count ? shared[idx]
                                : type == "inlineStr" ? string.Concat(c.Descendants(S + "t").Select(t => t.Value))
                                : v ?? "";
                            cells.Add(text);
                        }
                        int rowIndex = (int?)row.Attribute("r") ?? table.Rows.Count + 1;
                        while (table.Rows.Count < rowIndex - 1) table.Rows.Add(new List<string>());
                        table.Rows.Add(cells);
                    }
                    tables.Add(table);
                }
                return tables;
            }
        }

        // "C7" -> 2 (zero-based column).
        static int Column(string cellRef)
        {
            var letters = Regex.Match(cellRef ?? "A", "^[A-Z]+").Value;
            int n = 0;
            foreach (char ch in letters) n = n * 26 + (ch - 'A' + 1);
            return Math.Max(0, n - 1);
        }
    }
}

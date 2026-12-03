using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace SwInspect.Assistant
{
    // The parameter sheet: what used to live in Trailer_Parameters.xlsx. Each row is a named design
    // parameter linked to where it lives in the model (a dimension, a global variable,
    // or just a value typed in), with bounds; rules are the design intent in plain words, optionally with
    // a formula the sheet can check.
    public sealed class Sheet
    {
        public string Model, ModelPath;
        public List<SheetRow> Rows = new List<SheetRow>();
        public List<SheetRule> Rules = new List<SheetRule>();
        public List<Datum> Datums = new List<Datum>();
        public DateTime Updated = DateTime.Now;

        public Datum Datum(string key) => Datums.FirstOrDefault(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        public SheetRow Row(string key) => Rows.FirstOrDefault(r => r.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
    }

    public sealed class SheetRow
    {
        public string Key, Label, Group, Description;
        public string Unit = "mm";
        // input: the user (or AI) changes it; derived: computed by Formula; fixed: must not change.
        public string Role = "input";
        // dimension (Ref = scan dimension id), global (Ref = global variable name),
        // measure (Ref = "DatumA|DatumB": the distance between two datums, read from the model), manual.
        public string Source = "manual";
        public string Ref, Formula;
        public double? Min, Max, Value;
    }

    public sealed class SheetRule
    {
        public string Id, Text, Formula;
    }

    // A row's live state and the outcome of each rule, for the sheet as it is or with proposed values.
    public sealed class SheetState
    {
        public List<RowState> Rows = new List<RowState>();
        public List<RuleState> Rules = new List<RuleState>();
        public bool HasErrors => Rows.Any(r => r.Status == "error") || Rules.Any(r => r.Status == "error");
    }

    public sealed class RowState
    {
        public string Key, Status, Message;   // ok | warning | error | unlinked
        public double? Value, Current;
    }

    public sealed class RuleState
    {
        public string Id, Status, Message;    // pass | error (broken) | note (no formula) | invalid
        public double? Value;
    }

    public static class Sheets
    {
        public static string Folder
        {
            get
            {
                string dir = Path.Combine(AppFolders.Data, "sheets");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string FileFor(string modelPath)
        {
            string name = Path.GetFileNameWithoutExtension(modelPath ?? "untitled");
            foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            using (var sha = SHA1.Create())
            {
                var hash = sha.ComputeHash(Encoding.UTF8.GetBytes((modelPath ?? "").ToLowerInvariant()));
                return Path.Combine(Folder, $"{name}-{BitConverter.ToString(hash, 0, 4).Replace("-", "").ToLowerInvariant()}.json");
            }
        }

        public static Sheet Load(string modelPath)
        {
            string file = FileFor(modelPath);
            if (!File.Exists(file)) return null;
            return JsonConvert.DeserializeObject<Sheet>(File.ReadAllText(file));
        }

        public static void Save(Sheet sheet)
        {
            sheet.Updated = DateTime.Now;
            string file = FileFor(sheet.ModelPath);
            // Keep the previous version, so a bad AI edit can be undone.
            if (File.Exists(file)) File.Copy(file, file + ".bak", true);
            File.WriteAllText(file, JsonConvert.SerializeObject(sheet, Formatting.Indented));
        }

        // What "Undo sheet edit" would change, in a few words ("added Overall mast length"), or null when there is
        // nothing to undo. Undo swaps the sheet with its previous copy, so this compares the two.
        public static string UndoSummary(Sheet current)
        {
            string file = FileFor(current.ModelPath) + ".bak";
            if (!File.Exists(file)) return null;
            Sheet prev;
            try { prev = JsonConvert.DeserializeObject<Sheet>(File.ReadAllText(file)); } catch { return null; }
            if (prev == null) return null;
            string Json(object o) => JsonConvert.SerializeObject(o);
            var parts = new List<string>();
            foreach (var r in current.Rows.Where(r => prev.Row(r.Key) == null)) parts.Add($"added {r.Label}");
            foreach (var r in prev.Rows.Where(r => current.Row(r.Key) == null)) parts.Add($"removed {r.Label}");
            foreach (var r in current.Rows.Where(r => prev.Row(r.Key) != null && Json(prev.Row(r.Key)) != Json(r))) parts.Add($"edited {r.Label}");
            int rulesAdded = current.Rules.Count(r => !prev.Rules.Any(x => x.Id == r.Id));
            int rulesRemoved = prev.Rules.Count(r => !current.Rules.Any(x => x.Id == r.Id));
            if (rulesAdded > 0) parts.Add(rulesAdded == 1 ? "added a rule" : $"added {rulesAdded} rules");
            if (rulesRemoved > 0) parts.Add(rulesRemoved == 1 ? "removed a rule" : $"removed {rulesRemoved} rules");
            if (Json(current.Datums) != Json(prev.Datums)) parts.Add("changed the datums");
            if (parts.Count == 0) return null;
            return parts.Count <= 2 ? string.Join(" and ", parts) : $"{parts[0]} and {parts.Count - 1} more changes";
        }

        public static Sheet Undo(string modelPath)
        {
            string file = FileFor(modelPath);
            if (!File.Exists(file + ".bak")) return null;
            string current = File.ReadAllText(file);
            File.Copy(file + ".bak", file, true);
            File.WriteAllText(file + ".bak", current);
            return Load(modelPath);
        }

        // Current values and checks. overrides: proposed values by row key.
        public static SheetState Evaluate(Sheet sheet, ModelScan scan, IDictionary<string, double> overrides = null)
        {
            var state = new SheetState();
            var values = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
            var current = new Dictionary<string, double?>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in sheet.Rows.Where(r => r.Role != "derived"))
            {
                current[r.Key] = CurrentValue(r, scan);
                values[r.Key] = overrides != null && overrides.TryGetValue(r.Key, out double o) ? o : current[r.Key];
            }

            // Derived rows, in whatever order they depend on each other.
            var derived = sheet.Rows.Where(r => r.Role == "derived").ToList();
            var errors = new Dictionary<string, string>();
            for (int pass = 0; pass <= derived.Count; pass++)
                foreach (var r in derived)
                {
                    try { values[r.Key] = Expr.Eval(r.Formula, k => values.TryGetValue(k, out var v) ? v : null); errors.Remove(r.Key); }
                    catch (Exception ex) { values[r.Key] = null; errors[r.Key] = ex.Message; }
                }

            foreach (var r in sheet.Rows)
            {
                var s = new RowState { Key = r.Key, Value = values.TryGetValue(r.Key, out var v) ? v : null, Current = current.TryGetValue(r.Key, out var c) ? c : null, Status = "ok" };
                if (r.Role == "derived" && errors.TryGetValue(r.Key, out string err)) { s.Status = "error"; s.Message = err; }
                else if (s.Value == null) { s.Status = "unlinked"; s.Message = r.Source == "dimension" ? $"{r.Ref} isn't in the model any more." : r.Source == "measure" ? "Not measured yet (or a datum is gone)." : "No value yet."; }
                else if (r.Min.HasValue && s.Value < r.Min - 1e-9) { s.Status = "error"; s.Message = $"{r.Label} is {s.Value:0.##} {r.Unit}, below its {r.Min:0.##} {r.Unit} minimum."; }
                else if (r.Max.HasValue && s.Value > r.Max + 1e-9) { s.Status = "error"; s.Message = $"{r.Label} is {s.Value:0.##} {r.Unit}, above its {r.Max:0.##} {r.Unit} maximum."; }
                else if (r.Role == "fixed" && s.Current.HasValue && Math.Abs(s.Value.Value - s.Current.Value) > 1e-6) { s.Status = "error"; s.Message = $"{r.Label} is fixed and must stay at {s.Current:0.##} {r.Unit}."; }
                state.Rows.Add(s);
            }

            foreach (var rule in sheet.Rules)
            {
                var s = new RuleState { Id = rule.Id };
                if (string.IsNullOrWhiteSpace(rule.Formula)) { s.Status = "note"; state.Rules.Add(s); continue; }
                try
                {
                    s.Value = Expr.Eval(rule.Formula, k => values.TryGetValue(k, out var x) ? x : null);
                    s.Status = s.Value != 0 ? "pass" : "error";
                    if (s.Status == "error") s.Message = $"Broken: {rule.Text}";
                }
                catch (Exception ex) { s.Status = "invalid"; s.Message = ex.Message; }
                state.Rules.Add(s);
            }
            return state;
        }

        static double? CurrentValue(SheetRow r, ModelScan scan)
        {
            switch (r.Source)
            {
                case "dimension": return scan?.Find(r.Ref)?.Value;
                case "global":
                    var eq = scan?.Equations.FirstOrDefault(e => e.Global && string.Equals(e.Name, r.Ref, StringComparison.OrdinalIgnoreCase));
                    return eq?.Value;
                default: return r.Value;
            }
        }
    }

    public static class AppFolders
    {
        // The release version (Directory.Build.props), e.g. "0.1.0-beta.1".
        public static string Version =>
            ((System.Reflection.AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(typeof(AppFolders).Assembly, typeof(System.Reflection.AssemblyInformationalVersionAttribute)))?.InformationalVersion?.Split('+')[0] ?? "dev";

        public static string Data
        {
            get
            {
                string dir = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData), "SwAssistant");
                Directory.CreateDirectory(dir);
                return dir;
            }
        }
    }
}

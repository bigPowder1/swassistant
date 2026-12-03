using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SwInspect.Assistant
{
    // A small expression language for parameter-sheet rules:
    //   numbers, parameter keys, + - * / ^, parentheses, min() max() abs() round() sqrt(),
    //   comparisons < <= > >= == != (giving 1 or 0), and/or.
    // "Key = expression" defines a derived parameter; anything else is a check that must come out true.
    public static class Expr
    {
        public static double Eval(string text, Func<string, double?> lookup)
        {
            var p = new Parser(text, lookup);
            double v = p.Or();
            p.End();
            return v;
        }

        // The parameter keys an expression uses.
        public static List<string> Names(string text)
        {
            var names = new List<string>();
            try { new Parser(text, k => { names.Add(k); return 1; }).Or(); } catch { }
            return names.Distinct().ToList();
        }

        // "Key = expr" -> (Key, expr); otherwise null.
        public static (string Key, string Body)? Definition(string text)
        {
            int i = text.IndexOf('=');
            if (i <= 0 || i + 1 >= text.Length || "<>!=".Contains(text[i - 1]) || text[i + 1] == '=')
                return null;
            string key = text.Substring(0, i).Trim();
            return IsIdentifier(key) ? (key, text.Substring(i + 1).Trim()) : ((string, string)?)null;
        }

        static bool IsIdentifier(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_');

        sealed class Parser
        {
            readonly string s;
            readonly Func<string, double?> lookup;
            int i;

            public Parser(string s, Func<string, double?> lookup) { this.s = s ?? ""; this.lookup = lookup; }

            void Skip() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
            bool Eat(string tok)
            {
                Skip();
                if (string.CompareOrdinal(s, i, tok, 0, tok.Length) != 0) return false;
                // "and"/"or" must be whole words.
                if (char.IsLetter(tok[0]) && i + tok.Length < s.Length && char.IsLetterOrDigit(s[i + tok.Length])) return false;
                i += tok.Length;
                return true;
            }
            public void End() { Skip(); if (i < s.Length) throw Error($"unexpected '{s.Substring(i)}'"); }
            FormatException Error(string msg) => new FormatException($"Can't read \"{s}\": {msg}.");

            public double Or() { double v = And(); while (Eat("or")) { double r = And(); v = (v != 0 || r != 0) ? 1 : 0; } return v; }
            double And() { double v = Compare(); while (Eat("and")) { double r = Compare(); v = (v != 0 && r != 0) ? 1 : 0; } return v; }

            double Compare()
            {
                double v = Sum();
                const double tol = 1e-9;
                if (Eat("<=")) return v <= Sum() + tol ? 1 : 0;
                if (Eat(">=")) return v >= Sum() - tol ? 1 : 0;
                if (Eat("==")) return Math.Abs(v - Sum()) <= 1e-6 ? 1 : 0;
                if (Eat("!=")) return Math.Abs(v - Sum()) > 1e-6 ? 1 : 0;
                if (Eat("<")) return v < Sum() ? 1 : 0;
                if (Eat(">")) return v > Sum() ? 1 : 0;
                return v;
            }

            double Sum()
            {
                double v = Product();
                while (true)
                {
                    if (Eat("+")) v += Product();
                    else if (Eat("-")) v -= Product();
                    else return v;
                }
            }

            double Product()
            {
                double v = Power();
                while (true)
                {
                    if (Eat("*")) v *= Power();
                    else if (Eat("/")) v /= Power();
                    else return v;
                }
            }

            double Power()
            {
                double v = Unary();
                return Eat("^") ? Math.Pow(v, Power()) : v;
            }

            double Unary()
            {
                if (Eat("-")) return -Unary();
                if (Eat("+")) return Unary();
                return Atom();
            }

            double Atom()
            {
                Skip();
                if (Eat("("))
                {
                    double v = Or();
                    if (!Eat(")")) throw Error("missing ')'");
                    return v;
                }
                int start = i;
                if (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.'))
                {
                    while (i < s.Length && (char.IsDigit(s[i]) || s[i] == '.')) i++;
                    if (i < s.Length && (s[i] == 'e' || s[i] == 'E') && i + 1 < s.Length && (char.IsDigit(s[i + 1]) || s[i + 1] == '-'))
                    {
                        i += 2;
                        while (i < s.Length && char.IsDigit(s[i])) i++;
                    }
                    return double.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
                }
                if (i < s.Length && (char.IsLetter(s[i]) || s[i] == '_'))
                {
                    while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                    string name = s.Substring(start, i - start);
                    if (Eat("("))
                    {
                        var args = new List<double>();
                        if (!Eat(")"))
                        {
                            do args.Add(Or()); while (Eat(","));
                            if (!Eat(")")) throw Error("missing ')'");
                        }
                        return Call(name, args);
                    }
                    return lookup(name) ?? throw Error($"no parameter called '{name}'");
                }
                throw Error(i < s.Length ? $"unexpected '{s[i]}'" : "it ends too soon");
            }

            double Call(string name, List<double> a)
            {
                switch (name.ToLowerInvariant())
                {
                    case "min" when a.Count > 0: return a.Min();
                    case "max" when a.Count > 0: return a.Max();
                    case "abs" when a.Count == 1: return Math.Abs(a[0]);
                    case "sqrt" when a.Count == 1: return Math.Sqrt(a[0]);
                    case "round" when a.Count == 1: return Math.Round(a[0]);
                    case "round" when a.Count == 2: return Math.Round(a[0], (int)a[1]);
                    case "floor" when a.Count == 1: return Math.Floor(a[0]);
                    case "ceil" when a.Count == 1: return Math.Ceiling(a[0]);
                    default: throw Error($"unknown function {name}() with {a.Count} argument(s)");
                }
            }
        }
    }
}

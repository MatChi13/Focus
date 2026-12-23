using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Focus
{
    // The numeric values are persisted in settings.json.
    internal enum Mode { Local, Wiki, Web, Fast, Balance, GigaChat, Gemini, Claude, DeepSeek, OpenRouter }

    internal sealed class Answer
    {
        internal string Text, Engine, Headline, WebNote;
        internal bool SuppressMarker, Retried, RetryUsedSources;
        internal List<Rectangle> Boxes = new List<Rectangle>();
        internal List<Uri> Links = new List<Uri>();
        internal List<Pick> Picks = new List<Pick>();

        internal void Link(string url)
        {
            Uri link;
            if (Uri.TryCreate(url, UriKind.Absolute, out link) && link.Scheme == "https" &&
                link.UserInfo == "" && !Links.Contains(link)) Links.Add(link);
        }
    }

    internal sealed class Pick
    {
        internal string Text;
        internal Rectangle Hint;
    }

    internal static class Matching
    {
        // Windows OCR may confuse Cyrillic letters with their Latin lookalikes.
        private static string Normalize(string s)
        {
            const string rus = "авсенкмортхуё";
            const string latin = "abcehkmoptxyе";
            StringBuilder result = new StringBuilder();
            foreach (char c in s.ToLowerInvariant().Replace('ё','е').Replace('−','-'))
            {
                int i = rus.IndexOf(c);
                if (i >= 0) result.Append(latin[i]);
                else if (char.IsLetterOrDigit(c) || "+-=/%×<>".Contains(c)) result.Append(c);
                else if ((c == ',' || c == '.') && result.Length > 0 &&
                    char.IsDigit(result[result.Length-1])) result.Append('.');
            }
            return result.ToString().TrimEnd('.');
        }

        internal static string Unlabel(string s)
        {
            return Regex.Replace(s.Trim(), @"^(?:[○◯●•□✓☐☑]\s*)?(?:\(?[a-zа-я0-9][\)\.:]\s+|[oо]\s+)?",
                "", RegexOptions.IgnoreCase);
        }

        internal static Rectangle Find(Pick pick, List<Line> lines, bool strict=false)
        {
            string wanted = Normalize(Unlabel(pick.Text));
            if (wanted.Length == 0) return strict ? Rectangle.Empty : pick.Hint;
            List<Rectangle> hits = new List<Rectangle>();
            foreach (Line l in lines)
            {
                if (Normalize(l.Text) == wanted || Normalize(Unlabel(l.Text)) == wanted)
                    hits.Add(l.Box);
            }
            if (strict) return hits.Count==1 ? hits[0] : Rectangle.Empty;
            if (hits.Count == 0)
            {
                // Horizontal choices often come back as one OCR line.
                foreach (var l in lines.Where(l => l.Words != null))
                {
                    for (int i=0; i<l.Words.Count; i++)
                    {
                        string txt = "";
                        Rectangle r = l.Words[i].Box;
                        for (int j=i; j<l.Words.Count && j<i+18; j++)
                        {
                            txt += l.Words[j].Text;
                            r = Rectangle.Union(r, l.Words[j].Box);
                            string current = Normalize(txt);
                            if (current == wanted) { hits.Add(r); break; }
                            if (current.Length > wanted.Length) break;
                        }
                    }
                }
            }
            if (hits.Count == 0) return pick.Hint;
            if (hits.Count == 1) return hits[0];
            if (pick.Hint.IsEmpty) return Rectangle.Empty;
            return hits.OrderBy(r => Math.Pow(r.Top + r.Height/2 - pick.Hint.Top - pick.Hint.Height/2,2)
                + Math.Pow(r.Left + r.Width/2 - pick.Hint.Left - pick.Hint.Width/2,2)).First();
        }

        // A date range, an option containing a formula or an isolated part of
        // a longer question must not short-circuit the model.
        internal static Answer SimpleQuestion(List<Line> lines)
        {
            if (lines.Count==0) return null;
            string question=lines[0].Text.Trim();
            if (!Regex.IsMatch(question,@"^(сколько|вычислите|решите|what is)\b|[=?]$",RegexOptions.IgnoreCase))
                return null;
            if (lines.Skip(1).Any(l=>!Regex.IsMatch(Unlabel(l.Text),@"^[-−]?\d{1,14}([.,]\d{1,8})?$")))
                return null;
            var result=Calculate(lines);
            if (result==null || (lines.Count>1 && (lines.Count<3 || result.Boxes.Count!=1))) return null;
            result.Engine="Баланс · локально";
            return result;
        }

        internal static Answer Calculate(List<Line> lines)
        {
            for (int i = 0; i < Math.Min(5,lines.Count); i++)
            {
                var str = lines[i].Text.Trim().Replace('−','-').Replace('–','-').Replace('—','-');
                Match m = Regex.Match(str, @"^(?:(?:сколько будет|сколько|вычислите|решите|what is)\s*[:?]?\s*)?(-?\d{1,8}(?:[.,]\d{1,5})?)\s*([+*/:×хx÷-])\s*(-?\d{1,8}(?:[.,]\d{1,5})?)\s*=?\s*\??$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                decimal x = Number(m.Groups[1].Value), y = Number(m.Groups[3].Value);
                string op = m.Groups[2].Value;
                decimal value;
                switch (op)
                {
                    case "+": value = x+y; break;
                    case "-": value = x-y; break;
                    case "/": case ":": case "÷":
                        if (y==0) return new Answer { Text="Делить на ноль нельзя.", Engine="Вычисление" };
                        value = x/y; op = "÷"; break;
                    default: value = x*y; op = "×"; break;
                }
                var a = new Answer { Text = string.Format(CultureInfo.GetCultureInfo("ru-RU"), "{0} {1} {2} = {3:G29}", x, op, y,value), Engine="Вычисление" };
                var hits = new List<Rectangle>();
                foreach (var l in lines.Skip(i+1))
                {
                    string t = Unlabel(l.Text).Trim().Replace('−','-');
                    if (Regex.IsMatch(t,@"^-?\d{1,14}(?:[.,]\d{1,8})?$") && Number(t)==value)
                        hits.Add(l.Box);
                }
                if (hits.Count == 1) a.Boxes.Add(hits[0]);
                return a;
            }
            return null;
        }

        private static decimal Number(string text)
        {
            return decimal.Parse(text.Replace(',','.'), CultureInfo.InvariantCulture);
        }
    }
}


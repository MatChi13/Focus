using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Focus
{
    internal sealed partial class Quiz
    {
        // This is also a privacy boundary: a plain question, numbers and a
        // single equality do not qualify for the optional Gemini image path.
        internal static bool ComplexFormula(string question)
        {
            string q=question??"";
            if (Regex.IsMatch(q,@"[∫∬∭∑∏∂∇]\s*[\p{L}\d(₀-₉⁰¹²³⁴-⁹]",Ignore)) return true;
            if (!Regex.IsMatch(q,@"\b(?:предел(?:а|ом|ы|у)?|интеграл\w*|производн\w*|сходимост\w*|lim|integral|limit)\b",Ignore)) return false;
            if (Regex.IsMatch(q,@"\bпредел\s*\([^\r\n)]{1,100}[-+−—][^\r\n)]*\)\s*[/1].{0,14}\bпри\s+[xхпn]\s*[-—–→]?\s*[оo0]\b",Ignore)) return true;
            return Regex.IsMatch(q,@"[∞²³⁰⁴-⁹₀-₉^∫]|\b[nпxхt]\s*(?:→|[-—–])\s*(?:[oо0]{2}|\d)|[fƒ]\s*\d+\s*[a-zа-я]|\)\s*d\s*[xyхt]\b",Ignore) ||
                Regex.IsMatch(q,@"\bинтеграл\w*\s+от\s+[оo0\d]+\s+до\s+[оo0]{2}\s+функци\w*\s+.*[/\(]",Ignore) ||
                Regex.IsMatch(q,@"[/)]\s*[xхnп]\d\b.*\bпри\s+[xхnп]\s*[-—–→]\s*[оo]\b",Ignore);
        }

        internal static bool NeedsFormulaImage(List<Line> lines)
        {
            var quiz=Extract(lines);
            if (quiz!=null) return ComplexFormula(quiz.Question);
            var first=lines.OrderBy(l=>l.Box.Top).Take(5).Select(l=>l.Text);
            return ComplexFormula(string.Join(" ",first).Split('?')[0]);
        }

        internal Answer CheckMath()
        {
            string q=Regex.Replace(Readable(Question).ToLowerInvariant().Replace('ё','е'),@"\s+"," ").Trim();
            if (Regex.IsMatch(q,@"\b(?:не|кроме|исключ\w*|ошибоч\w*|неверн\w*|или)\b")) return null;
            return ExpectedCost(q) ?? Nullity(q) ?? Jordan(q) ?? Singular(q) ?? ShiftedDeterminant(q);
        }

        private Answer Calculated(Line row,string value,string explanation)
        {
            var a=Solved(row,explanation,false);
            a.Headline=value;
            string label=Regex.IsMatch(row.Text,@"^[a-zа-я][.):]\s",Ignore)
                ?row.Text.Substring(0,1).ToUpperInvariant():(Options.IndexOf(row)+1).ToString();
            a.Text="Вариант "+label+" — "+value+"\n"+explanation;
            return a;
        }

        private static string Amount(decimal v)
        {
            return v.ToString("G29",CultureInfo.GetCultureInfo("ru-RU"));
        }

        // Two mandatory independent tests. The second cost is incurred only on
        // success of the first. Match BOTH the permutation and the expected cost.
        private Answer ExpectedCost(string q)
        {
            if (!Regex.IsMatch(q,@"\b(?:две|2) независимые проверки\b") ||
                !Regex.IsMatch(q,@"после (?:провала|неудачи) проект (?:закрывают|останавливают)") ||
                !Regex.IsMatch(q,@"минимизир\w* ожидаемые (?:затраты|расходы)") ||
                Regex.IsMatch(q,@"(?<!без )дисконт|дополнител|возврат|параллельн|штраф|скидк")) return null;
            var stages=Regex.Matches(q,@"\b([аaбb]) стоит (\d{1,7}(?:[.,]\d{1,3})?) (млн|тыс|руб)\.? и проходит с вероятностью (\d{1,3}(?:[.,]\d{1,5})?)(\s*%)?");
            if (stages.Count!=2 || stages[0].Groups[3].Value!=stages[1].Groups[3].Value ||
                Regex.Matches(q,@"\d+(?:[.,]\d+)?").Count!=4+(q.Contains("2 независимые")?1:0)) return null;
            Func<string,string> label=s=>s.Replace('a','а');
            Func<string,decimal> number=s=>decimal.Parse(s.Replace(',','.'),CultureInfo.InvariantCulture);
            var tests=stages.Cast<Match>().Select(m=>new {
                Name=label(m.Groups[1].Value), Cost=number(m.Groups[2].Value),
                P=number(m.Groups[4].Value)/(m.Groups[5].Success?100:1)
            }).ToArray();
            if (tests[0].Name==tests[1].Name || tests.Any(t=>t.P>1 || t.Cost<=0)) return null;
            string unit=stages[0].Groups[3].Value;
            decimal ab=tests[0].Cost+tests[0].P*tests[1].Cost,ba=tests[1].Cost+tests[1].P*tests[0].Cost;
            if (ab==ba) return null;
            var first=tests[ab<ba?0:1];
            var second=tests[ab<ba?1:0];
            var hits=Options.Where(l=>{
                var m=Regex.Match(Matching.Unlabel(l.Text).ToLowerInvariant(),
                    @"^([аaбb])(?:\s*(?:→|[-–—−]>?)\s*|\s+)([аaбb])[,.:]?\s+(\d{1,9}(?:[.,]\d{1,8})?)\s*(млн|тыс|руб)\.?$");
                return m.Success && label(m.Groups[1].Value)==first.Name && label(m.Groups[2].Value)==second.Name &&
                    m.Groups[4].Value==unit && number(m.Groups[3].Value)==Math.Min(ab,ba);
            }).ToList();
            if (hits.Count!=1) return null;
            return Calculated(hits[0],(first.Name+" → "+second.Name).ToUpperInvariant()+", "+Amount(Math.Min(ab,ba))+" "+unit,
                "Вторую проверку оплачивают только после успеха первой. "+Amount(first.Cost)+" + "+Amount(first.P)+" × "+
                Amount(second.Cost)+" = "+Amount(Math.Min(ab,ba))+" "+unit+", в обратном порядке — "+Amount(Math.Max(ab,ba))+" "+unit+".");
        }

        private static int Digit(string s)
        {
            return int.Parse(s.Replace('з','3').Replace('о','0').Replace('o','0'),CultureInfo.InvariantCulture);
        }

        private Answer Nullity(string q)
        {
            var m=Regex.Match(q,@"^матрица ([aа]) размера ([\dзoо]{1,4})\s*[xх×]\s*([\dзoо]{1,4}) имеет ранг ([\dзoо]{1,4})[.,]\s*какова размерность (?:пространства решений (?:системы )?[aа][xх]\s*=\s*[о0o]|ядра (?:матрицы )?[aа])\s*\?$");
            if (!m.Success) return null;
            int rows=Digit(m.Groups[2].Value),cols=Digit(m.Groups[3].Value),rank=Digit(m.Groups[4].Value);
            if (rows<1 || cols<1 || rank>Math.Min(rows,cols)) return null;
            string value=(cols-rank).ToString();
            var hit=Match(value);
            if (hit==null) return null;
            return Calculated(hit,value,"Размерность ядра равна числу столбцов минус ранг. "+cols+" − "+rank+" = "+value+".");
        }

        private Answer Jordan(string q)
        {
            if (!q.StartsWith("нильпотентный оператор ") || !Regex.IsMatch(q,@"каковы размеры жордановых блоков\?$")) return null;
            var m=Regex.Match(q,@"размерности ([\dзoо]{1,3})\.\s*ранги (.+?) равны (.+?)\.\s*каковы");
            if (!m.Success) return null;
            var powers=Regex.Split(m.Groups[2].Value,@",\s*|\s+и\s+");
            var list=Regex.Split(m.Groups[3].Value,@",\s*|\s+и\s+");
            if (powers.Length<2 || powers.Length>9 || powers.Length!=list.Length ||
                !Regex.IsMatch(powers[0],@"^[a-zа-я]$")) return null;
            int n=Digit(m.Groups[1].Value),last=n,count=n;
            if (n<1 || n>100) return null;
            var sizes=new List<int>();
            var drops=new List<int>();
            for (int i=0;i<list.Length;i++)
            {
                string power=powers[i].Replace("^","").Replace("²","2").Replace("³","3").Replace(" ","");
                if (power!=powers[0]+(i==0?"":(i+1).ToString()) || !Regex.IsMatch(list[i],@"^[\dзoо]{1,3}$")) return null;
                int rank=Digit(list[i]),drop=last-rank;
                if (drop<0 || drop>count) return null;
                if (i>0) sizes.AddRange(Enumerable.Repeat(i,count-drop));
                drops.Add(drop);
                count=drop;
                last=rank;
            }
            if (last!=0) return null;
            sizes.AddRange(Enumerable.Repeat(list.Length,count));
            if (sizes.Sum()!=n) return null;
            sizes.Reverse();
            var hits=Options.Where(l=>{
                var s=Matching.Unlabel(l.Text).ToLowerInvariant();
                if (!Regex.IsMatch(s,@"^\d{1,3}(?:(?:,\s*|\s+и\s+)\d{1,3})*$")) return false;
                return Regex.Matches(s,@"\d+").Cast<Match>().Select(t=>int.Parse(t.Value)).OrderByDescending(x=>x).SequenceEqual(sizes);
            }).ToList();
            if (hits.Count!=1) return null;
            return Calculated(hits[0],Matching.Unlabel(hits[0].Text),
                "Разности последовательных рангов, начиная с "+n+", равны "+string.Join(", ",drops)+
                ". Они задают число блоков размера не меньше 1, 2 и далее. Отсюда размеры блоков — "+string.Join(", ",sizes)+".");
        }
    }
}

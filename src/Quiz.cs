using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Focus
{
    // A vertical group of choices, collected independently of page feedback
    // and of the language model's numbering scheme.
    internal sealed partial class Quiz
    {
        internal string Question;
        internal List<Line> Options;
        private const RegexOptions Ignore=RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

        internal static bool IsHeading(string text)
        {
            return Regex.IsMatch(text,@"^[\p{L} -]{2,60}\s*[•·]\s*(?:л[её]гкий|средний|сложный|базовый|простой|трудный)\s*$",Ignore);
        }

        internal static Quiz Extract(List<Line> lines)
        {
            var rows=lines.Where(l=>!string.IsNullOrWhiteSpace(l.Text) && !IsHeading(l.Text) &&
                !Regex.IsMatch(l.Text.Trim(),@"^(?:[оo○◯●•☐☑□✓]|верно|неверно|правильно|неправильно|(?:вопрос|задание)\s*№?\s*\d+(\s+из\s+\d+)?)$",Ignore))
                .OrderBy(l=>l.Box.Top).ThenBy(l=>l.Box.Left).ToList();
            int end=rows.FindIndex(l=>l.Text.Contains("?"));
            // Imperatives need no question mark. A sentence may also continue
            // below it. Only move the boundary when the labelled list is clear.
            int start=rows.FindIndex(l=>Regex.IsMatch(l.Text,@"^[АA][.)]\s+",Ignore));
            if (start>0 && start+1<rows.Count && Regex.IsMatch(rows[start+1].Text,@"^[БB][.)]\s+",Ignore) &&
                ((end<0 && rows.Take(start).Any(l=>IsInstruction(l.Text))) ||
                 (end>=0 && start>end+1 && start<=end+3 &&
                    rows.Skip(end+1).Take(start-end-1).All(l=>Matching.Unlabel(l.Text)==l.Text && !l.Text.Contains("?")) &&
                    rows[start].Box.Top-rows[start-1].Box.Bottom>rows[start].Box.Height)))
                end=start-1;
            if (end<0)
            {
                int boxes=rows.FindIndex(l=>Regex.IsMatch(l.Text,@"^\s*[□☐☑✓]\s*\S"));
                if (boxes>0 && rows.Take(boxes).Any(l=>MultiInstruction(l.Text))) end=boxes-1;
                // Checkbox glyphs may be separate OCR regions or missing.
                // Accept a separated list only after a complete instruction.
                if (boxes<0)
                    for (int i=1;i<rows.Count-1 && i<=8;i++)
                    {
                        var b=rows[i].Box;
                        if (b.Top-rows[i-1].Box.Bottom<b.Height ||
                            Math.Abs(b.Left-rows[i+1].Box.Left)>b.Height ||
                            !Regex.IsMatch(rows[i-1].Text.TrimEnd(),@"[.:!]$")) continue;
                        if (MultiInstruction(string.Join(" ",rows.Take(i).Select(l=>l.Text))))
                        { end=i-1; break; }
                    }
            }
            if (end<0 || end>7 || end+2>=rows.Count) return null;
            string question=string.Join(" ",rows.Take(end+1).Select(l=>l.Text.Trim()));
            if (question.Length<6 || question.Length>1200) return null;
            if (end+1<rows.Count && MultiInstruction(rows[end+1].Text) && Matching.Unlabel(rows[end+1].Text)==rows[end+1].Text)
                question+=" "+rows[++end].Text.Trim();
            var choices=new List<Line>();
            foreach (var row in rows.Skip(end+1))
            {
                var s=row.Text.Trim();
                if (Regex.IsMatch(s,@"^(?:[←>›»]\s*)?(?:показать подсказку|подсказка|назад|далее|следующий вопрос|проверить|сбросить результаты|посмотреть результаты|не смог ответить на вопрос|не совсем так|не то(?=\.)|пояснение|объяснение|ваш ответ|правильный ответ)\b",Ignore)) break;
                if (s.Length>350 || s.Contains("?")) return null;
                if (choices.Count>0)
                {
                    var first=choices[0].Box;
                    var prev=choices.Last().Box;
                    if (Math.Abs(row.Box.Left-first.Left)>Math.Max(20,first.Height*2)) break;
                    if (first.Height>0 && row.Box.Top<prev.Bottom-first.Height/3) return null;
                    if (row.Box.Top-prev.Bottom<row.Box.Height*0.40 && Matching.Unlabel(s)==s)
                    {
                        // Only join continuations with a clear sentence break or
                        // indentation. Two tightly packed choices are ambiguous.
                        var prior=choices.Last();
                        if (row.Box.Left-prev.Left<row.Box.Height/2 &&
                            !Regex.IsMatch(prior.Text,@"(?:,|\bи|\bдля|\bпри|\bили)$",Ignore)) return null;
                        choices[choices.Count-1]=new Line(prior.Text+" "+s,System.Drawing.Rectangle.Union(prev,row.Box));
                        continue;
                    }
                }
                choices.Add(row);
            }
            if (choices.Count<2 || choices.Count>10) return null;
            return new Quiz { Question=question,Options=choices };
        }

        internal static bool IsInstruction(string s)
        {
            return Regex.IsMatch(s,@"\b(?:найдите|вычислите|определите|выберите|отметьте|укажите|назовите|select|choose|интеграл\w*|предел|find|calculate|evaluate)\b",Ignore);
        }

        internal string Context()
        {
            return new JavaScriptSerializer().Serialize(new {
                question=Readable(Question), choices=Options.Select(l=>Readable(Matching.Unlabel(l.Text))).ToArray()
            });
        }

        internal static string Readable(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            text=Regex.Replace(text,@"(?<=\d\s)[оo]{3}(?=\s*(?:₽|р\b|руб\w*\b))","000",Ignore);
            text=Regex.Replace(text,@"(?<=\bза\s)[Зз](?=\s+час\w*\b)","3",Ignore);
            text=Regex.Replace(text,@"(?<=\bстоит\s)б(?=\s+(?:млн|тыс)\b)","6",Ignore);
            text=Regex.Replace(text,@"\b(\d+)\s*([АAБ])\s*и\s*(\d+|[ОO])\s*([АAБ])\b",m=>
                m.Groups[1].Value+" "+m.Groups[2].Value+" и "+
                (char.IsDigit(m.Groups[3].Value[0])?m.Groups[3].Value:"0")+" "+m.Groups[4].Value,Ignore);
            if (!text.Contains("=")) return text;
            return Regex.Replace(text,@"\b([МMТT])(?:Щ|И\()([ХXУY])\)",m=>
                ("МM".Contains(m.Groups[1].Value.ToUpperInvariant())?"MU(":"TU(")+
                ("ХX".Contains(m.Groups[2].Value.ToUpperInvariant())?"X)":"Y)"),Ignore);
        }

        internal static bool OnlyLabel(string answer)
        {
            return Regex.IsMatch((answer??"").Trim(),
                @"^(?:(?:правильный\s+)?(?:ответ|вариант|answer|option)\s*[:.№\-—]?\s*)?[\s*(«""']*[a-zа-я][\s*»""').:!]*$",Ignore);
        }

        private static string Canonical(string text)
        {
            string s=Regex.Replace(Readable(text.Trim()),@"^(?:правильный\s+)?(?:ответ|вариант)\s*[:№\-—]?\s+","",Ignore);
            s=Regex.Replace(Matching.Unlabel(s),@"\s+"," ").Trim('«','»','"',' ','.','*').ToLowerInvariant()
                .Replace('ё','е').Replace('−','-').Replace('—','-').Replace('–','-').Replace('‑','-').Replace('‐','-');
            s=Regex.Replace(s,@"(?<=\d),(?=\d)",".");
            s=Regex.Replace(s,@"\s*([=+\-*/<>≤≥%])\s*","$1");
            // Cyrillic OCR may recognise a multiplication sign as х, or π as п.
            s=Regex.Replace(s,@"(?<=\d)\s*[×хx]\s*(?=\d)","*");
            s=Regex.Replace(s,@"(?<!\w)[\dзб]+[пπ]\b",m=>m.Value.Replace('з','3').Replace('б','6').Replace('п','π'));
            if (Regex.IsMatch(s,@"[<>≤≥]"))
                s=s.Replace("<=","≤").Replace(">=","≥").Replace('а','a').Replace('х','x');
            s=Regex.Replace(s,@"(?<=\d)\s*(млн|тыс)\.?\s*(?:р\.?|руб\.?|₽)?$"," $1");
            s=Regex.Replace(s,@"^([аaб])(?:\s+|\s*(?:-4|->|→|-)\s*)([аaб])[.,:]\s*(?=\d+\b.*(?:млн|тыс|руб)$)","$1→$2 ");
            if (s.Contains("="))
            {
                s=s.Replace('х','x').Replace('у','y').Replace('р','p').Replace('м','m').Replace('т','t')
                    .Replace('·','*').Replace('•','*').Replace('×','*').Replace('ₓ','x').Replace('ᵧ','y');
                // In formula tokens only, Russian OCR often fuses "U(" into "Щ".
                s=Regex.Replace(s,@"\b([mt])щ([xy])\)","$1u($2)");
                s=Regex.Replace(s,@"\b([mt])и(?=\([xy]\))","$1u");
                s=Regex.Replace(s,@"\b(mrs|mu|tu|p)_?\(?(xy|[xy])\)?(?=$|[=/+\-*])","$1$2");
                s=Regex.Replace(s,@"(?<==)[oо](?=$|\s)","0");
            }
            return s;
        }

        private static bool SameChoice(string option,string value)
        {
            if (option==value) return true;
            // Russian OCR sometimes loses the detached vertical stroke of ы.
            // Only tolerate one such change in an otherwise identical phrase.
            if (option.Length==value.Length && option.Length>=15 && option.Contains(" ") &&
                option.Replace('ы','ь')==value.Replace('ы','ь') &&
                option.Where((c,i)=>c!=value[i]).Count()==1) return true;
            // A complete first equality can identify a chain even if OCR missed
            // its last term. Never match just a shared variable or a number.
            string shorter=option.Length<value.Length ? option : value;
            string longer=option.Length<value.Length ? value : option;
            shorter=shorter.TrimEnd('=');
            return shorter.Length>=9 && Regex.IsMatch(shorter,@"^[a-z]{2,}\w*=[a-z]+\w*/[a-z]+\w*$") &&
                longer.StartsWith(shorter+"=",StringComparison.Ordinal);
        }

        internal Line Match(string headline)
        {
            if (string.IsNullOrWhiteSpace(headline) || OnlyLabel(headline)) return null;
            var exact=MatchText(headline);
            if (exact!=null) return exact;
            // Some models append the rationale to the first line. Only split
            // at a known rationale boundary, never on a substring of a number.
            headline=Matching.Unlabel(headline);
            var boundary=Regex.Match(headline,@"(?:[.;]\s+|,?\s+(?:так как|поскольку|потому что)\s+|\s+(?:принцип|обоснование|объяснение|пояснение|этот договор|этот мирный договор)\b)",Ignore);
            if (boundary.Success && boundary.Index>0 &&
                !Regex.IsMatch(headline,@"\b(?:неверн\w*|ошибоч\w*|неправильн\w*)\b",Ignore))
            {
                string prefix=headline.Substring(0,boundary.Index);
                if (!OnlyLabel(prefix)) return MatchText(prefix);
            }
            return null;
        }

        private Line MatchText(string headline)
        {
            string value=Canonical(headline);
            if (value.Length==0) return null;
            var matches=Options.Where(l=>SameChoice(Canonical(l.Text),value)).ToList();
            if (matches.Count!=0) return matches.Count==1 ? matches[0] : null;
            // In chronological lists the arrow is often missing, or read as
            // a dash. Compare the entire sequence without sorting the terms.
            if (Regex.IsMatch(Question,@"последовательност|хронологи|от раннего к позднему",Ignore))
            {
                Func<string,string> sequence=s=>Regex.Replace(Regex.Replace(s,@"(?<=\p{L})\s*(?:→|->|-4|-)\s*(?=\p{L})"," "),@"\s+"," ");
                var order=sequence(value);
                var rows=Options.Where(l=>sequence(Canonical(l.Text))==order).ToList();
                return rows.Count==1?rows[0]:null;
            }
            if (Regex.IsMatch(Question,@"\b(?:какой|каким)\s+(?:мир|мирный договор)\b",Ignore))
            {
                string name=Regex.Replace(value,@"\s+(?:мир|мирный договор)$","");
                if (name!=value && name.Length>=4)
                {
                    var names=Options.Where(l=>Canonical(l.Text)==name).ToList();
                    return names.Count==1?names[0]:null;
                }
            }
            if (value=="бесконечность" || value=="+∞")
            {
                var inf=Options.Where(l=>Canonical(l.Text)=="∞").ToList();
                if (inf.Count==1) return inf[0];
            }
            // Numeric model answers such as "5" may stand for "Q = 5" only
            // when the entire list has the same left-hand side and unit.
            if (Regex.IsMatch(value,@"^-?\d+(\.\d+)?%?$"))
            {
                var forms=Options.Select(l=>Canonical(l.Text).Split('=')).ToArray();
                if (forms.All(f=>f.Length==2 && Regex.IsMatch(f[0],@"^[a-z]{1,5}$") &&
                    Regex.IsMatch(f[1],@"^-?\d+(\.\d+)?%?$")) && forms.Select(f=>f[0]).Distinct().Count()==1)
                    matches=Options.Where(l=>Canonical(l.Text)==forms[0][0]+"="+value).ToList();
            }
            return matches.Count==1 ? matches[0] : null;
        }

        // A complete, unique first line can be previewed while the explanation
        // streams in. A bare label, a conflicting label or an approximation cannot.
        internal bool CanPreview(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || OnlyLabel(line)) return false;
            var row=MatchText(line);
            if (row==null || Canonical(row.Text)!=Canonical(line)) return false;
            const string label=@"^([a-zа-я0-9])[.):]\s+";
            var tag=Regex.Match(line.Trim(),label,Ignore);
            if (!tag.Success) return true;
            return string.Equals(tag.Groups[1].Value,Regex.Match(row.Text.Trim(),label,Ignore).Groups[1].Value,
                StringComparison.OrdinalIgnoreCase);
        }

        internal bool CanReviewText()
        {
            return !ComplexFormula(Question) && !Regex.IsMatch(Question,@"рисун|рис\.|схем|график|картин|иллюстрац|изображ|таблиц|диаграмм|фото|черт[её]ж|figure|chart|image|=",Ignore)
                && !Options.Any(l=>l.Text.Contains("="));
        }

        internal bool IsAmbiguous(string headline)
        {
            return OnlyLabel(headline) || (Regex.IsMatch(headline,@"^(?:ответ\s*[:—-]?\s*)?(?:вариант\s*)?№?\s*\d{1,2}[.)]?$",Ignore)
                && Match(headline)==null);
        }

        internal bool NeedsReview(Answer answer)
        {
            if (OnlyLabel(answer.Headline) || Guess(answer)) return true;
            if (MultiCandidate(answer)) return Multiple(answer)==null;
            if (Match(answer.Headline)==null) return true;
            return answer.Text==answer.Headline && MatchText(answer.Headline)!=null;
        }

        internal static bool Guess(Answer answer)
        {
            return Regex.IsMatch(answer.Text??"",@"ближе всего к|ближайш\w+ (?:вариант|число)|наиболее близк\w+ (?:вариант|число)|точного ответа (?:нет|среди)|не могу (?:точно )?определить|(?:текст задания|условие|выражение|формула)\s+(?:обрезан\w*|нечитаем\w*)",Ignore);
        }

        internal void AttachPick(Answer answer)
        {
            if (MultiCandidate(answer)) return;
            var choice=Match(answer.Headline);
            if (choice==null || answer.Picks.Count>1) return;
            if (answer.Picks.Count==1 && Match(answer.Picks[0].Text)!=choice) return;
            answer.Headline=Readable(answer.Headline);
            answer.Text=Readable(answer.Text);
            answer.Picks.Clear();
            answer.Picks.Add(new Pick {Text=Matching.Unlabel(choice.Text)});
        }

        internal static void DisplayChoice(Answer answer,Line choice)
        {
            if (!Regex.IsMatch(choice.Text,@"^[A-Za-zА-Яа-я][.):]\s+") ||
                string.IsNullOrEmpty(answer.Headline) || !answer.Text.StartsWith(answer.Headline,StringComparison.Ordinal)) return;
            var rest=answer.Text.Substring(answer.Headline.Length).TrimStart();
            if (rest.Length==0 && answer.Headline.Length>choice.Text.Length+10) return;
            answer.Text=Readable(choice.Text)+(rest.Length==0?"":"\n"+rest);
        }

        private Answer Solved(Line option,string explanation,bool ordinal=true)
        {
            string headline=Matching.Unlabel(option.Text);
            var answer=new Answer {Engine="Баланс · локальная проверка",Headline=headline,
                Text=(ordinal?"Вариант "+(Options.IndexOf(option)+1)+" — ":"")+headline+"\n"+explanation};
            answer.Boxes.Add(option.Box);
            return answer;
        }

        // Only select a row if both the statement and a single option support
        // the calculation. Never infer the answer from a letter or its position.
        internal Answer CheckEconomics()
        {
            string q=Question.ToLowerInvariant().Replace('ё','е');
            if (Regex.IsMatch(q,@"\b(?:не|кроме|неверн\w*|исключ\w*|ошибоч\w*|или)\b")) return null;
            return Income(q) ?? Product(q) ?? Saturation(q) ?? TargetUnits(Readable(q));
        }

        private Answer Saturation(string q)
        {
            // For a decreasing linear MU, TU reaches its maximum at MU = 0.
            // If the MU label was lost, require both equations to agree.
            if (!Regex.IsMatch(q,@"точк\w* насыщения|максимум\w* (?:общей полезности|tu)") ||
                Regex.IsMatch(q,@"цен|бюджет|огранич|денежн|полезность в точке|[<>]")) return null;
            string math=Regex.Replace(q,@"\s","").Replace('−','-').Replace('–','-').Replace('—','-')
                .Replace("ти=","tu=").Replace("ми=","mu=").Replace("²","2");
            var eq=Regex.Match(math,@"^(?:tu=(\d{1,6})q-(\d{1,6})q\^?2[,.;]?)?(mu=)?(\d{1,6})-(\d{1,6})q[.,;]?(?:прикакомq|найдите|чему|когда|определите|прикакомзначенииq)");
            if (!eq.Success || (!eq.Groups[1].Success && !eq.Groups[3].Success) || Regex.IsMatch(math.Substring(eq.Length),@"[\d=]")) return null;
            int a=int.Parse(eq.Groups[4].Value),b=int.Parse(eq.Groups[5].Value);
            if (a==0 || b==0 || (eq.Groups[1].Success &&
                (int.Parse(eq.Groups[1].Value)!=a || 2*int.Parse(eq.Groups[2].Value)!=b))) return null;
            var hits=Options.Where(l=>{
                var m=Regex.Match(Canonical(l.Text),@"^(?:q=)?(\d{1,8}(?:\.\d{1,6})?)$");
                return m.Success && decimal.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture)*b==a;
            }).ToArray();
            if (hits.Length!=1) return null;
            return Solved(hits[0],"В точке насыщения предельная полезность равна нулю. MU = "+a+" − "+b+
                "Q = 0, откуда Q = "+(a/(decimal)b).ToString("G29",CultureInfo.GetCultureInfo("ru-RU"))+". Общая полезность максимальна.",false);
        }

        // Net income versus two simultaneous foregone earnings in the same units.
        // https://openstax.org/books/principles-economics-2e/pages/7-1-explicit-and-implicit-costs-and-accounting-and-economic-profit
        private Answer Income(string q)
        {
            if (!q.Contains("выгоднее") || !Regex.IsMatch(q,@"остается|прибыл|чист\w+ доход") ||
                Regex.IsMatch(q,@"в год|годов|недел|в день|налог|доплат|платить|%|[−-]\s*\d|\d[.,]\d")) return null;
            var values=Regex.Matches(q,@"\b(\d{1,8})\s*(тыс|млн|руб)\b").Cast<Match>().ToList();
            if (values.Count!=3 || Regex.Matches(q,@"\d+").Count!=3 ||
                values.Any(x=>x.Groups[2].Value!=values[0].Groups[2].Value)) return null;
            int alt=q.IndexOf("альтернатив",StringComparison.Ordinal);
            if (alt<=values[0].Index || alt>=values[1].Index) return null;
            string alternative=q.Substring(alt);
            if (!Regex.IsMatch(alternative,@"работ|зарплат|оклад") || !Regex.IsMatch(alternative,@"сдач|сдать|сдавать") ||
                !Regex.IsMatch(q.Substring(values[1].Index,values[2].Index-values[1].Index),@"\bи\b|\+")) return null;
            var n=values.Select(v=>int.Parse(v.Groups[1].Value,CultureInfo.InvariantCulture)).ToArray();
            int total=n[1]+n[2];
            if (total<=n[0] || n.Any(x=>x==0)) return null;
            string unit=values[0].Groups[2].Value;
            string sum=@"(?:"+n[1]+@"\s*\+\s*"+n[2]+"|"+n[2]+@"\s*\+\s*"+n[1]+")";
            string suffix=@"(?:\s*"+unit+@"\.?)?";
            string pattern=@"^(?:альтернатива\s*[:—-]?\s*)?"+sum+@"\s*=\s*"+total+suffix+
                @"\s*(?:больше|выше|>)\s*"+n[0]+suffix+@"[.!]?$";
            var candidates=Options.Where(l=>Regex.IsMatch(Matching.Unlabel(l.Text),pattern,Ignore)).ToList();
            if (candidates.Count!=1) return null;
            return Solved(candidates[0],"Зарплата и аренда складываются. Альтернатива выгоднее на "+(total-n[0])+
                " "+unit+". Экономическая прибыль — "+n[0]+" − "+total+" = −"+(total-n[0])+" "+unit+".");
        }

        // For the standard production curve AP = TP/L, dAP/dL = (MP - AP)/L.
        // https://courses.byui.edu/econ_150/econ_150_old_site/lesson_06.htm
        private Answer Product(string q)
        {
            if (!Regex.IsMatch(q,@"^(?:в какой точке|где|в каком месте)\b") ||
                !Regex.IsMatch(q,@"пересек|пересеч") || !Regex.IsMatch(q,@"предельн\w+ продукт\w*|\b[mм][pр]\b") ||
                !Regex.IsMatch(q,@"средн\w+ продукт\w*|\b[aа][pр]\b") ||
                Regex.IsMatch(q,@"общ\w+ продукт|издерж|миним|убыва|возраста|график|функци|таблиц|\d")) return null;
            const string maximum=@"^(?:в\s+)?(?:точк[ае]\s+)?максимум[ае]?\s+(?:среднего продукта(?: труда)?(?:\s*\([aа][pр]\))?|[aа][pр])\s*\.?$";
            var candidates=Options.Where(l=>Regex.IsMatch(Matching.Unlabel(l.Text),maximum,Ignore)).ToList();
            if (candidates.Count!=1) return null;
            return Solved(candidates[0],"Пока MP выше AP, средний продукт растёт. Когда MP ниже AP, он падает. "+
                "В максимуме AP выполняется MP = AP. Для максимума общего продукта условие другое — MP = 0.");
        }
    }
}

using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace Focus
{
    internal sealed partial class Quiz
    {
        internal static bool MultiInstruction(string text)
        {
            return Regex.IsMatch(text??"",@"\b(?:(?:выберите|укажите|отметьте|назовите)\s+(?:все|несколько|два|две|три|четыре|[2-9])\b|несколько (?:ответов|вариантов|верных|правильных)|множественный выбор|(?:select|choose|mark) (?:all|multiple|two|three)\b)",Ignore);
        }

        internal bool MultiCandidate(Answer a)
        {
            return a.Picks.Count>1 || (a.Headline??"").Contains(" • ") ||
                ((a.Headline??"").Contains(";") && MatchText(a.Headline)==null &&
                    (MultiInstruction(Question) || a.Headline.Split(';').All(p=>MatchText(p)!=null))) ||
                MultiInstruction(Question) && RequiredCount()>1;
        }

        private int RequiredCount()
        {
            var count=Regex.Match(Question,@"\b(?:выберите|укажите|отметьте|назовите|select|choose|mark)\s+(два|две|три|четыре|two|three|[2-9])\b",Ignore);
            if (!count.Success) return 0;
            switch(count.Groups[1].Value.ToLowerInvariant())
            {
                case "два": case "две": case "two": return 2;
                case "три": case "three": return 3;
                case "четыре": return 4;
                default: return int.Parse(count.Groups[1].Value);
            }
        }

        // Never resolve a subset, a list of bare option letters, or individual
        // digits from a compound option. Cross-check every supplied machine tag.
        internal Line[] Multiple(Answer a)
        {
            string first=a.Headline??"";
            if (Guess(a) || MatchText(first)!=null ||
                Regex.IsMatch(Question,@"выберите (?:только )?один|только один правильный|select only one",Ignore)) return null;
            var parts=Regex.Split(first,first.Contains(" • ")?@"\s+•\s+":@"\s*;\s*");
            if (parts.Length<2 || parts.Length>Options.Count || parts.Any(s=>!CanPreview(s))) return null;
            var rows=parts.Select(MatchText).Distinct().ToArray();
            int n=RequiredCount();
            if (rows.Length!=parts.Length || (n>0 && rows.Length!=n)) return null;
            if (a.Picks.Count>0)
            {
                var tags=a.Picks.Select(p=>MatchText(p.Text)).Distinct().ToArray();
                if (tags.Length!=rows.Length || tags.Except(rows).Any()) return null;
            }
            return Options.Where(rows.Contains).ToArray();
        }

        internal bool MarkMultiple(Answer a,bool mark)
        {
            if (!MultiCandidate(a)) return false;
            var rows=Multiple(a);
            if (rows==null)
            {
                a.SuppressMarker=true;
                a.Picks.Clear();
                a.Text+="\nНе удалось однозначно сопоставить весь набор вариантов.";
                return true;
            }
            string body=a.Text.StartsWith(a.Headline,StringComparison.Ordinal)?a.Text.Substring(a.Headline.Length).Trim():a.Text;
            a.Headline=string.Join(" • ",rows.Select(r=>Readable(r.Text)));
            a.Text=string.Join("\n",rows.Select(r=>"✓ "+Readable(r.Text)))+(body.Length==0?"":"\n"+body);
            if (mark) a.Boxes.AddRange(rows.Select(r=>r.Box));
            return true;
        }
    }
}

using System;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    internal sealed partial class GigaWeb
    {
        internal const string Registry="https://www.nalog.gov.ru/rn77/related_activities/regbusiness/reestrquetoin/";

        // The fixed reference URL carries no question, image or credentials.
        // Only use these upper bounds for the simplified, ruble-denominated
        // classification in a quiz, never to classify a particular business.
        private static int Category(Quiz quiz)
        {
            string q=quiz.Question.ToLowerInvariant();
            if (!Regex.IsMatch(q,@"\b(?:критери\w+|признаки|показатели)\b") ||
                Regex.IsMatch(q,@"\d|\b(?:не|кроме|ошиб\w*|невер\w*|исключ\w*|беларус\w*|казахстан\w*)\b") ||
                !quiz.Options.Any(l=>Regex.IsMatch(l.Text,@"\bруб|₽",RegexOptions.IgnoreCase))) return -1;
            var groups=Regex.Matches(q,@"\b(микро|мал\w*|средн\w*)\s*предприяти\w*\b");
            if (groups.Count!=1) return -1;
            string label=groups[0].Groups[1].Value;
            return label=="микро"?0:label.StartsWith("мал")?1:2;
        }

        internal static Answer CompareLimits(Quiz quiz,string html)
        {
            int category=Category(quiz);
            if (category<0) return null;
            string text=Clean(html,512*1024).ToLowerInvariant();
            const string join=@"\s*[-–—]?\s*";
            var staff=Regex.Match(text,@"численность работников.{0,110}микропредприятий"+join+@"(\d+) человек.{0,50}малых предприятий"+
                join+@"(\d+) человек.{0,55}средних предприятий"+join+@"(\d+) человек",RegexOptions.None,RegexLimit);
            var income=Regex.Match(text,@"дохода.{0,350}микропредприятия"+join+@"(\d+) млн\.? рублей.{0,15}малого предприятия"+
                join+@"(\d+) млн\.? рублей.{0,15}среднего предприятия"+join+@"(\d+) млрд\.? рублей",RegexOptions.None,RegexLimit);
            if (!staff.Success || !income.Success) return null;
            string high=staff.Groups[category+1].Value;
            string low=category==0?"":(int.Parse(staff.Groups[category].Value)+1).ToString();
            string amount=income.Groups[category+1].Value+(category==2?" млрд":" млн");
            string range=category==0?@"до\s*"+high:@"(?:"+low+@"\s*[–−—-]\s*"+high+@"|до\s*"+high+")";
            string pattern=@"^(?:доход|выручка)\s+до\s*"+amount.Replace(" ",@"\s*")+@"\.?\s*(?:руб(?:лей)?\.?|₽)[,; ]+\s*"+range+@"\s*чел(?:овек)?\.?$";
            var matches=quiz.Options.Where(l=>Regex.IsMatch(Matching.Unlabel(l.Text),pattern,RegexOptions.IgnoreCase)).ToArray();
            if (matches.Length!=1) return null;
            var row=matches[0];
            string choice=Matching.Unlabel(row.Text);
            var answer=new Answer { Engine="Баланс · справка ФНС",Headline=choice,Text=choice+
                "\nПо данным ФНС верхние границы для этой категории — "+amount+" руб. и "+high+" человек."+
                (low!="" && choice.Contains(low)?" В таблице теста предыдущая категория заканчивается на "+(int.Parse(low)-1)+" чел.":"") };
            answer.Link(Registry);
            answer.Boxes.Add(row.Box);
            return answer;
        }

        internal async Task<Answer> CheckRegistry(Quiz quiz,CancellationToken ct)
        {
            if (Category(quiz)<0) return null;
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(950);
                try
                {
                    using(var request=new HttpRequestMessage(HttpMethod.Get,Registry))
                    {
                        request.Headers.UserAgent.ParseAdd("FocusFrame/1.1 (Windows; educational lookup)");
                        using (var response=await http.SendAsync(request,limit.Token))
                        {
                            if (!response.IsSuccessStatusCode) return null;
                            string page=await response.Content.ReadAsStringAsync();
                            limit.Token.ThrowIfCancellationRequested();
                            return CompareLimits(quiz,page);
                        }
                    }
                }
                catch (Exception) { ct.ThrowIfCancellationRequested(); return null; }
            }
        }
    }
}

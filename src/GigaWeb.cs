using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    internal sealed class WebHit
    {
        internal Uri Url;
        internal string Title, Snippet;
    }

    internal sealed class SearchResults : List<WebHit>
    {
        internal readonly string Reason;
        internal SearchResults(string reason="Поиск не вернул подходящих фрагментов.") { Reason=reason; }
    }

    // No provider credentials, cookies, screenshots, or queries from the model.
    internal sealed partial class GigaWeb
    {
        internal static readonly GigaWeb Shared=Create(false);
        private static readonly GigaWeb WithWiki=Create(true);
        internal static readonly GigaWeb Fallback=Create(false,true);
        internal static GigaWeb For(bool wiki) { return wiki ? WithWiki : Shared; }
        private static GigaWeb Create(bool wiki,bool fallback=false)
        {
            return new GigaWeb(new HttpClientHandler {
                AllowAutoRedirect=false, UseCookies=false,
                AutomaticDecompression=DecompressionMethods.GZip | DecompressionMethods.Deflate
            },3300,wiki,fallback);
        }
        private readonly HttpClient http;
        private readonly int limit;
        private readonly bool wiki,fallback;
        internal GigaWeb(HttpMessageHandler handler,int timeoutMs=3300,bool wikipedia=false,bool fallback=false)
        {
            http=new HttpClient(handler) { Timeout=Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize=512*1024 };
            limit=timeoutMs; wiki=wikipedia; this.fallback=fallback;
        }

        internal static string Query(List<Line> lines)
        {
            var question=new List<string>();
            foreach (var item in lines.OrderBy(l=>l.Box.Top).ThenBy(l=>l.Box.Left).Take(8))
            {
                string s=item.Text.Trim();
                if (s.Length==0 || Quiz.IsHeading(s) || Regex.IsMatch(s,@"^(?:[оo○●•]|(?:вопрос|задание|question)\s*№?\s*\d+(\s+(из|of)\s+\d+)?[.:]?)$",RegexOptions.IgnoreCase))
                    continue;
                if (question.Count>0 && Matching.Unlabel(s)!=s) break;
                question.Add(s.Split('?')[0]);
                if (s.Contains("?")) break;
            }
            string raw=string.Join(" ",question);
            if (Regex.IsMatch(raw,@"@|https?://|www\.|\d(?:[ ()-]*\d){8,}|[A-Za-z0-9_+/-]{28,}|парол|секретн\w* ключ|password|bearer|authorization|api[ _-]?key|sk-\w+",
                RegexOptions.IgnoreCase)) return "";
            raw=Regex.Replace(raw,@"\s*\(?\b(?:по\s+(?:таблице|данным|материалам)\s+из\s+|по\s+|из\s+)(?:презентации|лекции|слайда|учебника)(?:\s+№?\s*\d+)?\)?\s*$","",RegexOptions.IgnoreCase);
            if (Regex.IsMatch(raw,@"\bкритери\w+.*\b(?:малого|среднего|микро) ?предприятия\b",RegexOptions.IgnoreCase) &&
                !Regex.IsMatch(raw,@"\d|\b(?:не|кроме|исключая)\b",RegexOptions.IgnoreCase))
                raw+=" доход численность работников";
            if (Regex.IsMatch(raw,@"точк\w+ насыщения",RegexOptions.IgnoreCase) && raw.Contains("=") && Regex.IsMatch(raw,@"[qQ]"))
                raw="точка насыщения предельная полезность MU общая полезность TU максимум";
            if (Regex.IsMatch(raw,@"равновеси\w+ (?:покупателя|потребителя)",RegexOptions.IgnoreCase))
                raw+=" предельная норма замещения отношение цен";
            string clean=Regex.Replace(raw,@"[^\p{L}\p{N}+\-]+"," ").Trim();
            if (clean.Length>95)
            {
                var last=Regex.Split(raw,@"[.!]\s+").Last().Trim();
                if (last.Length>=38 && !Regex.IsMatch(raw,@"\b(?:не|кроме|без|not|except)\b",RegexOptions.IgnoreCase))
                    clean=Regex.Replace(last,@"[^\p{L}\p{N}+\-]+"," ").Trim();
            }
            if (clean.Length<4 || !clean.Any(char.IsLetter)) return "";
            if (clean.Length>95 && !Regex.IsMatch(clean,@"\b(?:не|кроме|без|not|except)\b",RegexOptions.IgnoreCase))
            {
                // Keep terms from both the statement and the actual question.
                var words=Terms(clean);
                if (words.Length>=4)
                {
                    var years=Regex.Matches(clean,@"\b[12]\d{3}\b").Cast<Match>().Take(2).Select(m=>m.Value);
                    clean=string.Join(" ",words.Take(6).Concat(years).Concat(words.Skip(Math.Max(6,words.Length-5))));
                }
            }
            return clean.Substring(0,Math.Min(160,clean.Length));
        }

        private static readonly TimeSpan RegexLimit=TimeSpan.FromMilliseconds(75);
        private static readonly Regex Anchor=new Regex(@"<a\b(?<attrs>[^>]{1,4096})>(?<body>.{1,3200}?)</a\s*>",
            RegexOptions.Singleline|RegexOptions.IgnoreCase,RegexLimit);
        private static readonly Regex Href=new Regex(@"\bhref\s*=\s*[""'](?<url>[^""']+)[""']",RegexOptions.IgnoreCase,RegexLimit);
        private static readonly Regex Classes=new Regex(@"\bclass\s*=\s*[""']([^""']+)[""']",RegexOptions.IgnoreCase,RegexLimit);
        private static string Clean(string html,int max)
        {
            string text=WebUtility.HtmlDecode(Regex.Replace(html,@"<[^>]+>","",RegexOptions.None,RegexLimit));
            text=Regex.Replace(text,@"[\s\p{Cc}\p{Cf}]+"," ").Trim();
            return text.Substring(0,Math.Min(max,text.Length));
        }

        private static Uri Destination(string raw)
        {
            string url=WebUtility.HtmlDecode(raw);
            if (url.StartsWith("//")) url="https:"+url;
            Uri link;
            if (!Uri.TryCreate(url,UriKind.Absolute,out link)) return null;
            if ((link.Host=="duckduckgo.com" || link.Host=="html.duckduckgo.com") && link.AbsolutePath=="/l/")
            {
                var part=link.Query.TrimStart('?').Split('&').FirstOrDefault(x=>x.StartsWith("uddg=",StringComparison.Ordinal));
                if (part==null || !Uri.TryCreate(WebUtility.UrlDecode(part.Substring(5)),UriKind.Absolute,out link)) return null;
            }
            if (link.Scheme!="https" || !link.IsDefaultPort || link.UserInfo!="" ||
                link.HostNameType!=UriHostNameType.Dns || !link.Host.Contains(".") || link.IsLoopback ||
                link.Host=="duckduckgo.com" || link.Host.EndsWith(".duckduckgo.com",StringComparison.OrdinalIgnoreCase) ||
                link.Host.EndsWith(".local",StringComparison.OrdinalIgnoreCase)) return null;
            return link;
        }

        internal static SearchResults Parse(string html)
        {
            var results=new SearchResults();
            WebHit pending=null;
            foreach (Match m in Anchor.Matches(html))
            {
                string attrs=m.Groups["attrs"].Value;
                var names=Classes.Match(attrs).Groups[1].Value.Split(' ');
                bool title=names.Contains("result__a");
                bool snippet=names.Contains("result__snippet");
                if (!title && !snippet) continue;
                Uri url=Destination(Href.Match(attrs).Groups["url"].Value);
                if (title)
                {
                    pending=url==null ? null : new WebHit { Url=url, Title=Clean(m.Groups["body"].Value,140) };
                }
                else if (pending!=null && pending.Url==url)
                {
                    pending.Snippet=Clean(m.Groups["body"].Value,380);
                    if (pending.Title.Length>0 && pending.Snippet.Length>=20 && !results.Any(h=>h.Url==url))
                        results.Add(pending);
                    pending=null;
                    if (results.Count==12) break;
                }
            }
            return results;
        }

        private async Task<SearchResults> Fetch(string query,CancellationToken ct)
        {
            try
            {
                string region=Regex.IsMatch(query,"[а-яё]",RegexOptions.IgnoreCase) ? "ru-ru" : "wt-wt";
                string url="https://html.duckduckgo.com/html/?kl="+region+"&q="+Uri.EscapeDataString(query);
                using (var request=new HttpRequestMessage(HttpMethod.Get,url))
                {
                    request.Headers.UserAgent.ParseAdd("FocusFrame/1.1 (Windows; user-initiated search)");
                    using (var response=await http.SendAsync(request,ct))
                    {
                        if (response.StatusCode==HttpStatusCode.OK)
                        {
                            var body=await response.Content.ReadAsStringAsync();
                            ct.ThrowIfCancellationRequested();
                            if (body.IndexOf("anomaly-modal",StringComparison.OrdinalIgnoreCase)>=0)
                                return new SearchResults("DuckDuckGo запросил дополнительную проверку.");
                            return Rank(query,Parse(body));
                        }
                        return new SearchResults("DuckDuckGo не вернул выдачу (HTTP "+(int)response.StatusCode+").");
                    }
                }
            }
            catch (RegexMatchTimeoutException) { return new SearchResults("Не удалось обработать выдачу DuckDuckGo вовремя."); }
            catch (Exception) { return new SearchResults("Не удалось получить ответ DuckDuckGo."); }
        }

        private async Task<SearchResults> WithFallback(string query,CancellationToken ct)
        {
            using (var primary=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                primary.CancelAfter(Math.Max(1,limit/2));
                var hits=await Fetch(query,primary.Token);
                if (hits.Count!=0 || ct.IsCancellationRequested) return hits;
                var reserve=await Wikipedia(query,ct);
                return reserve.Count>0 ? reserve : new SearchResults("DuckDuckGo и Википедия не дали подходящих источников.");
            }
        }

        internal async Task<SearchResults> Lookup(Task<List<Line>> ocr,Action<string> preview,CancellationToken ct,bool precise=false)
        {
            using (var budget=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var token=budget.Token;
                var deadline=Task.Delay(precise ? limit+1500 : limit,token);
                if (await Task.WhenAny(ocr,deadline)!=ocr || ocr.Status!=TaskStatus.RanToCompletion)
                    return new SearchResults("Не удалось распознать вопрос для поиска.");
                string query=Query(ocr.Result);
                if (query.Length==0) return new SearchResults("Не удалось выделить безопасный текст запроса.");
                bool question=ocr.Result.Any(l=>l.Text.Contains("?")) || Quiz.Extract(ocr.Result)!=null;
                var pending=new List<Task<SearchResults>> { fallback && question ? WithFallback(query,token) : Fetch(query,token) };
                if (wiki && !fallback && question) pending.Add(Wikipedia(query,token));
                if (precise && question && !Regex.IsMatch(query,@"\b(?:не|кроме|без|not|except)\b",RegexOptions.IgnoreCase))
                {
                    var compact=WikiTerms(query);
                    if (compact.Length>=8 && !string.Equals(query,compact,StringComparison.OrdinalIgnoreCase))
                        pending.Add(Fetch(compact,token));
                }
                var pool=new List<WebHit>();
                string reason=null;
                while (pending.Count>0 && !deadline.IsCompleted)
                {
                    var completed=await Task.WhenAny(pending.Cast<Task>().Concat(new[]{deadline}));
                    if (completed==deadline) break;
                    var task=(Task<SearchResults>)completed;
                    pending.Remove(task);
                    var found=await task;
                    if (found.Count==0) reason=reason??found.Reason;
                    else
                    {
                        pool.AddRange(found);
                        // Limit the wait for the other source once useful material
                        // is available. The outer deadline still covers both.
                        if (!precise && pending.Count>0)
                            deadline=Task.WhenAny(deadline,Task.Delay(found[0].Url.Host.EndsWith(".wikipedia.org")?450:90,token));
                    }
                }
                budget.Cancel();
                if (ct.IsCancellationRequested || pool.Count==0)
                    return new SearchResults(reason??"Время ожидания поиска истекло.");
                var hits=Rank(query,pool,precise?5:3);
                if (hits.Count!=0 && preview!=null)
                    preview("Фрагмент поиска · "+hits[0].Url.Host+"\n"+hits[0].Snippet);
                return hits;
            }
        }
    }
}

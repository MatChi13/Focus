using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Focus
{
    internal sealed partial class GigaWeb
    {
        private static string[] Terms(string query)
        {
            return Regex.Matches(query.ToLowerInvariant().Replace('ё','е'),@"\b\p{L}{3,}\b")
                .Cast<Match>().Select(m=>m.Value)
                .Where(t=>!Regex.IsMatch(t,@"^(?:как(?:о\w*|и\w*|ая|ую)?|где|что|это|тако\w+|этот|почему|для|при|известно|чему|равн[аоы]?|каков\w*|если|будет|нужно|котор\w*|можно|назовите|выберите|определите|найдите|the|which|what|are|and|for|that)$"))
                .Where(t=>!Regex.IsMatch(t,@"^(?:сколько|единиц\w*|изменил\w*|наступ\w*|после|услови\w*|его|руб|тыс|млн|верн\w*|вариант\w*)$"))
                .Distinct().ToArray();
        }

        internal static string WikiTerms(string query)
        {
            var phrase=Regex.Match(query,@"\b(?:предельн\w+ (?:норм\w+ замещени\w+|продукт\w*|полезност\w*|издерж\w+)|средн\w+ продукт\w*|экономическ\w+ прибыл\w*|альтернативн\w+ издерж\w*|эластичност\w+ спроса)\b",RegexOptions.IgnoreCase);
            if (phrase.Success) return "\""+phrase.Value+"\"";
            var year=Regex.Match(query,@"\b[12]\d{3}\b");
            var terms=Terms(query);
            if (year.Success && terms.Length>=4)
            {
                var keywords=terms.Where(t=>!Regex.IsMatch(t,@"^(?:завершил\w*|закрепил\w*|начавш\w*|начал\w*|год\w*|формальн\w*)$"));
                return string.Join(" ",keywords.Take(3).Concat(new[]{year.Value}));
            }
            return string.Join(" ",terms.Take(5));
        }

        private static string Stem(string word)
        {
            if (word.Length<5) return word;
            return word.Substring(0,Math.Min(8,word.Length-(word.Length>6 ? 2 : 1)));
        }

        internal static SearchResults Rank(string query,IEnumerable<WebHit> candidates,int max=3)
        {
            var terms=Terms(query).Select(Stem).Distinct().ToArray();
            var topic=WikiTerms(query);
            var anchors=topic.StartsWith("\"") ? Terms(topic).Select(Stem).ToArray() : new string[0];
            var scores=new List<KeyValuePair<int,WebHit>>();
            foreach (var hit in candidates)
            {
                string title=hit.Title.ToLowerInvariant().Replace('ё','е');
                string body=(title+" "+hit.Snippet.ToLowerInvariant().Replace('ё','е')).Replace("\u0301","");
                int count=terms.Count(t=>Regex.IsMatch(body,@"\b"+Regex.Escape(t)));
                if (anchors.Length>0 ? !anchors.All(t=>Regex.IsMatch(body,@"\b"+Regex.Escape(t))) :
                    count<Math.Min(3,(terms.Length+1)/2)) continue;
                string host=hit.Url.Host;
                bool official=Regex.IsMatch(host,@"(?:^|\.)(?:gov\.ru|nalog\.ru|gov|edu|ac\.uk)$");
                int score=4*count+terms.Count(t=>title.Contains(t))+(official?3:0)+
                    (title==topic.Trim('"').ToLowerInvariant()?24:0);
                scores.Add(new KeyValuePair<int,WebHit>(score,hit));
            }
            var result=new SearchResults("В выдаче нет фрагментов по теме вопроса.");
            foreach (var pair in scores.OrderByDescending(p=>p.Key))
            {
                if (result.Any(h=>h.Url.Host==pair.Value.Url.Host)) continue;
                result.Add(pair.Value);
                if (result.Count==max) break;
            }
            return result;
        }

        private sealed class Article
        {
            public string title {get;set;}
            public int pageid {get;set;}
            public string snippet {get;set;}
        }
        private sealed class Results { public Article[] search {get;set;} }
        private sealed class WikiResponse { public Results query {get;set;} }

        private async Task<SearchResults> Wikipedia(string query,CancellationToken ct)
        {
            const string empty="Нет подходящих фрагментов Википедии.";
            try
            {
                var terms=Terms(query);
                if (terms.Length==0) return new SearchResults(empty);
                string phrase=WikiTerms(query);
                string site=Regex.IsMatch(query,@"[а-яё]",RegexOptions.IgnoreCase)?"https://ru.wikipedia.org":"https://en.wikipedia.org";
                string url=site+"/w/api.php?action=query&list=search&format=json&srlimit=5&srprop=snippet&srsearch="+Uri.EscapeDataString(phrase);
                using (var request=new HttpRequestMessage(HttpMethod.Get,url))
                {
                    request.Headers.UserAgent.ParseAdd("FocusFrame/1.1 (Windows desktop; educational lookup)");
                    using(var response=await http.SendAsync(request,ct))
                    {
                        if (!response.IsSuccessStatusCode) return new SearchResults(empty);
                        var data=new JavaScriptSerializer().Deserialize<WikiResponse>(await response.Content.ReadAsStringAsync());
                        if (data==null || data.query==null || data.query.search==null) return new SearchResults(empty);
                        var hits=new List<WebHit>();
                        foreach(var page in data.query.search)
                        {
                            if (page==null || page.pageid<=0 || string.IsNullOrWhiteSpace(page.title) || string.IsNullOrEmpty(page.snippet)) continue;
                            string excerpt=Clean(page.snippet,380);
                            if (excerpt.Length>=20) hits.Add(new WebHit { Url=new Uri(site+"/?curid="+page.pageid),
                                Title=Clean(page.title,140),Snippet=excerpt });
                        }
                        return Rank(query,hits);
                    }
                }
            }
            catch (Exception) { return new SearchResults("Википедия недоступна."); }
        }
    }
}

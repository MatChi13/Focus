using System;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    internal static partial class Tests
    {
        private sealed class QuizSearch : HttpMessageHandler
        {
            public const string Limits="Численность работников в тестовой таблице: для микропредприятий – 15 человек, для малых предприятий 100 человек, для средних предприятий – 250 человек. Лимиты дохода: микропредприятия - 120 млн. рублей, малого предприятия - 800 млн. рублей, среднего предприятия - 2 млрд. рублей.";
            internal int requests;
            internal string wikiQuery="";
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
            {
                if (req.Headers.Authorization!=null || req.Content!=null) throw new Exception("unexpected credentials");
                requests++;
                if (req.RequestUri.AbsoluteUri==GigaWeb.Registry)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(Limits)});
                if (req.RequestUri.Host=="ru.wikipedia.org")
                {
                    wikiQuery=Uri.UnescapeDataString(req.RequestUri.Query);
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){ Content=new StringContent(
                        "{\"query\":{\"search\":[{\"pageid\":17,\"title\":\"Предельная норма замещения\",\"snippet\":\"<b>Предельная</b> норма замещения товаров в экономике\"}]}}",Encoding.UTF8,"application/json") });
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }
        }
        static Quiz BusinessQuiz()
        {
            return ExampleQuiz("Какие критерии у малого предприятия (по таблице из презентации)?",
                "Доход до 120 млн руб., до 15 человек","Доход от 2 млрд руб., от 251 человека",
                "Доход до 2 млрд руб., 101–250 человек","Доход до 800 млн руб., 16–100 человек");
        }

        static async Task TestQuizReview()
        {
            var business=BusinessQuiz();
            var fromSource=GigaWeb.CompareLimits(business,QuizSearch.Limits);
            Verify(fromSource!=null && fromSource.Boxes.Single()==business.Options[3].Box &&
                fromSource.Links.Single().Host=="www.nalog.gov.ru","match both income and employee ceiling from public reference");
            Verify(GigaWeb.CompareLimits(business,QuizSearch.Limits.Replace("800 млн","900 млн"))==null &&
                GigaWeb.CompareLimits(business,QuizSearch.Limits.Replace("100 человек","102 человека"))==null &&
                GigaWeb.CompareLimits(business,"") == null,"missing or inconsistent limits cannot select a row");
            business.Question="Какие критерии у среднего предприятия?";
            Verify(GigaWeb.CompareLimits(business,QuizSearch.Limits).Boxes.Single()==business.Options[2].Box,
                "select different enterprise category by its own limits");
            business.Question="Какие критерии у микропредприятия?";
            Verify(GigaWeb.CompareLimits(business,QuizSearch.Limits).Boxes.Single()==business.Options[0].Box,
                "microenterprise category");
            business.Question="Какие критерии НЕ относятся к малому предприятию?";
            Verify(GigaWeb.CompareLimits(business,QuizSearch.Limits)==null,"no automatic classification for negated question");
            const string sat="TU = 36Q − 3Q², MU = 36 − 6Q. При каком Q наступает точка насыщения?";
            var clean=new QuizCase("Точка насыщения",sat,2,"Q = 2","Q = 12","Q = 6","Q = 36");
            using (var page=clean.Image())
            {
                var recognized=await Reader.Read(page,CancellationToken.None);
                var exercise=Quiz.Extract(recognized);
                var computed=exercise==null ? null : exercise.CheckEconomics();
                if (computed==null || exercise.Options.Count!=4) Console.WriteLine(string.Join(" | ",recognized.Select(r=>r.Text)));
                Verify(computed!=null && exercise.Options.Count==4 && clean.RightRow(computed),
                    "unanswered saturation quiz: four sparse labels and correct computed marker");
            }
            var q=ExampleQuiz(sat,"Q=6","Q=12","Q=36","Q=0");
            Verify(q.CheckEconomics().Boxes.Single()==q.Options[0].Box &&
                q.Match("6")==q.Options[0] && q.Match("Q = 6")==q.Options[0] && q.Match("Q = 60")==null,
                "saturation recomputed with different coefficients, compact equation, no numeric substring");
            Verify(ExampleQuiz(sat.Replace("6Q.","9Q."),"Q = 4","Q = 6").CheckEconomics()==null &&
                ExampleQuiz(sat,"Q = 4","Q = 5").CheckEconomics()==null &&
                ExampleQuiz(sat,"Q=6","Q = 6").CheckEconomics()==null &&
                ExampleQuiz(sat.Replace("наступает","не наступает"),"Q=6","Q=5").CheckEconomics()==null,
                "reject inconsistent TU and MU, nearest, duplicate or negative");
            const string demand="Каково условие равновесия покупателя?";
            const string partial="MRS(XY) = МЩХ)/МЩУ)";
            const string ratio="MRS(XY) = MU(X)/MU(Y) = P(X)/P(Y)";
            var formulas=ExampleQuiz(demand,"MU(X) = 0 и MU(Y) = 0",partial+" =","TU(X) = ТИ(У)");
            Verify(formulas.Match(ratio)==formulas.Options[1] && formulas.Match(partial)==formulas.Options[1] &&
                formulas.Match(partial+" Принцип равновесия покупателя основан на равенстве отношений.")==formulas.Options[1] &&
                formulas.Match(ratio.Replace("MU(X)/MU(Y)","MU(Y)/MU(X)"))==null &&
                !formulas.CanReviewText(),"unique OCR formula prefix, combined explanation, preserve fraction order and image");
            var ambiguous=ExampleQuiz(demand,ratio,ratio.Replace("P(X)/P(Y)","P(Y)/P(X)"));
            Verify(ambiguous.Match(partial)==null && ambiguous.Match(ratio)==ambiguous.Options[0] &&
                ambiguous.Match("MRS(XY)")==null,"reject shared formula prefix or single variable");
            Verify(Quiz.Guess(new Answer{Text="Среди вариантов число 10 ближе всего к вычисленному значению."}) &&
                !Quiz.Guess(new Answer{Text="Из уравнения MU = 0 получаем Q = 5."}),"distinguish nearest guesses from a computed answer");
            var lines=new System.Collections.Generic.List<Line>{new Line(demand,new Rectangle(10,10,600,30))};
            lines.AddRange(formulas.Options);
            var fake=new QuizSearch();
            var backup=fake;
            var wiki=new GigaWeb(fake,1000,true);
            var task=Task.FromResult(lines);
            var found=await wiki.Lookup(task,null,CancellationToken.None);
            Verify(found.Count==1 && found[0].Url.Host=="ru.wikipedia.org" && fake.requests==2 &&
                fake.wikiQuery.Contains("предельная норма замещения") && !fake.wikiQuery.Contains("MRS") &&
                !found[0].Snippet.Contains("<b>"),"Wikipedia supplies a relevant snippet when DDG returns 202, no choices");
            fake=new QuizSearch();
            var noWiki=await new GigaWeb(fake).Lookup(task,null,CancellationToken.None);
            Verify(noWiki.Count==0 && fake.requests==1 && fake.wikiQuery=="","legacy search remains DuckDuckGo only");
            var secret=new System.Collections.Generic.List<Line>{new Line("Какой пароль у example@domain.com?",Rectangle.Empty)};
            await wiki.Lookup(Task.FromResult(secret),null,CancellationToken.None);
            Verify(backup.requests==2 && GigaWeb.Query(secret)=="","no private question in optional lookup");
            var ranked=GigaWeb.Rank("предельный продукт работника",new[]{
                new WebHit{Title="Работники предприятия",Snippet="Предельная цена единицы",Url=new Uri("https://example.net")},
                new WebHit{Title="Предельный продукт",Snippet="Прирост выпуска фактора",Url=new Uri("https://example.org")},
                new WebHit{Title="Модель",Snippet="Предельный продукт труда работника",Url=new Uri("https://example.org/2")}});
            Verify(ranked.Count==1 && ranked[0].Title=="Предельный продукт","reject unrelated words and prioritize exact topic within a site");
        }

        static async Task CheckQuizWeb()
        {
            var search=GigaWeb.For(true);
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var result=await search.CheckRegistry(BusinessQuiz(),CancellationToken.None);
            Console.WriteLine("FNS {0} ms: {1}",clock.ElapsedMilliseconds,result==null?"not verified":result.Text);
            foreach (string prompt in new[]{"Каково условие равновесия покупателя?",QuizCase.Samples[1].Question})
            {
                var rows=new System.Collections.Generic.List<Line>{new Line(prompt,Rectangle.Empty)};
                clock.Restart();
                var hits=await search.Lookup(Task.FromResult(rows),null,CancellationToken.None);
                Console.WriteLine("{0} ms: {1}",clock.ElapsedMilliseconds,GigaWeb.Query(rows));
                if (hits.Count==0) Console.WriteLine(hits.Reason);
                foreach (var hit in hits) Console.WriteLine("{0} {1}",hit.Url.Host,hit.Title);
            }
        }
        static async Task CheckScreens(string[] args)
        {
            var frames=new[]{new Rectangle(18,39,1447,827),new Rectangle(48,151,1447,849),new Rectangle(40,117,1447,849)};
            for (int i=0;i<frames.Length;i++)
            using (var file=new Bitmap(args[i+1]))
            using (var frame=file.Clone(frames[i],file.PixelFormat))
            {
                // Exclude the site's badges, footer and explanation in memory.
                // The original files are read-only and no real network is used.
                if (i<2)
                    using(var g=Graphics.FromImage(frame))
                    {
                        g.FillRectangle(Brushes.White,0,594,frame.Width,frame.Height-594);
                        g.FillRectangle(Brushes.White,1200,155,247,439);
                    }
                var server=new FakeGiga {responses=Enumerable.Repeat("MRS(XY) = МЩХ)/МЩУ) Принцип равновесия покупателя основан на равенстве отношений.",2).ToArray()};
                var search=new QuizSearch();
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var answer=await Overlay.ProcessImage(frame,Mode.GigaChat,fakeKey,true,t=>{},CancellationToken.None,
                    GigaVariant.ProImage,new GigaClient(server),new GigaWeb(search,3300,true));
                Console.WriteLine("{0} ms: {1} {2}",timer.ElapsedMilliseconds,answer.Headline,string.Join(" ",answer.Boxes));
                int y=new[]{555,536,206}[i];
                Verify(answer.Boxes.Count==1 && answer.Boxes[0].Top<=y && answer.Boxes[0].Bottom>=y &&
                    (i==0 ? answer.Headline.Contains("800") && answer.Links.Count==1 && server.questions==0 :
                    i==1 ? answer.Headline.Contains("5") && server.questions==0 && search.requests==0 :
                    answer.Headline.Contains("MU(X)/MU(Y)") && answer.Boxes[0].Width>435 && server.questions>0),"original screenshot "+(i+1)+" answer and marker without site feedback");
            }
        }
    }
}

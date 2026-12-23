using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Web.Script.Serialization;

namespace Focus
{
    internal static partial class Tests
    {
        static int count;
        static void Verify(bool valid,string name)
        {
            if (!valid) throw new Exception("FAILED: "+name);
            count++;
            Console.WriteLine("  PASS  "+name);
        }
        private static void TestBalance(Rectangle box, List<Line> options)
        {
            var token=CancellationToken.None;
            var data=new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(
                Search.Request(new byte[]{137,80,78,71},Mode.Balance));
            Verify((string)data["tool_choice"]=="auto" && (int)data["max_tool_calls"]==1 &&
                (bool)data["stream"] && !(bool)data["store"],"one optional search, streaming on");
            Verify(Matching.SimpleQuestion(new List<Line>{new Line("1990-2000",box)})==null,"ignore year ranges");
            Verify(Matching.SimpleQuestion(new List<Line>{new Line("Какое выражение больше?",box),new Line("3 + 5",box)})==null,"do not solve an option");
            Verify(Matching.SimpleQuestion(new List<Line>{new Line("Сколько будет 5 + 2?",box),new Line("А. 4",box),new Line("Б. 8",box)})==null,"arithmetic mismatch falls back to model");
            Verify(Matching.Find(new Pick{Text="Париж",Hint=box},options.Concat(options).ToList(),true).IsEmpty &&
                Matching.Find(new Pick{Text="Лондон",Hint=box},options,true).IsEmpty,"no speculative marker");
            string events=
                "data: {\"type\":\"response.output_text.delta\",\"delta\":\"Б. Ма\"}\n"+
                "data: {\"type\":\"response.output_text.delta\",\"delta\":\"рс\\n\"}\n"+
                "data: {\"type\":\"response.output_text.delta\",\"delta\":\"Объяснение.\\n@pick|Марс\\n@pick|Венера\"}\n"+
                "data: {\"type\":\"response.completed\",\"response\":{\"output\":[{\"type\":\"web_search_call\",\"status\":\"completed\"}]}}\n";
            var visible=new List<string>();
            var answer=Search.ReadEvents(new StringReader(events),new System.Drawing.Size(1000,480),Mode.Balance,
                t=>visible.Add(t),token).GetAwaiter().GetResult();
            Verify(visible.Single()=="Б. Марс" && answer.Text=="Б. Марс Объяснение." &&
                answer.Engine=="Баланс + поиск","first complete line, no partial words or control data");
            Verify(answer.Picks.Single().Text=="Марс","ignore conflicting marker");
            Verify(MockQuestion.Report(answer,TimeSpan.FromMilliseconds(4000)).Contains("Верно.") &&
                MockQuestion.Report(new Answer { Headline="Венера" },TimeSpan.FromMilliseconds(4100)).Contains("дольше 4 с") &&
                !MockQuestion.Report(new Answer { Headline="Не Марс" },TimeSpan.Zero).Contains("Верно."),"probe checks time and answer independently");
            Verify(!Overlay.ProgressLabel("Баланс",TimeSpan.FromMilliseconds(3900),null).Contains("больше") &&
                Overlay.ProgressLabel("Баланс",TimeSpan.FromMilliseconds(4000),null).Contains("больше") &&
                Overlay.ProgressLabel("Баланс",TimeSpan.FromSeconds(6),TimeSpan.FromSeconds(2)).Contains("2,00"),"delay and first-line timer");
            using (var fixture=MockQuestion.Image())
            {
                var rows=Reader.Read(fixture,token).GetAwaiter().GetResult();
                var r=Matching.Find(answer.Picks[0],rows,true);
                Verify(Matching.SimpleQuestion(rows)==null && r.Top>=230 && r.Bottom<315,"probe image OCR selects the expected option");
            }
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                if (args.Length==1 && (args[0]=="bench" || args[0]=="bench-gemini"))
                    return Benchmark(args[0]=="bench-gemini").GetAwaiter().GetResult();
                if (args.Length==7 && args[0]=="quiz-batch")
                {
                    CheckQuizBatch(args).GetAwaiter().GetResult();
                    return 0;
                }
                if (args.Length==4 && args[0]=="quiz-screens")
                {
                    CheckScreens(args).GetAwaiter().GetResult();
                    return 0;
                }
                if (args.Contains("quiz-web"))
                {
                    CheckQuizWeb().GetAwaiter().GetResult();
                    return 0;
                }
                if (args.Length==3 && args[0]=="ocr-fixture")
                {
                    for (int i=1;i<=2;i++)
                    using (var image=new Bitmap(args[i]))
                    using (var area=image.Clone(new Rectangle(0,110,image.Width,920),System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                    {
                        var timer=Stopwatch.StartNew();
                        var provider=new FakeGiga();
                        var web=new FakeSearch();
                        var answer=Overlay.ProcessImage(area,Mode.GigaChat,fakeKey,true,t=>{},CancellationToken.None,
                            GigaVariant.ProImage,new GigaClient(provider),new GigaWeb(web,50)).GetAwaiter().GetResult();
                        Console.WriteLine("Frame to answer: "+timer.ElapsedMilliseconds+" ms");
                        Verify(provider.grants==0 && web.calls==0,"no external requests");
                        var rows=Reader.Read(area,CancellationToken.None).GetAwaiter().GetResult()
                            .Where(l=>l.Box.Left<1000 && l.Box.Top<(i==1?650:600)).ToList();
                        var quiz=Quiz.Extract(rows);
                        Verify(quiz!=null && quiz.Options.Count==4 && rows.All(l=>!l.Text.ToLowerInvariant().Contains("верно")),
                            "four choices without feedback or solution");
                        Verify(answer.Boxes.Single()==quiz.Options[i==1?0:2].Box && quiz.CheckEconomics().Headline==answer.Headline,
                            "correct row with and without feedback");
                        Console.WriteLine(answer.Text);
                        Console.WriteLine("marked area "+answer.Boxes[0]);
                    }
                    return 0;
                }
                if (args.Contains("giga-check"))
                {
                    var client=GigaClient.For(args.Contains("direct"));
                    Console.WriteLine(client.CheckConnection(CancellationToken.None).GetAwaiter().GetResult());
                    return 0;
                }
                if (args.Contains("giga-tls12") || args.Contains("giga-tls"))
                {
                    TestGigaTls(args.Contains("giga-tls12"),args.Contains("direct")).GetAwaiter().GetResult();
                    return 0;
                }
                if (args.Contains("giga-network"))
                {
                    TestGigaConnection().GetAwaiter().GetResult();
                    return 0;
                }
                var tok=CancellationToken.None;
                var box=new Rectangle(100,70,70,20);
                var options=new List<Line> { new Line("А. Рим",new Rectangle(100,40,70,20)), new Line("В. Париж",box) };
                Verify(Matching.Find(new Pick { Text="Париж" },options)==box,"title matching");
                Verify(Matching.Find(new Pick { Text="Париж" },options.Concat(options).ToList()).IsEmpty,"ambiguous match suppression");
                Verify(Matching.Find(new Pick { Text="B. Париж", Hint=box },options)==box,"Cyrillic option label");
                Verify(Matching.Calculate(new List<Line>{new Line("7,5 × 4 = ?",box)}).Text.EndsWith("30"),"decimal multiplication");
                Verify(Matching.Calculate(new List<Line>{new Line("5 : 0",box)}).Boxes.Count==0,"division by zero");
                Verify(Matching.Calculate(new List<Line>{new Line("4 + 4 * 6",box)})==null,"reject partial calculation");
                Verify(Search.Question(new List<Line>{new Line("Вопрос 2 из 4",box),new Line("Что такое фотосинтез?",box),new Line("A. Круговорот",box)})=="фотосинтез","question extraction");
                var fake="data: {\"type\":\"response.output_text.delta\",\"delta\":\"Париж\"}\n\n"+
                    "data: {\"type\":\"response.completed\",\"response\":{\"output\":[{\"type\":\"web_search_call\"},{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"Париж.\\n@pick|Париж|100,350,170,450\",\"annotations\":[{\"type\":\"url_citation\",\"url\":\"https://example.org/test\"},{\"type\":\"url_citation\",\"url\":\"file:///C:/bad\"}]}]}]}}\n";
                string partial="";
                var result=Search.ReadEvents(new StringReader(fake),new System.Drawing.Size(1000,200),Mode.Web,s=>partial=s,tok).GetAwaiter().GetResult();
                Verify(partial=="Париж" && result.Text=="Париж.","streaming and hidden service lines");
                Verify(result.Picks.Single().Hint==box && result.Links.Count==1,"image scaling and safe links");
                bool failed=false;
                try { Search.ReadEvents(new StringReader("data: {\"type\":\"response.failed\"}"),new System.Drawing.Size(1,1),Mode.Web,s=>{},tok).GetAwaiter().GetResult(); }
                catch (Notice) { failed=true; }
                Verify(failed,"incomplete response handling");
                using (var bmp = new Bitmap(640,300))
                using (var g = Graphics.FromImage(bmp))
                using (var font = new Font("Segoe UI",28,GraphicsUnit.Pixel))
                {
                    g.Clear(Color.White);
                    g.DrawString("Сколько будет 18 + 24 ?\n\nA. 36\nB. 42\nC. 48",font,Brushes.Black,40,20);
                    var a=Overlay.ProcessImage(bmp,Mode.Local,"",true,t=>{},tok).GetAwaiter().GetResult();
                    Console.WriteLine(a.Text);
                    Verify(a.Text.EndsWith("42") && a.Boxes.Count==1 && a.Boxes[0].Top>=125 && a.Boxes[0].Top<160,"Windows OCR + calculation + correct row");
                    var times=new List<long>();
                    for (int i=0;i<10;i++)
                    {
                        var watch=Stopwatch.StartNew();
                        var balanced=Overlay.ProcessImage(bmp,Mode.Balance,"",true,t=>{},tok).GetAwaiter().GetResult();
                        times.Add(watch.ElapsedMilliseconds);
                        if (balanced.Boxes.Count!=1 || !balanced.Text.EndsWith("42")) throw new Exception("wrong local result");
                    }
                    times.Sort();
                    Console.WriteLine("Balance OCR, 10 warm runs: min={0} ms, median={1} ms, max={2} ms",times[0],(times[4]+times[5])/2,times[9]);
                    Verify(times[9]<4000,"balance local math latency");
                    var image=Search.Encode(bmp);
                    var body=Search.Request(image,Mode.Web);
                    Verify(body.Contains("web_search") && body.Contains("required") && body.Contains("data:image/png;base64,") && body.Contains("\"store\":false"),"image + web search payload");
                    Verify(!Search.Request(image,Mode.Fast).Contains("web_search"),"fast mode skips web");
                    using (var other=new Bitmap(bmp))
                    {
                        Verify(Overlay.Unchanged(bmp,other,a.Boxes),"same page");
                        using (var changed=Graphics.FromImage(other)) changed.FillRectangle(Brushes.Blue,a.Boxes[0]);
                        Verify(!Overlay.Unchanged(bmp,other,a.Boxes),"content changed during request");
                    }
                    using (var cancel=new CancellationTokenSource())
                    {
                        cancel.Cancel();
                        bool canceled=false;
                        try { Reader.Read(bmp,cancel.Token).GetAwaiter().GetResult(); }
                        catch (OperationCanceledException) { canceled=true; }
                        Verify(canceled,"OCR cancellation");
                    }
                }
                TestBalance(box,options);
                TestGiga().GetAwaiter().GetResult();
                TestProviders().GetAwaiter().GetResult();
                var test=new Options { Width=1234, Mark=false, Mode=Mode.Fast };
                var codec=new JavaScriptSerializer();
                var after=codec.Deserialize<Options>(codec.Serialize(test));
                Verify(after.Mode==Mode.Fast && !after.Mark && after.Width==1234 && after.Label=="Ctrl+Alt+F","settings roundtrip");
                Verify(codec.Deserialize<Options>("{\"Width\":650}").PanelHeight==108,"legacy settings keep original panel height");
                test.PanelHeight=167.5;
                Verify(codec.Deserialize<Options>(codec.Serialize(test)).PanelHeight==167.5,"panel height roundtrip");
                Verify(Overlay.PanelPixels(300,500,1.25)==300 && Overlay.PanelPixels(25,500,1.25)==98 &&
                    Overlay.PanelPixels(650,480,2)==480,"panel respects minimum and screen edge at different scales");
                test.Mode=Mode.Balance;
                Verify(codec.Deserialize<Options>(codec.Serialize(test)).Mode==Mode.Balance && (int)Mode.Fast==3,"new mode and old settings compatible");
                test.Key="temporary-value-for-local-checks";
                Verify(!codec.Serialize(test).Contains("temporary-value") && test.Key=="temporary-value-for-local-checks","key protection for current user");
                if (args.Contains("network"))
                {
                    using (var t=new CancellationTokenSource(25000))
                    {
                        var live=Search.Wiki(new List<Line>{new Line("Москва",box)},t.Token).GetAwaiter().GetResult();
                        Verify(live.Text.Contains("Москва") && live.Links.Count>0,"live Wikipedia search");
                    }
                }
                TestFeatures().GetAwaiter().GetResult();
                TestNewQuizzes().GetAwaiter().GetResult();
                TestFollowUp().GetAwaiter().GetResult();
                var app = new Application();
                app.Resources=(ResourceDictionary)Desktop.View("Theme");
                TestGigaSettings();
                TestProviderSettings();
                TestKeyGuides();
                TestSettingsScroll();
                TestFeatureUI(args.Contains("render"));
                TestQuizSettings();
                TestNewSettings();
                TestExample();
                var view=new Overlay();
                TestQuickMenu(view);
                Verify(view.Window.Icon!=null && view.Window.Icon.Width>=128 &&
                    view.Window.Item<System.Windows.Controls.Image>("BrandIcon").Source==view.Window.Icon,
                    "classic icon loaded for the application and title bar");
                var prefs=(Window)Desktop.View("Settings");
                Verify(prefs.Title.Contains("Настройки") && view.Window.Topmost,"UI resources and topmost flag");
                Verify(view.Window.FindName("AnswerGrip") is System.Windows.Controls.Primitives.Thumb &&
                    ((System.Windows.Controls.RowDefinition)view.Window.FindName("AnswerRow")).Height.Value==Options.DefaultPanelHeight,
                    "separate answer resize grip");
                Console.WriteLine(count+" checks passed");
                return 0;
            }
            catch(Exception ex) { Console.WriteLine(ex); return 1; }
        }
    }
}

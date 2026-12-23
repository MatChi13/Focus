using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace Focus
{
    internal static partial class Tests
    {
        // Compare the visible answer and the screen coordinates independently.
        private static int[] AnswerRows(Answer a,string[] r)
        {
            var key=ExampleQuiz("Какие варианты перечислены?",r.Skip(1).Take(4).Select((s,i)=>"АБВГ"[i]+". "+s).ToArray());
            if (key.MultiCandidate(a))
            {
                var rows=key.Multiple(new Answer {Headline=a.Headline,Text=a.Headline});
                if (rows!=null) return rows.Select(l=>key.Options.IndexOf(l)).ToArray();
                return new int[0];
            }
            var match=key.Match(a.Headline);
            return match==null?new int[0]:new[]{key.Options.IndexOf(match)};
        }

        private static async Task<int> Benchmark(bool live)
        {
            var file=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Benchmark.html");
            var bank=File.ReadAllText(file).Split(new[]{"id=\"bank\">","</script>"},StringSplitOptions.None)[1];
            var seen=new HashSet<string>();
            int good=0, multi=0, errors=0, correct=0, before4=0, before5=0, aligned=0;
            string key="test-Gemini";
            var config=new ServiceSettings {Model="gemini-3.1-flash-lite",TextOnly=true,FormulaImages=true,Automatic=true,Balance=true};
            if (live)
            {
                var settings=Options.Load();
                settings.Mode=Mode.Gemini;
                config=settings.Service(Mode.Gemini).Copy();
                config.Automatic=settings.AutoDepth(config.Model);
                Console.WriteLine("Gemini / {0} / {1}. 100 cards, up to 200 potentially BILLABLE requests. {2}. {3}",
                    config.Model,settings.CurrentPlan,config.TextOnly?(config.FormulaImages?"OCR + formula images":"OCR only"):"Card images",
                    config.Balance?(config.WikiFallback?"DuckDuckGo + Wikipedia":"DuckDuckGo"):"No web search");
                Console.WriteLine("Type RUN-100 to start, anything else cancels.");
                if (Console.ReadLine()!="RUN-100") return 2;
                key=Provider.ValidateKey(Mode.Gemini,settings.ActiveKey);
            }
            foreach (string row in bank.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries))
            {
                if (row.StartsWith("# ")) continue;
                var r=row.Split('|');
                if (r.Length!=6 || !seen.Add(r[0]) || r.Skip(1).Take(4).Distinct().Count()!=4)
                    throw new InvalidDataException(row);
                var expected=r[5].Select(c=>c-'1').ToArray();
                if (expected.Length==0 || expected.Distinct().Count()!=expected.Length ||
                    expected.Any(i=>i<0 || i>3) || Quiz.MultiInstruction(r[0])!=(expected.Length>1))
                    throw new InvalidDataException(row);
                if (expected.Length>1) multi++;
                using (var screen=new Bitmap(1550,670))
                using (var paint=Graphics.FromImage(screen))
                using (var title=new Font("Segoe UI",34,FontStyle.Bold,GraphicsUnit.Pixel))
                using (var font=new Font("Segoe UI",32,GraphicsUnit.Pixel))
                using (var timeout=new CancellationTokenSource(live?40000:8000))
                {
                    paint.Clear(Color.White);
                    paint.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    if (paint.MeasureString(r[0],title,1440).Height>202) throw new InvalidDataException("Title too tall: "+row);
                    paint.DrawString(r[0],title,Brushes.Black,new RectangleF(50,15,1440,205));
                    for (int i=0;i<4;i++)
                    {
                        paint.DrawRectangle(Pens.LightSteelBlue,40,230+104*i,1470,85);
                        paint.DrawString("АБВГ"[i]+". "+r[i+1],font,Brushes.Black,70,249+i*104);
                    }
                    paint.Flush();
                    var mock=live?null:new ModelMock(Mode.Gemini,string.Join(" • ",expected.Select(i=>r[i+1])));
                    var profile=config.Copy();
                    var clock=System.Diagnostics.Stopwatch.StartNew();
                    try
                    {
                        var a=await Overlay.ProcessImage(screen,Mode.Gemini,key,true,t=>{},timeout.Token,
                            web:live?null:new GigaWeb(new QuizSearch()),profile:profile,
                            providerClient:live?null:new ProviderClient(mock),example:true);
                        clock.Stop();
                        if (!live && (mock.count<1 || mock.count>2)) throw new InvalidOperationException("Request count");
                        int[] selected=AnswerRows(a,r);
                        bool right=expected.SequenceEqual(selected);
                        bool marked=!a.SuppressMarker && selected.Length>0 && selected.Length==a.Boxes.Count &&
                            selected.All(i=>a.Boxes.Count(b=>b.Top>=230+i*104 && b.Bottom<=315+i*104 && b.Width>0)==1);
                        if (marked) aligned++;
                        if (right) correct++;
                        if (right && marked) good++;
                        if (live)
                        {
                            if (clock.Elapsed.TotalMilliseconds<=4000) before4++;
                            if (clock.Elapsed.TotalMilliseconds<=5000) before5++;
                            Console.WriteLine("#{0} {1} ms | answer={2} | expected={3} | aligned={4}",seen.Count,clock.ElapsedMilliseconds,
                                string.Join("",selected.Select(i=>(i+1).ToString())),r[5],marked);
                        }
                        else if (!right || !marked)
                        {
                            var lines=await Reader.Read(screen,timeout.Token);
                            Console.WriteLine("#{0}: {1} | OCR: {2}",seen.Count,a.Headline,string.Join(" / ",lines.Select(l=>l.Text)));
                        }
                    }
                    catch(Exception e)
                    {
                        errors++;
                        Console.WriteLine("#{0} {1}",seen.Count,e.GetType().Name);
                        if (live && errors>2) { Console.WriteLine("Stopped early. Error target exceeded."); return 1; }
                    }
                }
            }
            if (live)
            {
                Console.WriteLine("Live / {0}: correct={1}, <=4s={2}, <=5s={3}, aligned={4}, errors={5}, correct + marked={6}",
                    seen.Count,correct,before4,before5,aligned,errors,good);
                return seen.Count==100 && correct>=95 && before4>=85 && before5>=95 && aligned>=98 && errors<=2?0:1;
            }
            Console.WriteLine("Offline, simulated replies. Cards: {0}, multiple: {1}, exact marker sets: {2}, errors: {3}",seen.Count,multi,good,errors);
            return seen.Count==100 && multi==29 && good>=98 && errors<=2?0:1;
        }
    }
}

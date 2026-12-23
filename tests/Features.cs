using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Focus
{
    internal static partial class Tests
    {
        private sealed class CatalogMock : HttpMessageHandler
        {
            internal bool auth;
            internal int status=200;
            internal string response="{\"data\":[],\"models\":[]}";
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                var url=request.RequestUri;
                string credential=url.Host=="api.anthropic.com"?"x-api-key":url.Host.StartsWith("generativelanguage.")?"x-goog-api-key":"Authorization";
                bool github=url.Host=="api.github.com";
                if (url.Scheme!="https" || request.Method!=HttpMethod.Get || request.Content!=null ||
                    (github ? url.AbsolutePath!="/repos/MatChi13/Focus/releases/latest" : !url.AbsolutePath.EndsWith("/models") && url.AbsolutePath!="/api/v1/key") ||
                    url.AbsoluteUri.Contains("test-only") || (auth?!request.Headers.GetValues(credential).Single().EndsWith("test-only"):
                    request.Headers.Contains("Authorization") || request.Headers.Contains("x-api-key") || request.Headers.Contains("x-goog-api-key")))
                    throw new Exception("Unexpected probe");
                return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status){Content=new StringContent(response)});
            }
        }
        static async Task TestFeatures()
        {
            var token=CancellationToken.None;
            var handler=new CatalogMock();
            using (var client=new HttpClient(handler))
            {
                foreach(var mode in new[]{Mode.Balance,Mode.Gemini,Mode.Claude,Mode.OpenRouter,Mode.DeepSeek})
                {
                    handler.auth=true;
                    Verify((await Diagnostics.Probe(mode,"test-only",false,token,client)).Contains("подтверждён"),"catalog only "+mode);
                    handler.auth=false;
                    Verify((await Diagnostics.Probe(mode,null,false,token,client)).Contains("не отправлялся"),"no keys in network test "+mode);
                }
                handler.auth=true;
                handler.response="<html>Login</html>";
                Verify(!(await Diagnostics.Probe(Mode.Gemini,"test-only",false,token,client)).Contains("подтверждён"),"reject captive portal");
                handler.status=401;
                Verify((await Diagnostics.Probe(Mode.Claude,"test-only",false,token,client)).Contains("401"),"diagnose rejected key");
                handler.auth=false;
                handler.status=200;
                handler.response="{\"tag_name\":\"v0.10.0\",\"html_url\":\"https://invalid.example/\"}";
                Verify(await Diagnostics.LatestVersion(token,client)>Diagnostics.Current && Diagnostics.VersionLabel=="Фокус 0.2.0","numeric release comparison");
                foreach(var raw in new[]{"{\"tag_name\":\"v1.0.0\",\"draft\":true}","{\"tag_name\":\"v1.0.0\",\"prerelease\":true}","{\"tag_name\":\"../x\"}"})
                {
                    bool rejected=false;
                    try {Diagnostics.ParseVersion(raw);} catch(Notice){rejected=true;}
                    Verify(rejected,"stable version tag only");
                }
            }
            Verify(Diagnostics.NetworkHelp(new HttpRequestException("test-only",new WebException(null,WebExceptionStatus.NameResolutionFailure))).Contains("DNS")
                && Diagnostics.NetworkHelp(new WebException(null,WebExceptionStatus.TrustFailure)).Contains("TLS")
                && !Diagnostics.NetworkHelp(new Exception("test-only")).Contains("test-only"),"network diagnostics and no raw errors");
            var q=ExampleQuiz("Выберите два простых числа.","☐ 12","☐ 13","☐ 15","☐ 17");
            var plain=ExampleQuiz("Выберите все подходящие варианты:","Один","Два","Три");
            Verify(plain!=null && plain.Options.Count==3,"unlabelled multi-select prompt");
            var pair=new Answer {Headline="17 • 13",Text="17 • 13"};
            Verify(q.MarkMultiple(pair,true) && pair.Boxes.SequenceEqual(new[]{q.Options[1].Box,q.Options[3].Box}),"unordered checkbox answers, both marked");
            foreach (string choice in new[]{"13","13 • 11","13 • 13","13 • 17 • 15","Б • Г"})
            {
                var wrong=new Answer {Headline=choice,Text=choice};
                Verify(q.MarkMultiple(wrong,true) && wrong.SuppressMarker && wrong.Boxes.Count==0,"reject incomplete or inconsistent set "+choice);
            }
            var badTags=new Answer {Headline="13 • 17",Text="13 • 17"};
            badTags.Picks.Add(new Pick{Text="13"});
            Verify(q.Multiple(badTags)==null,"no partial tags");
            var data=ExampleQuiz("Какая пара подходит?","20, 10","20, 5","5, 20");
            Verify(!data.MultiCandidate(new Answer{Headline="20, 10"}),"commas do not split an option");
            foreach (var mode in new[]{Mode.Gemini,Mode.GigaChat,Mode.Fast,Mode.DeepSeek})
            {
                var o=new Options{Mode=mode};
                foreach (var plan in new[]{Plan.Balance,Plan.Precise,Plan.Fast})
                {
                    o.CurrentPlan=plan;
                    Verify(o.Copy().CurrentPlan==plan,"retain profile "+mode+" "+plan);
                }
            }
            var lines=new List<Line>{new Line("Какие города находятся в Европе?",new System.Drawing.Rectangle(0,0,450,30))};
            for(int j=0;j<4;j++) lines.Add(new Line(new[]{"А. Париж","Б. Токио","В. Вена","Г. Сеул"}[j],new System.Drawing.Rectangle(0,65+60*j,220,30)));
            foreach (var plan in new[]{Plan.Fast,Plan.Balance,Plan.Precise})
            {
                var mock=new ModelMock(Mode.Gemini,"Париж • Вена");
                var web=new QuizSearch();
                var profile=new ServiceSettings{Model="gemini-3.1-flash-lite",Balance=plan!=Plan.Fast,Precise=plan==Plan.Precise,TextOnly=true,Automatic=true};
                var a=await new ProviderClient(mock).Ask(Mode.Gemini,profile,"test-Gemini",null,new System.Drawing.Size(480,400),
                    Task.FromResult(lines),t=>{},token,new GigaWeb(web),t=>{});
                Verify(mock.count==(plan==Plan.Precise?2:1) && (plan==Plan.Fast?web.requests==0:web.requests>0) &&
                    mock.body.Contains("\"reasoning_effort\":\""+(plan==Plan.Fast?"minimal":plan==Plan.Balance?"low":"high")+"\"") &&
                    a.Picks.Count==2 && Quiz.Extract(lines).Multiple(a).Length==2,"request policy and stream "+plan);
            }
            Verify(Search.Request(new byte[]{137},Mode.Web).Contains("\"search_context_size\":\"high\"") &&
                !Search.Request(new byte[]{137},Mode.Fast).Contains("web_search"),"OpenAI expanded and fast tools");
        }

        static void TestQuickMenu(Overlay view)
        {
            var input=new Options { Mode=Mode.Web };
            Options selected=null;
            var popup=view.BuildMenu(input,o=>selected=o);
            var stack=(StackPanel)((Border)popup.Child).Child;
            var groups=stack.Children.OfType<System.Windows.Controls.Primitives.UniformGrid>().ToArray();
            Verify(groups.Length==2 && groups[0].Children.Count==8 && groups[1].Children.Count==3,"quick menu services and three plans");
            var click=new RoutedEventArgs(Button.ClickEvent);
            ((Button)groups[0].Children[2]).RaiseEvent(click);
            Verify(selected.Mode==Mode.Gemini && selected.LastOpenAI==Mode.Web && input.Mode==Mode.Web,"switch to Gemini without losing previous OpenAI plan");
            ((Button)groups[1].Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(selected.Mode==Mode.Fast && input.Mode==Mode.Web,"quick plan selection isolated until commit");
        }

        static void TestFeatureUI(bool render)
        {
            var o=new Options{Mode=Mode.Gemini};
            o.ActiveKey="test-only";
            Options saved=null;
            var w=new Preferences(null,o,false,v=>{saved=v.Copy();return false;}).Dialog;
            var theme=w.Item<ComboBox>("ThemeChoice");
            var root=(FrameworkElement)w.Content;
            var panel=((SolidColorBrush)w.FindResource("Panel")).Color;
            var plans=w.Item<ComboBox>("OpenMode");
            plans.SelectedIndex=(int)Plan.Precise;
            theme.SelectedIndex=1;
            Verify(((SolidColorBrush)w.FindResource("Panel")).Color!=panel && !o.Light &&
                w.Item<TextBlock>("VersionLabel").Text=="Фокус 0.2.0" && plans.Items.Count==3,"preview independent theme, profiles and version");
            w.Item<CheckBox>("Updates").IsChecked=true;
            w.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(saved.Light && saved.CheckUpdates && saved.CurrentPlan==Plan.Precise && !o.CheckUpdates,"save changes as one preference set");
            if (render)
            {
                w.Item<TextBlock>("Error").Visibility=Visibility.Collapsed;
                foreach(int i in new[]{0,1})
                {
                    theme.SelectedIndex=i;
                    root.Measure(new Size(492,1250));
                    root.Arrange(new Rect(0,0,492,Math.Min(1250,root.DesiredSize.Height)));
                    root.UpdateLayout();
                    var bitmap=new RenderTargetBitmap(492,(int)Math.Ceiling(root.ActualHeight),96,96,PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var enc=new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(bitmap));
                    using(var file=File.Create("publish/theme"+i+".png")) enc.Save(file);
                }
            }
            theme.SelectedIndex=0;
            Verify(((SolidColorBrush)w.FindResource("Panel")).Color==panel,"return to dark theme");
            w.Close();
        }
    }
}

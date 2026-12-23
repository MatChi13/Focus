using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Focus
{
    internal static partial class Tests
    {
        static readonly string fakeKey=Convert.ToBase64String(Encoding.ASCII.GetBytes("test-id:dummy-not-a-secret"));

        static async Task TestGigaConnection()
        {
            await Task.WhenAll(TestWebQuiz(),TestGigaTls());
        }

        static async Task TestGigaTls(bool tls12=false,bool direct=false)
        {
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var handler=GigaTls.Handler(direct);
            Console.WriteLine(direct?"Direct":"Windows network settings");
            if (tls12) handler.SslProtocols=System.Security.Authentication.SslProtocols.Tls12;
            var check=handler.ServerCertificateCustomValidationCallback;
            handler.ServerCertificateCustomValidationCallback=(request,cert,chain,errors)=>{
                bool accepted=check(request,cert,chain,errors);
                Console.WriteLine("{0} | {1} | {2} | {3} after "+timer.ElapsedMilliseconds+" ms",request.RequestUri.Host,errors,accepted,
                    string.Join(", ",chain.ChainStatus.Select(s=>s.Status.ToString())));
                if (accepted && check(request,cert,chain,errors | SslPolicyErrors.RemoteCertificateNameMismatch))
                    throw new Exception("Accepted name mismatch");
                return accepted;
            };
            using (var http=new HttpClient(handler) { Timeout=TimeSpan.FromSeconds(20) })
            foreach (string url in new[]{GigaClient.OAuth,GigaClient.Api+"models"})
            {
                timer.Restart();
                using (var request=new HttpRequestMessage(HttpMethod.Head,url))
                {
                    request.Headers.UserAgent.ParseAdd(GigaClient.Agent);
                    using (var response=await http.SendAsync(request))
                        Verify((int)response.StatusCode>=100,"TLS "+request.RequestUri.Host+" HTTP "+(int)response.StatusCode+" (no credentials)");
                }
            }
        }

        static async Task TestWebQuiz()
        {
            using (var sample=QuizCase.Samples[1].Image())
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var hits=await GigaWeb.Shared.Lookup(Reader.Read(sample,CancellationToken.None),null,CancellationToken.None);
                Console.WriteLine("Web: {0} ms, {1} results: {2}",timer.ElapsedMilliseconds,hits.Count,
                    string.Join(", ",hits.Select(h=>h.Url.Host)));
                if (hits.Count==0) Console.WriteLine(hits.Reason);
                Verify(hits.Count>0,"live DuckDuckGo search for marginal product quiz");
            }
        }

        private sealed class FakeGiga : HttpMessageHandler
        {
            internal int grants,uploads,deletes,questions,failCode;
            internal int probes;
            internal string brokenPath;
            internal bool deletionError,broken;
            internal string lastQuestion;
            internal Action cancel;
            internal Func<Task> onAuth;
            internal Func<Task> onDraft;
            internal bool mistake;
            internal string[] responses;
            readonly string file=Guid.NewGuid().ToString();
            static HttpResponseMessage Reply(string body,string kind="application/json")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content=new StringContent(body,Encoding.UTF8,kind) };
            }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var uri=request.RequestUri;
                if (request.Headers.UserAgent.ToString()!=GigaClient.Agent) throw new Exception("missing user-agent");
                if (request.Method==HttpMethod.Head)
                {
                    if (request.Headers.Authorization!=null || request.Content!=null ||
                        (uri.AbsoluteUri!=GigaClient.OAuth && uri.AbsoluteUri!=GigaClient.Api+"models"))
                        throw new Exception("unexpected probe content or address");
                    probes++;
                    if (uri.AbsolutePath==brokenPath) throw new HttpRequestException("probe failed");
                    return new HttpResponseMessage(uri.AbsoluteUri==GigaClient.OAuth ? HttpStatusCode.MethodNotAllowed : HttpStatusCode.Unauthorized);
                }
                if (request.Method!=HttpMethod.Post || uri.Scheme!="https") throw new Exception("bad method");
                if (uri.AbsolutePath==brokenPath)
                    throw new HttpRequestException(fakeKey,new WebException("private",new System.IO.IOException("inner"),
                        WebExceptionStatus.SendFailure,null));
                if (uri.AbsoluteUri=="https://ngw.devices.sberbank.ru:9443/api/v2/oauth")
                {
                    Guid requestId;
                    if (request.Headers.Authorization.ToString()!="Basic "+fakeKey ||
                        !Guid.TryParse(request.Headers.GetValues("RqUID").Single(),out requestId) ||
                        await request.Content.ReadAsStringAsync()!="scope=GIGACHAT_API_PERS")
                        throw new Exception("bad grant");
                    grants++;
                    if (onAuth!=null) await onAuth();
                    return Reply("{\"access_token\":\"mock"+grants+"\",\"expires_at\":"+DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeMilliseconds()+"}");
                }
                if (uri.Host!="api.giga.chat" || request.Headers.Authorization.ToString()!="Bearer mock"+grants)
                    throw new Exception("bad token or target");
                if (uri.AbsolutePath=="/v1/files")
                {
                    var parts=(MultipartFormDataContent)request.Content;
                    if (parts.Count()!=2 || parts.First().Headers.ContentType.MediaType!="image/png" ||
                        (await parts.First().ReadAsByteArrayAsync())[0]!=137 || await parts.Last().ReadAsStringAsync()!="general")
                        throw new Exception("bad multipart");
                    uploads++;
                    return Reply("{\"id\":\""+file+"\"}");
                }
                if (uri.AbsolutePath=="/v1/files/"+file+"/delete")
                {
                    deletes++;
                    if (deletionError) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    return Reply("{\"deleted\":true}");
                }
                if (uri.AbsolutePath!="/v1/chat/completions") throw new Exception("bad path");
                questions++;
                lastQuestion=await request.Content.ReadAsStringAsync();
                if (lastQuestion.Contains(fakeKey) || !lastQuestion.Contains("\"stream\":true")) throw new Exception("bad request");
                if (questions==1 && onDraft!=null) await onDraft();
                if (cancel!=null) { cancel(); token.ThrowIfCancellationRequested(); }
                if (failCode!=0)
                {
                    var code=(HttpStatusCode)failCode; failCode=0;
                    return new HttpResponseMessage(code);
                }
                if (broken) return Reply("data: {\"choices\":[{\"delta\":{\"content\":\"Б.\"}}]}\n","text/event-stream");
                if (responses!=null)
                {
                    var message=new {content=responses[questions-1]};
                    return Reply(new JavaScriptSerializer().Serialize(new {choices=new[]{new {message=message,finish_reason="stop"}}}));
                }
                if (mistake && questions==1)
                    return Reply("{\"choices\":[{\"message\":{\"content\":\"А. Венера\\nПояснение.\\n@pick|Венера\"},\"finish_reason\":\"stop\"}]}");
                if (!lastQuestion.Contains("attachments"))
                    return Reply("{\"choices\":[{\"message\":{\"content\":\"Б. Марс\\n@pick|Марс\"},\"finish_reason\":\"stop\"}]}");
                if (!lastQuestion.Contains("\"attachments\":[\""+file+"\"]")) throw new Exception("bad attachment");
                return Reply("data: {\"choices\":[{\"delta\":{\"content\":\"Б. Ма\"}}]}\n\n"+
                    "data: {\"choices\":[{\"delta\":{\"content\":\"рс\\n\"}}]}\n\n"+
                    "data: {\"choices\":[{\"delta\":{\"content\":\"Пояснение.\\n@pick|Марс\"},\"finish_reason\":\"stop\"}]}\n\n"+
                    "data: [DONE]\n\n","text/event-stream");
            }
        }

        private sealed class FakeSearch : HttpMessageHandler
        {
            internal readonly TaskCompletionSource<bool> started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal bool clean;
            internal int calls;
            internal HttpStatusCode status=HttpStatusCode.OK;
            internal string html=Result;
            internal const string Result="<a class=\"result__a\" href=\"//duckduckgo.com/l/?uddg=https%3A%2F%2Fexample.org%2Fmars&amp;rut=123\">Марс &amp; планеты</a>"+
                "<a class=\"result__snippet\" href=\"https://example.org/mars\">Красная планета — это <b>Марс</b>.</a>";
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
            {
                calls++;
                string query=Uri.UnescapeDataString(request.RequestUri.Query);
                clean=request.RequestUri.Host=="html.duckduckgo.com" && request.Method==HttpMethod.Get && request.Content==null &&
                    request.Headers.Authorization==null && !query.Contains(fakeKey) && query.Contains("планет") && !query.Contains("Венера");
                started.TrySetResult(true);
                using (ct.Register(()=>release.TrySetCanceled())) await release.Task;
                return new HttpResponseMessage(status){Content=new StringContent(html,Encoding.UTF8,"text/html")};
            }
        }

        static async Task TestParallel()
        {
            var token=CancellationToken.None;
            var rows=new List<Line>{new Line("Какую планету называют Красной планетой?",System.Drawing.Rectangle.Empty),
                new Line("А. Венера",System.Drawing.Rectangle.Empty)};
            var ocr=Task.FromResult(rows);
            var clean=GigaWeb.Parse(FakeSearch.Result+FakeSearch.Result+FakeSearch.Result.Replace("example.org","127.0.0.1"));
            Verify(clean.Count==1 && clean[0].Title=="Марс & планеты" && clean[0].Snippet.EndsWith("это Марс.") &&
                clean[0].Url.AbsoluteUri=="https://example.org/mars","search URL decoding, snippet, deduplication and unsafe link exclusion");
            Verify(GigaWeb.Query(rows)=="Какую планету называют Красной планетой" &&
                GigaWeb.Query(new List<Line>{new Line("Почта user@example.org",System.Drawing.Rectangle.Empty)})=="" &&
                GigaWeb.Query(new List<Line>{new Line("Authorization "+fakeKey,System.Drawing.Rectangle.Empty)})=="",
                "search query excludes choices and suppresses obvious secrets");

            var search=new FakeSearch();
            var stub=new FakeGiga {mistake=true};
            stub.onDraft=async ()=>{
                if (await Task.WhenAny(search.started.Task,Task.Delay(1500))!=search.started.Task)
                    throw new Exception("Search did not start in parallel");
            };
            var visible=new List<string>();
            using (var image=MockQuestion.Image())
            {
                var result=await Overlay.ProcessImage(image,Mode.GigaChat,fakeKey,true,line=>{
                    visible.Add(line); search.release.TrySetResult(true);
                },token,GigaVariant.ProImage,new GigaClient(stub),new GigaWeb(search));
                Verify(search.clean && search.calls==1 && visible.SequenceEqual(new[]{"А. Венера","Б. Марс"}) && stub.questions==2,
                    "web and generation run concurrently, first answer without waiting for search");
                Verify(result.Links.Single().Host=="example.org" && result.Boxes.Single().Top>=230 &&
                    stub.lastQuestion.Contains("Красная планета") && stub.lastQuestion.Contains("Венера") &&
                    stub.uploads==1 && stub.deletes==1 && result.WebNote.Contains("уточнён"),
                    "web evidence corrects the marked row, one upload and one cleanup");
            }

            var size=new System.Drawing.Size(900,300);
            var early=new FakeSearch();
            early.release.SetResult(true);
            var seen=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            stub=new FakeGiga {onAuth=async ()=>{
                if (await Task.WhenAny(seen.Task,Task.Delay(1500))!=seen.Task) throw new Exception("missing preview");
                await Task.Delay(40);
            }};
            var one=await new GigaClient(stub).Ask(fakeKey,GigaVariant.ProText,null,"Вопрос",size,t=>{},token,
                new GigaWeb(early),ocr,t=>seen.TrySetResult(t.Contains("example.org")));
            Verify(seen.Task.Result && stub.questions==1 && stub.lastQuestion.Contains("Красная планета") &&
                !stub.lastQuestion.Contains("Веб-поиск отключён") && one.Links.Count==1 && one.WebNote==null,
                "search ready during OAuth: preview and one generation with sources");

            var slow=new FakeSearch();
            stub=new FakeGiga();
            var timed=await new GigaClient(stub).Ask(fakeKey,GigaVariant.LiteText,null,"Вопрос",size,t=>{},token,
                new GigaWeb(slow,150),ocr);
            Verify(timed.Headline=="Б. Марс" && timed.Links.Count==0 && timed.WebNote.Contains("без веб-проверки") &&
                stub.questions==1 && slow.release.Task.IsCanceled,"bounded search timeout keeps the first answer");

            var failed=new FakeSearch();
            stub=new FakeGiga();
            var fallback=await new GigaClient(stub).Ask(fakeKey,GigaVariant.ProText,null,"Вопрос",size,t=>{
                stub.failCode=429;
                failed.release.TrySetResult(true);
            },token,new GigaWeb(failed),ocr);
            Verify(stub.questions==2 && fallback.Headline=="Б. Марс" && fallback.WebNote.Contains("не завершена") &&
                fallback.Engine.Contains("без проверки"),"failed verification preserves and labels the first answer");

            using (var stop=new CancellationTokenSource())
            {
                var pending=new FakeSearch();
                stub=new FakeGiga { onDraft=async ()=>{await Task.WhenAny(pending.started.Task,Task.Delay(1500));} };
                bool canceled=false;
                try
                {
                    await new GigaClient(stub).Ask(fakeKey,GigaVariant.ProImage,new byte[]{137,80},null,size,
                        t=>stop.Cancel(),stop.Token,new GigaWeb(pending),ocr);
                }
                catch(OperationCanceledException) { canceled=true; }
                Verify(canceled && pending.release.Task.IsCanceled && stub.deletes==1 && stub.questions==1,
                    "cancel during search stops both tasks and removes uploaded file");
            }
        }

        static Quiz ExampleQuiz(string question,params string[] choices)
        {
            var lines=new List<Line>{new Line(question,new System.Drawing.Rectangle(10,10,850,35))};
            for(int i=0;i<choices.Length;i++)
                lines.Add(new Line(choices[i],new System.Drawing.Rectangle(40,80+i*70,500,30)));
            return Quiz.Extract(lines);
        }

        static async Task TestQuiz()
        {
            string earnings="После расходов остается 95 тыс. руб. в месяц. Альтернатива — работа за 65 тыс. и сдача склада за 45 тыс. Что выгоднее?";
            string formula="45 + 65 = 110 тыс. > 95 тыс.";
            var income=ExampleQuiz(earnings,"Оставить склад, 95 > 65","То же самое",formula);
            var sum=income.CheckEconomics();
            Verify(sum.Headline==formula && sum.Text.Contains("15 тыс.") && sum.Boxes.Single()==income.Options[2].Box,
                "combined earnings with different values and reordered choices");
            Verify(ExampleQuiz(earnings.Replace(" и "," или "),formula,"Другой вариант").CheckEconomics()==null &&
                ExampleQuiz(earnings.Replace("45 тыс.","45 млн"),formula,"Другое").CheckEconomics()==null &&
                ExampleQuiz(earnings,formula,formula).CheckEconomics()==null &&
                ExampleQuiz(earnings,"65 + 45 = 105 тыс. > 95 тыс.","Другой вариант").CheckEconomics()==null,
                "reject incompatible alternatives, units, duplicate or false equations");
            const string crossing="Где пересекаются кривые AP и MP?";
            var product=ExampleQuiz(crossing,"В максимуме AP","В максимуме общего продукта","В начале координат");
            Verify(product.CheckEconomics().Boxes.Single()==product.Options[0].Box &&
                ExampleQuiz(crossing.Replace("пересекаются","не пересекаются"),"В максимуме AP","Другое").CheckEconomics()==null &&
                ExampleQuiz(crossing,"В максимуме MP","В максимуме общего продукта").CheckEconomics()==null,
                "MP/AP relation without fixed row, abstain on a negative or missing option");
            Verify(Quiz.OnlyLabel("В") && Quiz.OnlyLabel("B.") && Quiz.OnlyLabel("Ответ: В") &&
                product.IsAmbiguous("вариант 2") && !Quiz.OnlyLabel("В максимуме AP") &&
                !ExampleQuiz("Какое число чётное?","2","3").IsAmbiguous("2"),"ambiguous labels versus actual choices");
            Verify(!ExampleQuiz("Какая фигура на рисунке?","Круг","Квадрат").CanReviewText(),"retain image for visual verification");
            var token=CancellationToken.None;
            using (var image=MockQuestion.Image())
            {
                var stub=new FakeGiga {responses=new[]{"В","Марс\nЕго называют красной планетой из-за цвета поверхности."}};
                var blocked=new FakeSearch {status=(HttpStatusCode)429};
                blocked.release.SetResult(true);
                var visible=new List<string>();
                var result=await Overlay.ProcessImage(image,Mode.GigaChat,fakeKey,true,visible.Add,token,
                    GigaVariant.ProImage,new GigaClient(stub),new GigaWeb(blocked));
                Verify(visible.Single()=="Марс" && result.Boxes.Single().Top>=230 && result.WebNote.Contains("429") &&
                    stub.questions==2 && stub.uploads==1 && stub.deletes==1 && !stub.lastQuestion.Contains("attachments") &&
                    stub.lastQuestion.Contains("choices") && stub.lastQuestion.Contains("Венера"),
                    "no search results: replace bare letter with independent OCR review and restore marker");
                stub=new FakeGiga {responses=new[]{"B","В"}};
                visible.Clear();
                bool rejected=false;
                try {
                    await Overlay.ProcessImage(image,Mode.GigaChat,fakeKey,true,visible.Add,token,
                        GigaVariant.ProImage,new GigaClient(stub),new GigaWeb(blocked));
                }
                catch (Notice ex) { rejected=ex.Message.Contains("обозначение"); }
                Verify(rejected && visible.Count==0 && stub.questions==2 && stub.deletes==1,
                    "never display or highlight a bare B or В, including after retry");
                stub=new FakeGiga {responses=new[]{"Венера","Б. Марс\nЦвет поверхности дал ему такое название."}};
                var corrected=await Overlay.ProcessImage(image,Mode.GigaChat,fakeKey,true,visible.Add,token,
                    GigaVariant.ProImage,new GigaClient(stub),new GigaWeb(blocked));
                Verify(visible.Single()=="Б. Марс" && corrected.Headline=="Б. Марс" && corrected.Boxes.Single().Top>=230 && stub.questions==2,
                    "short unsupported option rechecked even when search is unavailable");
            }
        }

        static async Task TestGigaRoutes()
        {
            using (var standard=GigaTls.Handler())
            using (var direct=GigaTls.Handler(true))
                Verify(standard.UseProxy && !direct.UseProxy && !direct.AllowAutoRedirect && !direct.UseCookies &&
                    direct.ServerCertificateCustomValidationCallback==standard.ServerCertificateCustomValidationCallback &&
                    standard.ServerCertificateCustomValidationCallback!=null && GigaClient.For(true)!=GigaClient.For(false),
                    "direct GigaChat is isolated and retains certificate validation");
            var ct=CancellationToken.None;
            var size=new System.Drawing.Size(800,600);
            foreach (var path in new[]{"/api/v2/oauth","/v1/files","/v1/chat/completions"})
            {
                var fake=new FakeGiga {brokenPath=path};
                var failed=new GigaClient(fake);
                string message="";
                try { await failed.Ask(fakeKey,GigaVariant.ProImage,new byte[]{137},null,size,t=>{},ct); }
                catch (Notice ex) { message=ex.Message; }
                bool auth=path=="/api/v2/oauth";
                bool chat=path=="/v1/chat/completions";
                Verify(message.Contains(auth?"ngw.devices.sberbank.ru:9443":"api.giga.chat:443") &&
                    message.Contains(auth?"авторизация":chat?"запрос к модели":"загрузка снимка") &&
                    !message.Contains(fakeKey) && !message.Contains(auth?"api.giga.chat":"9443") && fake.deletes==(chat?1:0),
                    "correct server, no credential in error and cleanup for "+path);
            }
            var stub=new FakeGiga();
            var client=new GigaClient(stub,true);
            await client.Ask(fakeKey,GigaVariant.ProText,null,"Тест",size,t=>{},ct);
            var result=await client.CheckConnection(ct);
            Verify(stub.probes==2 && stub.grants==1 && stub.questions==1 &&
                result.Contains("ngw.devices.sberbank.ru:9443 — есть связь") && result.Contains("api.giga.chat:443 — есть связь"),
                "anonymous HTTPS checks even with cached bearer, no quiz or upload");
            stub.brokenPath="/v1/models";
            result=await client.CheckConnection(ct);
            Verify(stub.probes==4 && result.Contains("9443 — есть связь") && result.Contains("api.giga.chat:443") &&
                result.Contains("отключите") && !result.Contains("api.giga.chat:443 — есть связь"),
                "healthy OAuth and broken API reported separately on the direct route");
            using (var stop=new CancellationTokenSource())
            {
                stop.Cancel();
                bool cancelled=false;
                try { await client.CheckConnection(stop.Token); }
                catch (OperationCanceledException) { cancelled=true; }
                Verify(cancelled,"canceled GigaChat connectivity check");
            }
        }

        static async Task TestGiga()
        {
            await TestQuizReview();
            await TestGigaRoutes();
            await TestQuiz();
            await TestParallel();
            Verify(GigaTls.KnownOrigin(new Uri(GigaClient.Api)) && GigaTls.KnownOrigin(new Uri(GigaClient.OAuth)) &&
                !GigaTls.KnownOrigin(new Uri("https://api.giga.chat.invalid/")) && !GigaTls.KnownOrigin(new Uri("http://api.giga.chat/")) &&
                !GigaTls.KnownOrigin(new Uri("https://api.giga.chat:444/")) && !GigaTls.KnownOrigin(new Uri("https://www.example.com/")),
                "GigaChat CA scope restricted to precise HTTPS origins");
            var stub=new FakeGiga();
            var client=new GigaClient(stub);
            var token=CancellationToken.None;
            Verify(!GigaClient.IsAuthorizationKey("sk-test") && GigaClient.NormalizeKey(" Basic "+fakeKey)==fakeKey,"GigaChat credential format");
            using (var shot=MockQuestion.Image())
            {
                var lines=new List<string>();
                var answer=await Overlay.ProcessImage(shot,Mode.GigaChat,fakeKey,true,lines.Add,token,GigaVariant.ProImage,client);
                Verify(stub.grants==1 && stub.uploads==1 && stub.deletes==1 && stub.lastQuestion.Contains("GigaChat-2-Pro") &&
                    stub.lastQuestion.Contains("attachments"),"GigaChat authorization, upload, attachment and removal");
                Verify(lines.Single()=="Б. Марс" && answer.Text=="Б. Марс Пояснение." && answer.Boxes.Single().Top>=230,
                    "GigaChat streaming, first line and OCR marker");
                var text=await Overlay.ProcessImage(shot,Mode.GigaChat,fakeKey,true,t=>{},token,GigaVariant.LiteText,client);
                Verify(stub.grants==1 && stub.uploads==1 && !stub.lastQuestion.Contains("attachments") &&
                    stub.lastQuestion.IndexOf("Марс",StringComparison.OrdinalIgnoreCase)>=0 && stub.lastQuestion.Contains("\"GigaChat-2\"") && text.Boxes.Count==1,
                    "GigaChat OCR only, token reuse and JSON response");
                var image=Search.Encode(shot);
                stub.failCode=401;
                await client.Ask(fakeKey,GigaVariant.MaxText,null,"Вопрос",shot.Size,t=>{},token);
                Verify(stub.questions==4 && stub.grants==2 && stub.lastQuestion.Contains("GigaChat-2-Max"),"GigaChat renew on 401");
                stub.failCode=402;
                bool failed=false;
                try { await client.Ask(fakeKey,GigaVariant.MaxImage,image,null,shot.Size,t=>{},token); }
                catch(Notice ex) { failed=ex.Message.Contains("лимит"); }
                Verify(failed && stub.questions==5 && stub.deletes==2,"GigaChat quota error and cleanup without retry");
                using (var stop=new CancellationTokenSource())
                {
                    stub.cancel=stop.Cancel;
                    bool canceled=false;
                    try { await client.Ask(fakeKey,GigaVariant.ProImage,image,null,shot.Size,t=>{},stop.Token); }
                    catch(OperationCanceledException) { canceled=true; }
                    Verify(canceled && stub.deletes==3,"GigaChat cleanup after cancellation");
                    stub.cancel=null;
                }
                stub.deletionError=true;
                var warned=await client.Ask(fakeKey,GigaVariant.MaxImage,image,null,shot.Size,t=>{},token);
                Verify(warned.Text.Contains(GigaClient.CleanupWarning),"GigaChat unconfirmed deletion warning");
                stub.broken=true;
                failed=false;
                try { await client.Ask(fakeKey,GigaVariant.ProText,null,"Вопрос",shot.Size,t=>{},token); }
                catch(Notice ex) { failed=ex.Message.Contains("неполный"); }
                Verify(failed,"GigaChat truncated stream");
                failed=false;
                try { await client.Ask(fakeKey,GigaVariant.LiteText,image,"  ",shot.Size,t=>{},token); }
                catch(Notice) { failed=true; }
                Verify(failed && stub.questions==8 && stub.uploads==4,"no image fallback on empty OCR");
            }
        }

        static void TestGigaSettings()
        {
            var prefs=new Options { Mode=Mode.GigaChat, GigaKey=fakeKey, Key="sk-sample", GigaChoice=GigaVariant.MaxImage };
            var codec=new JavaScriptSerializer();
            string saved=codec.Serialize(prefs);
            var copy=codec.Deserialize<Options>(saved);
            Verify(!saved.Contains(fakeKey) && !saved.Contains("sk-sample") && copy.ActiveKey==fakeKey &&
                copy.Key=="sk-sample" && copy.GigaChoice==GigaVariant.MaxImage,"GigaChat and OpenAI stored separately with DPAPI");
            Options savedPrefs=null;
            var dialog=new Preferences(null,copy,false,o=>{ savedPrefs=o.Copy(); return false; }).Dialog;
            var direct=dialog.Item<CheckBox>("GigaDirect");
            Verify(direct.IsChecked==false && dialog.Item<DockPanel>("GigaNetwork").Visibility==Visibility.Visible,
                "system connection retained for previous settings");
            direct.IsChecked=true;
            dialog.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(!copy.GigaDirect && savedPrefs!=null && codec.Deserialize<Options>(codec.Serialize(savedPrefs)).GigaDirect,
                "per-GigaChat route only committed on save");
            var model=dialog.Item<ComboBox>("GigaModel");
            var other=dialog.Item<PasswordBox>("Secret");
            var giga=dialog.Item<PasswordBox>("GigaSecret");
            Verify(model.Items.Count==6 && model.SelectedIndex==1 && giga.Visibility==Visibility.Visible &&
                other.Visibility==Visibility.Collapsed && giga.Password.Length==0,"GigaChat settings and blank password field");
            model.SelectedIndex=(int)GigaVariant.LiteText;
            Verify(dialog.Item<TextBlock>("Hint").Text.Contains("только текст"),"GigaChat text privacy hint");
            var online=dialog.Item<ComboBox>("OpenMode");
            Verify(online.SelectedIndex==(int)Plan.Fast && online.Visibility==Visibility.Visible,"legacy GigaChat settings keep web off");
            online.SelectedIndex=(int)Plan.Balance;
            copy.GigaBalance=true;
            var backup=dialog.Item<CheckBox>("GigaWiki");
            Verify(backup.Visibility==Visibility.Visible && backup.IsChecked==false && !copy.GigaWiki,
                "optional Wikipedia lookup is off for legacy settings");
            backup.IsChecked=true;
            dialog.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(savedPrefs.GigaWiki && savedPrefs.GigaBalance && savedPrefs.GigaDirect &&
                dialog.Item<TextBlock>("Hint").Text.Contains("Википедия") &&
                codec.Deserialize<Options>(codec.Serialize(savedPrefs)).GigaWiki,
                "GigaChat backup lookup disclosure and persistence");
            Verify(dialog.Item<TextBlock>("Hint").Text.Contains("DuckDuckGo") &&
                codec.Deserialize<Options>(codec.Serialize(copy)).GigaBalance,"Balance disclosure and persistence");
            giga.Password="sk-invalid";
            dialog.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(dialog.Item<TextBlock>("Error").Text==GigaClient.KeyError,"reject invalid GigaChat key on save");
            dialog.Item<RadioButton>("Balance").IsChecked=true;
            Verify(backup.Visibility==Visibility.Collapsed && dialog.Item<DockPanel>("GigaNetwork").Visibility==Visibility.Collapsed &&
                online.SelectedIndex==(int)Plan.Balance && other.Visibility==Visibility.Visible && other.Password.Length==0 && giga.Visibility==Visibility.Collapsed &&
                dialog.Item<DockPanel>("GigaPanel").Visibility==Visibility.Collapsed,"switching providers isolates keys");
            other.Password=fakeKey;
            dialog.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(dialog.Item<TextBlock>("Error").Text.Contains("Выберите GigaChat"),"reject GigaChat key in OpenAI settings");
            dialog.Close();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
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
        private sealed class ModelMock : HttpMessageHandler
        {
            internal Mode Mode;
            internal bool plain,broken,truncateFirst;
            internal string choice,body;
            internal int count,code=200,firstCode,retrySeconds;
            internal Action cancel;
            internal ModelMock(Mode mode,string value) {Mode=mode;choice=value;}
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token)
            {
                count++;
                var host=Mode==Mode.Claude?"api.anthropic.com":Mode==Mode.Gemini?"generativelanguage.googleapis.com":
                    Mode==Mode.DeepSeek?"api.deepseek.com":"openrouter.ai";
                if (req.Method!=HttpMethod.Post || req.RequestUri.Host!=host || req.RequestUri.Scheme!="https" ||
                    req.RequestUri.Query!="") throw new Exception("wrong provider origin");
                string credential="test-"+Mode;
                bool claude=Mode==Mode.Claude;
                if (claude)
                {
                    if (req.Headers.GetValues("x-api-key").Single()!=credential || req.Headers.Authorization!=null ||
                        !req.Headers.Contains("anthropic-version") || req.RequestUri.AbsolutePath!="/v1/messages")
                        throw new Exception("incorrect Anthropic protocol");
                }
                else if (req.Headers.Authorization.ToString()!="Bearer "+credential ||
                    !req.RequestUri.AbsolutePath.EndsWith("/chat/completions")) throw new Exception("incorrect chat protocol");
                body=await req.Content.ReadAsStringAsync();
                if (body.Contains(credential) || body.Contains("Эталон") || body.Contains("Экономическая прибыль —") ||
                    !body.Contains("\"stream\":true")) throw new Exception("unexpected request body");
                if (cancel!=null) {cancel();token.ThrowIfCancellationRequested();}
                var serializer=new JavaScriptSerializer();
                string answer=choice+"\nКраткое объяснение.\n@pick|"+choice.Replace(" • ","\n@pick|");
                string result;
                if (plain)
                {
                    result=claude?serializer.Serialize(new {content=new[]{new {type="text",text=answer}},stop_reason="end_turn"}) :
                        serializer.Serialize(new {choices=new[]{new{message=new{content=answer},finish_reason="stop"}}});
                }
                else
                {
                    result=": ignore\n\ndata: "+(claude?
                        serializer.Serialize(new {type="content_block_delta",delta=new {type="text_delta",text=answer}}):
                        serializer.Serialize(new {choices=new[]{new{delta=new{content=answer}}}}))+"\n\n";
                    if (!broken && !(truncateFirst && count==1)) result+=claude?"data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\"}}\n\ndata: {\"type\":\"message_stop\"}\n":"data: [DONE]\n";
                }
                var response=new HttpResponseMessage((HttpStatusCode)(count==1 && firstCode>0?firstCode:code)) {
                    Content=new StringContent(result,Encoding.UTF8,plain?"application/json":"text/event-stream")
                };
                if (retrySeconds>0) response.Headers.RetryAfter=new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retrySeconds));
                return response;
            }
        }

        static async Task TestProviders()
        {
            var token=CancellationToken.None;
            foreach (var task in QuizCase.Samples)
            using (var picture=task.Image())
            {
                var lines=await Reader.Read(picture,token);
                var quiz=Quiz.Extract(lines);
                Console.WriteLine("OCR "+task.Topic+": "+string.Join(" | ",lines.Select(l=>l.Text)));
                Verify(quiz!=null && quiz.Options.Count==4 && quiz.Question.Contains("?") &&
                    task.Choices.All(c=>quiz.Match(c)!=null) &&
                    quiz.CheckEconomics()==null && Matching.SimpleQuestion(lines)==null,"cloud fixture: "+task.Topic);
                string expected=task.Choices[task.Expected];
                var fake=new ModelMock(Mode.DeepSeek,expected);
                var profile=new ServiceSettings{TextOnly=true};
                var visible=new List<string>();
                var result=await Overlay.ProcessImage(picture,Mode.DeepSeek,"test-DeepSeek",true,visible.Add,token,
                    profile:profile,providerClient:new ProviderClient(fake));
                Verify(fake.count==1 && fake.body.Contains("Распознанный текст") && !fake.body.Contains("image_url") &&
                    visible.Single()==expected && result.Headline==expected && result.Picks.Single().Text==expected &&
                    task.RightRow(result),"streamed answer and OCR marker: "+task.Topic);
            }
            var sample=QuizCase.Samples[1];
            using (var image=sample.Image())
            {
                byte[] bytes=Search.Encode(image);
                var local=Reader.Read(image,token);
                await local;
                foreach (var provider in Provider.All)
                {
                    var mode=provider.Type;
                    string key="test-"+mode;
                    string expected=sample.Choices[sample.Expected];
                    var fake=new ModelMock(mode,expected);
                    var client=new ProviderClient(fake);
                    var profile=new ServiceSettings();
                    var line=new List<string>();
                    var answer=await client.Ask(mode,profile,key,bytes,image.Size,local,line.Add,token,null,null);
                    Verify(answer.Engine==mode.ToString() && answer.Picks.Single().Text==expected && line.Single()==expected &&
                        fake.body.Contains(provider.DefaultModel) && fake.body.Contains(mode==Mode.Claude?"\"media_type\":\"image/png\"":"data:image/png;base64,"),
                        mode+" image and streaming response");
                    fake.plain=true; profile.TextOnly=true; profile.Model="alternative-v1";
                    answer=await client.Ask(mode,profile,key,bytes,image.Size,local,t=>{},token,null,null);
                    Verify(answer.Headline==expected && fake.body.Contains("alternative-v1") && !fake.body.Contains("base64") && !fake.body.Contains("image_url"),
                        mode+" text-only and custom model");
                    fake.plain=false;fake.broken=true;
                    bool failed=false;
                    try {await client.Ask(mode,profile,key,bytes,image.Size,local,t=>{},token,null,null);}
                    catch (Notice e){failed=e.Message.Contains("неполный");}
                    Verify(failed,mode+" truncated stream");
                    fake.code=401;
                    failed=false;
                    try {await client.Ask(mode,profile,key,bytes,image.Size,local,t=>{},token,null,null);}
                    catch(Notice e) {failed=e.Message.Contains("401") && !e.Message.Contains(key);}
                    Verify(failed,mode+" credential-safe errors");
                    using (var source=new CancellationTokenSource())
                    {
                        fake.cancel=source.Cancel;
                        var stopped=false;
                        try {await client.Ask(mode,profile,key,bytes,image.Size,local,t=>{},source.Token,null,null);}
                        catch(OperationCanceledException){stopped=true;}
                        Verify(stopped,mode+" cancellation");
                    }
                }
                var search=new FakeSearch { html=FakeSearch.Result.Replace("Марс &amp; планеты","Предельный продукт работника")
                    .Replace("Красная планета — это <b>Марс</b>.","Средний продукт — выпуск в расчёте на одного работника.") };
                search.release.SetResult(true);
                var server=new ModelMock(Mode.Gemini,sample.Choices[sample.Expected]);
                var web=await new ProviderClient(server).Ask(Mode.Gemini,new ServiceSettings{Balance=true},"test-Gemini",bytes,
                    image.Size,local,t=>{},token,new GigaWeb(search),null);
                Verify(search.calls==1 && server.count<=2 && server.body.Contains("example.org") && web.Links.Single().Host=="example.org",
                    "independent web review for added providers");
            }
        }

        static void TestProviderSettings()
        {
            var options=new Options {Mode=Mode.Web,Key="secret-test-open",GigaKey=fakeKey};
            foreach (var p in Provider.All)
            {
                options.Mode=p.Type;
                options.ActiveKey="secret-test-"+p.Type;
                options.Service(p.Type).Model="model-"+p.Type;
            }
            var json=new JavaScriptSerializer();
            string stored=json.Serialize(options);
            Verify(!stored.Contains("secret-test") && !stored.Contains(fakeKey),"no plaintext keys in settings");
            var copy=json.Deserialize<Options>(stored);
            foreach (var p in Provider.All)
            {
                copy.Mode=p.Type;
                Verify(copy.ActiveKey=="secret-test-"+p.Type && copy.Service(p.Type).Model=="model-"+p.Type,
                    p.Type+" settings round-trip");
            }
            var initial=copy.Copy();
            initial.Service(copy.Mode).Secret="";
            Verify(copy.ActiveKey=="secret-test-OpenRouter","cancel isolates edited profiles");
            bool rejected=false;
            try {Provider.ValidateKey(Mode.DeepSeek,"sk-ant-test");} catch(Notice) {rejected=true;}
            Verify(rejected,"reject known wrong-provider key");
            copy.Mode=Mode.Web;
            Options captured=null;
            var w=new Preferences(null,copy,false,o=>{captured=o.Copy();return false;}).Dialog;
            Verify(w.Item<ComboBox>("OpenMode").SelectedIndex==1 && w.Item<DockPanel>("OpenPanel").Visibility==Visibility.Visible,
                "original OpenAI web mode preserved");
            foreach (var p in Provider.All)
            {
                w.Item<RadioButton>(p.Type.ToString()).IsChecked=true;
                var field=w.Item<Grid>("Passwords").Children.OfType<PasswordBox>().Single(b=>b.Visibility==Visibility.Visible);
                Verify(field.Password=="" && w.Item<TextBox>("ModelId").Text=="model-"+p.Type,
                    p.Type+" separate visible credential and selected model");
                field.Password="replacement-"+p.Type;
            }
            w.Item<RadioButton>("Gemini").IsChecked=true;
            w.Item<ComboBox>("OpenMode").SelectedIndex=(int)Plan.Balance;
            w.Item<CheckBox>("TextOnly").IsChecked=true;
            w.Item<TextBox>("ModelId").Text="custom-mode";
            w.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(captured!=null && captured.Mode==Mode.Gemini && captured.ActiveKey=="replacement-Gemini" &&
                captured.Service(Mode.Gemini).TextOnly && captured.Service(Mode.Gemini).Model=="custom-mode" && captured.ParallelWeb &&
                !captured.Service(Mode.DeepSeek).Balance && captured.GigaKey==fakeKey && captured.Key=="secret-test-open",
                "save per-service model, data type, search and key");
            w.Item<Button>("Forget").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(captured.Mode==Mode.Local && captured.Service(Mode.Gemini).Secret=="" &&
                captured.Service(Mode.Claude).Secret!="" && copy.Service(Mode.Gemini).Secret!="","remove only selected key");
            w.Close();
        }
    }
}

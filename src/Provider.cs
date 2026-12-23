using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Drawing;

namespace Focus
{
    internal sealed class ServiceSettings
    {
        public string Secret="",Model="";
        public bool TextOnly, Balance, FormulaImages, WikiFallback, Precise;
        public bool? Automatic;
        public Dictionary<string,string> Efforts=new Dictionary<string,string>();
        public string RouterModel;
        public string[] RouterLevels;
        internal ServiceSettings Copy()
        {
            var copy=(ServiceSettings)MemberwiseClone();
            copy.Efforts=Efforts==null ? new Dictionary<string,string>() : new Dictionary<string,string>(Efforts);
            return copy;
        }
    }

    internal sealed class Provider
    {
        internal readonly Mode Type;
        internal readonly string Endpoint,Variable,DefaultModel;
        private Provider(Mode type,string endpoint,string variable,string model)
        {
            Type=type; Endpoint=endpoint; Variable=variable; DefaultModel=model;
        }

        // Credentials can only go to the corresponding provider's fixed API origin.
        internal static readonly Provider[] All={
            new Provider(Mode.Gemini,"https://generativelanguage.googleapis.com/v1beta/openai/chat/completions","GEMINI_API_KEY","gemini-3.1-flash-lite"),
            new Provider(Mode.Claude,"https://api.anthropic.com/v1/messages","ANTHROPIC_API_KEY","claude-haiku-4-5"),
            new Provider(Mode.DeepSeek,"https://api.deepseek.com/chat/completions","DEEPSEEK_API_KEY","deepseek-flash"),
            new Provider(Mode.OpenRouter,"https://openrouter.ai/api/v1/chat/completions","OPENROUTER_API_KEY","qwen/qwen3-vl-30b-a3b-instruct")
        };
        internal static bool IsNew(Mode type) { return All.Any(p=>p.Type==type); }
        internal static Provider For(Mode type) { return All.Single(p=>p.Type==type); }
        internal static bool IsOpenAI(Mode type) { return type==Mode.Fast || type==Mode.Web || type==Mode.Balance; }
        internal static string Name(Mode type) { return IsOpenAI(type) ? "OpenAI" : type.ToString(); }

        internal static string ValidateKey(Mode mode,string value)
        {
            string key=(value??"").Trim();
            if (mode==Mode.GigaChat) return GigaClient.NormalizeKey(key);
            if (key.Length==0) throw new Notice("Введите ключ "+Name(mode)+" или выберите режим без ключа.");
            if (GigaClient.IsAuthorizationKey(key))
                throw new Notice("Похоже на Authorization Key. Выберите GigaChat и вставьте ключ в его поле.");
            if (key.Any(c=>c<33 || c>126)) throw new Notice("В ключе есть пробелы или недопустимые символы.");
            string owner=key.StartsWith("sk-ant-") ? "Claude" : key.StartsWith("sk-or-") ? "OpenRouter" :
                key.StartsWith("AIza") ? "Gemini" : key.StartsWith("sk-proj-") || key.StartsWith("sk-svcacct-") ? "OpenAI" : "";
            if (owner!="" && Name(mode)!=owner) throw new Notice("Этот ключ похож на ключ "+owner+". Проверьте выбранный сервис.");
            return key;
        }

        internal string ModelId(string value)
        {
            string model=(value??"").Trim();
            if (model.Length==0) return DefaultModel;
            if (model.Length>128 || !Regex.IsMatch(model,@"^[a-zA-Z0-9][a-zA-Z0-9./:_-]*$") || model.Contains("://") ||
                model.StartsWith("sk-") || model.StartsWith("AIza") || GigaClient.IsAuthorizationKey(model))
                throw new Notice("Укажите идентификатор модели "+Type+" или очистите поле для выбора стандартной модели.");
            return model;
        }

        internal static string Disclosure(Mode mode,ServiceSettings config)
        {
            string data=config.TextOnly ? "распознанный текст" : "снимок рамки";
            if (mode==Mode.Gemini && config.TextOnly && config.FormulaImages)
                data+=", для сложных формул — снимок всей рамки";
            return (mode==Mode.OpenRouter ? "OpenRouter передаст "+data+" провайдеру выбранной модели." :
                mode+" получит "+data+".")+(config.Balance ? " DuckDuckGo получит текст вопроса." : " Без веб-поиска.")+
                (mode==Mode.Gemini && config.Balance && config.WikiFallback?" При пустой выдаче Википедия получит ключевые слова.":"");
        }
    }

    internal sealed class ProviderClient
    {
        internal static readonly ProviderClient Shared=new ProviderClient(new HttpClientHandler {
            AllowAutoRedirect=false, UseCookies=false, AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        });
        private readonly HttpClient http;
        internal ProviderClient(HttpMessageHandler handler)
        {
            http=new HttpClient(handler){Timeout=Timeout.InfiniteTimeSpan};
        }

        private sealed class Part
        {
            public string type {get;set;}
            public string text {get;set;}
            public string content {get;set;}
            public string stop_reason {get;set;}
        }
        private sealed class Choice
        {
            public Part message {get;set;}
            public Part delta {get;set;}
            public string finish_reason {get;set;}
        }
        private sealed class Chunk
        {
            public Choice[] choices {get;set;}
            public Part[] content {get;set;}
            public Part delta {get;set;}
            public string type {get;set;}
            public string stop_reason {get;set;}
            public object error {get;set;}
        }

        private static string Body(Provider service,string model,ServiceSettings profile,QuizPrompt input,byte[] image)
        {
            bool claude=service.Type==Mode.Claude;
            var parts=new List<object>();
            if (image!=null)
            {
                string mime=image[0]==137 ? "image/png" : "image/jpeg";
                string data=Convert.ToBase64String(image);
                if (claude) parts.Add(new {type="image",source=new {type="base64",media_type=mime,data=data}});
                else parts.Add(new {type="image_url",image_url=new {url="data:"+mime+";base64,"+data}});
            }
            parts.Add(new {type="text",text=input.Question});
            var messages=new List<object>();
            var body=new Dictionary<string,object> {
                {"model",model},{"stream",true},{"max_tokens",900},{"messages",messages}
            };
            if (claude) body["system"]=input.SystemText;
            else messages.Add(new {role="system",content=input.SystemText});
            messages.Add(new {role="user",content=image==null?(object)input.Question:parts});
            Reasoning.Apply(body,service.Type,model,profile);
            return new JavaScriptSerializer {MaxJsonLength=16000000}.Serialize(body);
        }

        private static void Check(HttpResponseMessage res,Mode mode)
        {
            if (res.IsSuccessStatusCode) return;
            int code=(int)res.StatusCode;
            string help;
            switch(code)
            {
                case 401: help="Ключ не принят. Проверьте его в настройках."; break;
                case 402: case 429: help="Проверьте баланс и лимит запросов."; break;
                case 403: help="Проверьте доступ к сервису и выбранной модели."; break;
                case 503: help="Сервис временно недоступен. Повторите запрос позже."; break;
                case 400: case 404: case 413: case 422:
                    help="Проверьте название модели, уровень рассуждения и поддержку изображений. Попробуйте «Только текст»."; break;
                default: help="Сервис недоступен. Повторите позже."; break;
            }
            throw new Notice(mode+" (HTTP "+code+"). "+help);
        }

        private static string ReadPart(Mode mode,string json,out bool finished)
        {
            finished=false;
            Chunk chunk;
            try { chunk=new JavaScriptSerializer().Deserialize<Chunk>(json); }
            catch (Exception) { throw new Notice("Не удалось разобрать ответ "+mode+"."); }
            if (chunk==null || chunk.error!=null || chunk.type=="error")
                throw new Notice(mode+" прервал генерацию. Проверьте доступ к модели.");
            string stop=null,result="";
            if (mode==Mode.Claude)
            {
                if (chunk.type=="message_stop") finished=true;
                if (chunk.type=="content_block_delta" && chunk.delta!=null && chunk.delta.type=="text_delta")
                    result=chunk.delta.text;
                if (chunk.content!=null)
                    result=string.Concat(chunk.content.Where(p=>p.type=="text").Select(p=>p.text));
                stop=chunk.stop_reason??(chunk.delta==null ? null : chunk.delta.stop_reason);
            }
            else if (chunk.choices!=null && chunk.choices.Length>0)
            {
                var choice=chunk.choices[0];
                stop=choice.finish_reason;
                var part=choice.delta??choice.message;
                if (part!=null) result=part.content;
            }
            if (!string.IsNullOrEmpty(stop))
            {
                if (stop!="stop" && stop!="end_turn" && stop!="stop_sequence")
                    throw new Notice(mode+" не завершил ответ. Выделите один вопрос или смените модель.");
                finished=true;
            }
            return result??"";
        }

        private static async Task<Answer> Read(TextReader reader,bool plain,Mode mode,Size size,Action<string> progress,CancellationToken ct,
            bool retryTruncated)
        {
            bool done=false,sent=false;
            var output=new StringBuilder();
            if (plain) output.Append(ReadPart(mode,await reader.ReadToEndAsync(),out done));
            else
            {
                string line;
                while ((line=await reader.ReadLineAsync())!=null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:",StringComparison.Ordinal)) continue;
                    string payload=line.Substring(5).Trim();
                    if (payload.Length==0) continue;
                    if (payload=="[DONE]") {done=true; break;}
                    output.Append(ReadPart(mode,payload,out done));
                    if (!sent)
                    {
                        string current=output.ToString().TrimStart();
                        int nl=current.IndexOf('\n');
                        if (nl>0 && !current.StartsWith("@pick",StringComparison.OrdinalIgnoreCase))
                        {
                            string head=Search.CleanText(current.Substring(0,nl));
                            if (!Quiz.OnlyLabel(head)) {progress(head); sent=true;}
                        }
                    }
                    if (done) break;
                }
            }
            ct.ThrowIfCancellationRequested();
            // A complete first line is still provisional. Never turn an
            // interrupted stream into a finished answer or a marker.
            if (!done && !plain && retryTruncated) return null;
            if (!done) throw new Notice("Получен неполный ответ "+mode+". Повторите запрос.");
            return Search.Finish(new Answer {Engine=mode.ToString()},output.ToString(),size,true,sent,progress);
        }

        private static int RetryDelay(HttpResponseMessage response)
        {
            var hint=response.Headers.RetryAfter;
            if (hint==null) return 300;
            var wait=hint.Delta??(hint.Date.Value-DateTimeOffset.UtcNow);
            // Never ignore a longer server cooldown to meet our time target.
            if (wait.TotalMilliseconds>2000) return -1;
            return Math.Max(150,(int)Math.Ceiling(wait.TotalMilliseconds));
        }

        private async Task<Answer> Send(Provider service,string model,ServiceSettings profile,string key,Func<List<WebHit>,QuizPrompt> prompt,
            List<WebHit> hits,byte[] image,Size size,Action<string> progress,CancellationToken ct,bool review,Task<SearchResults> search)
        {
            bool addedSources=false;
            for (int attempt=0;;attempt++)
            using (var req=new HttpRequestMessage(HttpMethod.Post,service.Endpoint))
            {
                ct.ThrowIfCancellationRequested();
                if (attempt>0 && search!=null && search.Status==TaskStatus.RanToCompletion && search.Result.Count>0)
                {
                    hits=search.Result;
                    addedSources=true;
                }
                string body=Body(service,model,profile,prompt(hits),image);
                req.Headers.ExpectContinue=false;
                if (service.Type==Mode.Claude)
                {
                    req.Headers.Add("anthropic-version","2023-06-01");
                    req.Headers.Add("x-api-key",key);
                }
                else req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                req.Content=new StringContent(body,Encoding.UTF8,"application/json");
                using (var res=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct))
                {
                    bool canRetry=service.Type==Mode.Gemini && !review && attempt==0;
                    if (canRetry && res.StatusCode==HttpStatusCode.ServiceUnavailable)
                    {
                        int delay=RetryDelay(res);
                        if (delay>=0)
                        {
                            await Task.Delay(delay,ct);
                            continue;
                        }
                    }
                    Check(res,service.Type);
                    using (var stream=await res.Content.ReadAsStreamAsync())
                    using (var reg=ct.Register(()=>stream.Dispose()))
                    using (var reader=new StreamReader(stream,Encoding.UTF8))
                    {
                        var contentType=res.Content.Headers.ContentType;
                        var answer=await Read(reader,contentType!=null && contentType.MediaType=="application/json",service.Type,size,
                            progress,ct,canRetry && profile.Balance);
                        if (answer==null) continue;
                        answer.Retried=attempt>0;
                        answer.RetryUsedSources=addedSources;
                        return answer;
                    }
                }
            }
        }

        internal async Task<Answer> Ask(Mode mode,ServiceSettings profile,string credential,byte[] image,Size size,
            Task<List<Line>> local,Action<string> progress,CancellationToken ct,GigaWeb web,Action<string> preview,
            System.Diagnostics.Stopwatch elapsed=null)
        {
            var service=Provider.For(mode);
            string key=Provider.ValidateKey(mode,credential);
            string model=service.ModelId(profile.Model);
            if (profile.Automatic==true)
            {
                profile=profile.Copy();
                var plan=!profile.Balance?Plan.Fast:profile.Precise?Plan.Precise:Plan.Balance;
                profile.Efforts[model]=Options.Depth(mode,plan,model,profile,
                    local.Status==TaskStatus.RanToCompletion ? local.Result:null);
            }
            string text=null;
            if (profile.TextOnly)
            {
                image=null;
                text=string.Join("\n",(await local).Select(l=>l.Text));
                if (string.IsNullOrWhiteSpace(text)) throw new Notice("Не удалось распознать текст. Увеличьте масштаб страницы.");
            }
            else if (image==null || image.Length==0) throw new Notice("Нет снимка для отправки.");
            ct.ThrowIfCancellationRequested();
            Task<SearchResults> search=null;
            WebReview.Generate generate=(hits,quiz,review,textReview,show,token)=>{
                byte[] picture=textReview?null:image;
                return Send(service,model,profile,key,
                    sources=>new QuizPrompt(picture!=null,textReview?quiz.Question:text,sources,quiz,review),
                    hits,picture,size,show,token,review,search);
            };
            if (!profile.Balance)
            {
                var quiz=local.Status==TaskStatus.RanToCompletion?Quiz.Extract(local.Result):null;
                var result=await generate(null,quiz,false,false,line=>{
                    if (quiz==null ? !Quiz.OnlyLabel(line) : !quiz.IsAmbiguous(line)) progress(line);
                },ct);
                if (quiz!=null)
                {
                    if (quiz.IsAmbiguous(result.Headline)) throw new Notice("Получено только обозначение варианта. Включите «Баланс» для перепроверки.");
                    quiz.AttachPick(result);
                }
                return result;
            }
            using (var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct))
            try
            {
                search=(web??(mode==Mode.Gemini && profile.WikiFallback ? GigaWeb.Fallback : GigaWeb.Shared)).Lookup(local,preview,lifetime.Token,profile.Precise);
                var result=await WebReview.Run(mode.ToString(),generate,progress,search,local,ct,elapsed,profile.Precise);
                if (result.WebNote!=null) result.Text+="\n"+result.WebNote;
                return result;
            }
            finally { lifetime.Cancel(); }
        }
    }
}

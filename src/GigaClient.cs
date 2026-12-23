using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Focus
{
    internal enum GigaVariant { ProImage, MaxImage, LiteText, ProText, MaxText, UltraText }

    internal sealed partial class GigaClient
    {
        internal const string OAuth="https://ngw.devices.sberbank.ru:9443/api/v2/oauth";
        internal const string Api="https://api.giga.chat/v1/";
        internal const string KeyError="Вставьте Authorization Key из настроек GigaChat API. Нужен полный ключ для личного проекта.";
        internal const string CleanupWarning="Не удалось подтвердить удаление снимка. Проверьте хранилище GigaChat.";
        private static readonly GigaClient Shared=new GigaClient(GigaTls.Handler());
        private static readonly GigaClient Direct=new GigaClient(GigaTls.Handler(true),true);
        internal static GigaClient For(bool direct) { return direct ? Direct : Shared; }
        internal static void ForgetAll() { Shared.Forget(); Direct.Forget(); }

        private readonly HttpClient http;
        private readonly SemaphoreSlim authLock=new SemaphoreSlim(1);
        private readonly object cacheLock=new object();
        private string lastKeyHash, access;
        private DateTime expires;
        private int revision;

        private readonly bool direct;
        internal const string Agent="Focus/1.0";
        internal GigaClient(HttpMessageHandler handler,bool direct=false)
        {
            this.direct=direct;
            http=new HttpClient(handler) { Timeout=Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd(Agent);
        }

        internal static bool UsesImage(GigaVariant choice)
        {
            return choice==GigaVariant.ProImage || choice==GigaVariant.MaxImage;
        }

        internal static string Model(GigaVariant choice)
        {
            switch(choice)
            {
                case GigaVariant.ProImage: case GigaVariant.ProText: return "GigaChat-2-Pro";
                case GigaVariant.MaxImage: case GigaVariant.MaxText: return "GigaChat-2-Max";
                case GigaVariant.LiteText: return "GigaChat-2";
                case GigaVariant.UltraText: return "GigaChat-3-Ultra";
                default: throw new Notice("Выберите модель GigaChat в настройках.");
            }
        }

        internal static string Label(GigaVariant choice)
        {
            string name=Model(choice);
            if (name=="GigaChat-2") name+=" Lite";
            return name.Replace("GigaChat-","").Replace("-"," ")+(UsesImage(choice)?" · снимок":" · только текст");
        }

        internal static string NormalizeKey(string input)
        {
            string key=(input??"").Trim();
            if (key.StartsWith("Basic ",StringComparison.OrdinalIgnoreCase)) key=key.Substring(6).Trim();
            if (key.Length==0 || key.Length>2048 || key.Any(char.IsWhiteSpace)) throw new Notice(KeyError);
            try
            {
                byte[] raw=Convert.FromBase64String(key);
                try
                {
                    int colon=Array.IndexOf(raw,(byte)':');
                    if (colon<=0 || colon>=raw.Length-1 || raw.Any(c=>c<33 || c>126)) throw new Notice(KeyError);
                }
                finally { Array.Clear(raw,0,raw.Length); }
            }
            catch (FormatException) { throw new Notice(KeyError); }
            return key;
        }

        internal static bool IsAuthorizationKey(string input)
        {
            try { NormalizeKey(input); return true; }
            catch (Notice) { return false; }
        }

        private sealed class Grant
        {
            public string access_token { get; set; }
            public long expires_at { get; set; }
        }
        private sealed class UploadResult { public string id { get; set; } }
        private sealed class Message { public string content { get; set; } }
        private sealed class Choice
        {
            public Message message { get; set; }
            public Message delta { get; set; }
            public string finish_reason { get; set; }
        }
        private sealed class Completion
        {
            public Choice[] choices { get; set; }
            public object error { get; set; }
        }

        private static T Parse<T>(string json) where T:class
        {
            try
            {
                T result=new JavaScriptSerializer().Deserialize<T>(json);
                if (result!=null) return result;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (FormatException) { }
            throw new Notice("GigaChat прислал нечитаемый ответ. Повторите запрос.");
        }

        private static void Check(HttpResponseMessage response,bool auth)
        {
            if (response.IsSuccessStatusCode) return;
            int status=(int)response.StatusCode;
            if (auth && (status==401 || status==400 || status==403))
                throw new Notice("GigaChat не принял Authorization Key. Проверьте ключ и тип проекта. Поддерживаются физические лица.");
            if (status==401) throw new Notice("Ошибка авторизации GigaChat. Проверьте ключ в настройках.");
            if (status==402 || status==429) throw new Notice("Проверьте остаток токенов и лимит запросов GigaChat. Попробуйте позже.");
            if (status==404 || status==403) throw new Notice("Проверьте доступ к модели GigaChat. Попробуйте другую модель в настройках.");
            if (status==400 || status==422 || status==413) throw new Notice("GigaChat отклонил запрос. Уменьшите рамку или выберите режим «Только текст».");
            throw new Notice("GigaChat недоступен (HTTP "+status+"). Повторите позже.");
        }

        internal void Forget()
        {
            lock(cacheLock)
            {
                revision++;
                lastKeyHash=null;
                access=null;
                expires=DateTime.MinValue;
            }
        }

        private async Task<string> Token(string key,CancellationToken ct,string rejected=null)
        {
            string hash;
            using (var sha=SHA256.Create()) hash=Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(key)));
            await authLock.WaitAsync(ct);
            try
            {
                int version;
                lock(cacheLock)
                {
                    if (lastKeyHash==hash && access!=null && access!=rejected && DateTime.UtcNow.AddSeconds(60)<expires)
                        return access;
                    if (access==rejected) access=null;
                    version=revision;
                }
                using (var req=new HttpRequestMessage(HttpMethod.Post,OAuth))
                {
                    req.Headers.Authorization=new AuthenticationHeaderValue("Basic",key);
                    req.Headers.Add("RqUID",Guid.NewGuid().ToString("D"));
                    req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                    req.Headers.ExpectContinue=false;
                    req.Content=new StringContent("scope=GIGACHAT_API_PERS",Encoding.UTF8,"application/x-www-form-urlencoded");
                    using (var res=await Send(req,"авторизация",HttpCompletionOption.ResponseContentRead,ct))
                    {
                        Check(res,true);
                        Grant grant=Parse<Grant>(await res.Content.ReadAsStringAsync());
                        if (string.IsNullOrWhiteSpace(grant.access_token) || grant.access_token.Any(char.IsWhiteSpace))
                            throw new Notice("GigaChat не выдал токен доступа. Проверьте ключ.");
                        long timestamp=grant.expires_at;
                        if (timestamp>0 && timestamp<100000000000L) timestamp*=1000;
                        DateTime until=DateTime.UtcNow.AddMinutes(30);
                        if (timestamp>0 && timestamp<253402300800000L)
                        {
                            var server=DateTimeOffset.FromUnixTimeMilliseconds(timestamp).UtcDateTime;
                            if (server<until) until=server;
                        }
                        ct.ThrowIfCancellationRequested();
                        lock(cacheLock)
                        {
                            if (version==revision)
                            {
                                lastKeyHash=hash;
                                access=grant.access_token;
                                expires=until;
                            }
                        }
                        return grant.access_token;
                    }
                }
            }
            finally { authLock.Release(); }
        }

        // Only retry an explicit authorization failure, never an uncertain generation.
        private async Task<HttpResponseMessage> Post(string path,Func<HttpContent> content,
            string key,CancellationToken ct,bool stream=false)
        {
            string bearer=await Token(key,ct);
            for(int attempt=0;;attempt++)
            {
                ct.ThrowIfCancellationRequested();
                using (var req=new HttpRequestMessage(HttpMethod.Post,Api+path))
                {
                    req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",bearer);
                    req.Headers.ExpectContinue=false;
                    if (content!=null) req.Content=content();
                    string stage=path=="files"?"загрузка снимка":path=="chat/completions"?"запрос к модели":"удаление снимка";
                    var result=await Send(req,stage,stream?HttpCompletionOption.ResponseHeadersRead:
                        HttpCompletionOption.ResponseContentRead,ct);
                    if (attempt!=0 || result.StatusCode!=HttpStatusCode.Unauthorized) return result;
                    result.Dispose();
                }
                bearer=await Token(key,ct,bearer);
            }
        }

        private static HttpContent Form(byte[] bytes)
        {
            bool png=bytes[0]==137;
            var data=new MultipartFormDataContent();
            var file=new ByteArrayContent(bytes);
            file.Headers.ContentType=new MediaTypeHeaderValue(png?"image/png":"image/jpeg");
            data.Add(file,"file",png?"focus.png":"focus.jpeg");
            data.Add(new StringContent("general"),"purpose");
            return data;
        }

        private async Task<string> Upload(byte[] bytes,string key,CancellationToken ct)
        {
            using (var res=await Post("files",()=>Form(bytes),key,ct))
            {
                Check(res,false);
                var file=Parse<UploadResult>(await res.Content.ReadAsStringAsync());
                Guid id;
                if (!Guid.TryParseExact(file.id,"D",out id) || id==Guid.Empty)
                    throw new Notice("GigaChat не вернул идентификатор снимка. Проверьте хранилище сервиса.");
                return id.ToString("D");
            }
        }

        private async Task<bool> DeleteUpload(string id,string key)
        {
            // A user cancellation should not cancel deletion of the temporary upload.
            try
            {
                using (var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(5)))
                using (var res=await Post("files/"+id+"/delete",null,key,cleanup.Token))
                    return res.IsSuccessStatusCode || res.StatusCode==HttpStatusCode.NotFound;
            }
            catch (Exception) { return false; }
        }

        private static string Request(GigaVariant choice,string file,string text,List<WebHit> hits,Quiz quiz,bool review=false)
        {
            var prompt=new QuizPrompt(file!=null,text,hits,quiz,review);
            object input=file==null
                ? (object)new {role="user",content=prompt.Question}
                : new {role="user",content=prompt.Question,attachments=new[]{file}};
            return new JavaScriptSerializer().Serialize(new {
                model=Model(choice),
                messages=new object[] { new {role="system",content=prompt.SystemText},input },
                stream=true, update_interval=0, max_tokens=460, temperature=0.1
            });
        }

        private async Task<Answer> Generate(string key,string json,Size size,Action<string> progress,CancellationToken ct)
        {
            using (var res=await Post("chat/completions",()=>new StringContent(json,Encoding.UTF8,"application/json"),key,ct,true))
            {
                Check(res,false);
                using (var stream=await res.Content.ReadAsStreamAsync())
                using (var reg=ct.Register(()=>stream.Dispose()))
                using (var reader=new StreamReader(stream,Encoding.UTF8))
                {
                    bool plain=res.Content.Headers.ContentType!=null && res.Content.Headers.ContentType.MediaType=="application/json";
                    return await Read(reader,plain,size,progress,ct);
                }
            }
        }

        private Task<Answer> WithSearch(string key,GigaVariant choice,string file,string text,Size size,
            Action<string> progress,Task<SearchResults> search,Task<List<Line>> ocr,CancellationToken ct,bool precise,System.Diagnostics.Stopwatch elapsed)
        {
            return WebReview.Run("GigaChat",(hits,quiz,review,onlyText,show,token)=>{
                string json=Request(choice,onlyText?null:file,onlyText?quiz.Question:text,hits,quiz,review);
                return Generate(key,json,size,show,token);
            },progress,search,ocr,ct,elapsed,precise);
        }

        internal async Task<Answer> Ask(string inputKey,GigaVariant choice,byte[] bytes,string text,Size size,
            Action<string> progress,CancellationToken ct,GigaWeb web=null,Task<List<Line>> ocr=null,Action<string> preview=null,bool precise=false,System.Diagnostics.Stopwatch elapsed=null)
        {
            string key=NormalizeKey(inputKey);
            bool vision=UsesImage(choice);
            if (vision && (bytes==null || bytes.Length==0)) throw new Notice("Не удалось подготовить снимок.");
            if (!vision && string.IsNullOrWhiteSpace(text))
                throw new Notice("Не удалось прочитать вопрос. Увеличьте масштаб или выберите «Снимок» в настройках GigaChat.");
            string uploaded=null;
            Answer answer=null;
            Exception failure=null;
            using (var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct))
            try
            {
                var search=web==null ? null : web.Lookup(ocr,preview,lifetime.Token,precise);
                if (vision) uploaded=await Upload(bytes,key,ct);
                else if (search!=null) await Token(key,ct);
                ct.ThrowIfCancellationRequested();
                answer=search==null
                    ? await Generate(key,Request(choice,uploaded,text,null,null),size,progress,ct)
                    : await WithSearch(key,choice,uploaded,text,size,progress,search,ocr,ct,precise,elapsed);
            }
            // After the HTTP headers, a streaming completion can still break during a read.
            catch (IOException e) { failure=ConnectionError(new Uri(Api),"чтение ответа",e); }
            catch (HttpRequestException e) { failure=ConnectionError(new Uri(Api),"чтение ответа",e); }
            catch (WebException e) { failure=ConnectionError(new Uri(Api),"чтение ответа",e); }
            catch (Exception e) { failure=e; }
            finally { lifetime.Cancel(); }
            // .NET Framework's C# 5 compiler cannot await in a finally block.
            bool removed=uploaded==null || await DeleteUpload(uploaded,key);
            ct.ThrowIfCancellationRequested();
            if (!removed)
            {
                if (answer==null) throw new Notice((failure is Notice ? failure.Message : "Ошибка запроса GigaChat.")+" "+CleanupWarning);
                answer.Text+="\n"+CleanupWarning;
            }
            if (failure!=null) ExceptionDispatchInfo.Capture(failure).Throw();
            if (answer.WebNote!=null) answer.Text+="\n"+answer.WebNote;
            return answer;
        }

        private static string Fragment(Completion chunk,out bool end)
        {
            end=false;
            if (chunk.error!=null) throw new Notice("GigaChat прервал обработку запроса.");
            Choice first=chunk.choices==null?null:chunk.choices.FirstOrDefault();
            if (first==null) return "";
            if (!string.IsNullOrEmpty(first.finish_reason))
            {
                if (first.finish_reason=="blacklist" || first.finish_reason=="content_filter")
                    throw new Notice("GigaChat не может ответить на этот запрос.");
                if (first.finish_reason!="stop") throw new Notice("GigaChat не завершил ответ. Выделите один вопрос.");
                end=true;
            }
            var piece=first.delta??first.message;
            return piece==null ? "" : piece.content??"";
        }

        private static async Task<Answer> Read(TextReader reader,bool plain,Size size,Action<string> progress,CancellationToken ct)
        {
            var output=new StringBuilder();
            bool firstSent=false, done=false;
            if (plain)
            {
                string body=await reader.ReadToEndAsync();
                output.Append(Fragment(Parse<Completion>(body),out done));
                done=true;
            }
            else
            {
                string line;
                while ((line=await reader.ReadLineAsync())!=null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!line.StartsWith("data:",StringComparison.Ordinal)) continue;
                    string data=line.Substring(5).Trim();
                    if (data=="[DONE]") { done=true; break; }
                    if (data.Length==0) continue;
                    output.Append(Fragment(Parse<Completion>(data),out done));
                    if (!firstSent)
                    {
                        string current=output.ToString().TrimStart();
                        int nl=current.IndexOf('\n');
                        if (nl>0 && !current.StartsWith("@pick",StringComparison.OrdinalIgnoreCase))
                        {
                            progress(Search.CleanText(current.Substring(0,nl)));
                            firstSent=true;
                        }
                    }
                    if (done) break;
                }
            }
            ct.ThrowIfCancellationRequested();
            if (!done) throw new Notice("Получен неполный ответ GigaChat. Повторите запрос.");
            return Search.Finish(new Answer { Engine="GigaChat" },output.ToString(),size,true,firstSent,progress);
        }
    }
}

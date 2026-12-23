using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Authentication;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Reflection;

[assembly: AssemblyFileVersion("0.2.0.0")]
[assembly: AssemblyProduct("Фокус")]

namespace Focus
{
    internal static class Diagnostics
    {
        private static readonly HttpClient Client=new HttpClient(new HttpClientHandler {
            AllowAutoRedirect=false, UseCookies=false,
            AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
        }) {Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=2097152};
        internal static readonly Version Current=typeof(Diagnostics).Assembly.GetName().Version;
        internal static string VersionLabel { get { return "Фокус "+Current.ToString(3); } }
        internal const string Page="https://github.com/MatChi13/Focus/releases/latest";
        private const string Latest="https://api.github.com/repos/MatChi13/Focus/releases/latest";
        private sealed class Release
        {
            public string tag_name { get;set; }
            public bool draft { get;set; }
            public bool prerelease { get;set; }
        }

        internal static Version ParseVersion(string json)
        {
            var info=new JavaScriptSerializer().Deserialize<Release>(json);
            if (info==null || info.draft || info.prerelease ||
                !Regex.IsMatch(info.tag_name??"",@"^v?\d{1,6}\.\d{1,6}\.\d{1,6}$"))
                throw new Notice("GitHub не вернул номер стабильного выпуска.");
            return new Version(info.tag_name.TrimStart('v'));
        }

        internal static async Task<Version> LatestVersion(CancellationToken token,HttpClient channel=null)
        {
            using (var request=new HttpRequestMessage(HttpMethod.Get,Latest))
            {
                request.Headers.UserAgent.ParseAdd("Focus/"+Current.ToString(3));
                using (var res=await (channel??Client).SendAsync(request,token).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) throw new Notice("GitHub · HTTP "+(int)res.StatusCode+". Проверить версию не удалось.");
                    return ParseVersion(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        }

        internal static bool OpenRelease()
        {
            try { Process.Start(new ProcessStartInfo(Page){UseShellExecute=true}); return true; }
            catch { return false; }
        }

        internal static string NetworkHelp(Exception error)
        {
            for (var e=error;e!=null;e=e.InnerException)
            {
                if (e is Notice) return e.Message;
                if (e is OperationCanceledException) return "Сервер не ответил вовремя. Проверьте подключение и повторите.";
                var web=e as WebException;
                if (e is AuthenticationException || (web!=null && (web.Status==WebExceptionStatus.TrustFailure || web.Status==WebExceptionStatus.SecureChannelFailure)))
                    return "Не удалось подтвердить сертификат TLS. Проверьте дату, время и настройки HTTPS.";
                if (web==null) continue;
                if (web.Status==WebExceptionStatus.NameResolutionFailure) return "DNS не нашёл сервер. Проверьте подключение к сети.";
                if (web.Status==WebExceptionStatus.ProxyNameResolutionFailure) return "Не найден прокси. Проверьте настройки прокси Windows.";
                if (web.Status==WebExceptionStatus.Timeout) return "Время ожидания истекло. Повторите проверку.";
            }
            return "Соединение не установлено. Проверьте интернет и настройки прокси.";
        }

        internal static string Status(HttpResponseMessage res,bool auth)
        {
            int code=(int)res.StatusCode;
            string head="HTTP "+code+" · ";
            if (code==407) return head+"Прокси требует входа.";
            if (code>=300 && code<400) return head+"Сервер перенаправляет запрос. Перенаправление отклонено.";
            if (code==429) return head+"Превышен лимит запросов. Повторите позже.";
            if (code>=500) return head+"Сервис временно недоступен. Повторите позже.";
            if (!auth) return head+"Сервер ответил по HTTPS. Ключ не отправлялся.";
            if (code==401 || code==400) return head+"Ключ не принят. Проверьте сервис и введённый ключ.";
            if (code==403) return head+"Нет доступа. Проверьте права ключа, проект и регион.";
            if (code==402) return head+"Проверьте баланс и доступ к API.";
            return head+"Не удалось подтвердить доступ к API.";
        }

        private sealed class Catalog
        {
            public object data {get;set;}
            public object[] models {get;set;}
        }

        internal static async Task<string> Probe(Mode mode,string key,bool direct,CancellationToken token,HttpClient channel=null)
        {
            bool auth=key!=null;
            if (auth) key=Provider.ValidateKey(mode,key);
            if (mode==Mode.GigaChat)
            {
                var giga=GigaClient.For(direct);
                return auth?await giga.CheckKey(key,token).ConfigureAwait(false):await giga.CheckConnection(token).ConfigureAwait(false);
            }
            string url;
            switch (mode)
            {
                case Mode.Gemini: url="https://generativelanguage.googleapis.com/v1beta/models?pageSize=1";break;
                case Mode.DeepSeek: url="https://api.deepseek.com/models";break;
                case Mode.Claude: url="https://api.anthropic.com/v1/models?limit=1";break;
                case Mode.OpenRouter: url="https://openrouter.ai/api/v1/key";break;
                case Mode.Balance: case Mode.Fast: case Mode.Web: url="https://api.openai.com/v1/models";break;
                default: throw new Notice("Сначала выберите облачный сервис.");
            }
            using(var req=new HttpRequestMessage(HttpMethod.Get,url))
            {
                if (mode==Mode.Claude) req.Headers.Add("anthropic-version","2023-06-01");
                if (auth)
                {
                    if (mode==Mode.Gemini) req.Headers.Add("x-goog-api-key",key);
                    else if (mode==Mode.Claude) req.Headers.Add("x-api-key",key);
                    else req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                }
                using (var res=await (channel??Client).SendAsync(req,token).ConfigureAwait(false))
                {
                    if (!auth || !res.IsSuccessStatusCode) return Status(res,auth);
                    try
                    {
                        var data=new JavaScriptSerializer().Deserialize<Catalog>(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
                        if (data!=null && (mode==Mode.Gemini ? data.models!=null : data.data!=null))
                            return "Доступ к API подтверждён. Генерация и доступ к конкретной модели не проверялись.";
                    }
                    catch (ArgumentException) {}
                    catch (InvalidOperationException) {}
                    return "Ответ не похож на данные API. Проверьте прокси и авторизацию в сети.";
                }
            }
        }
    }

    internal sealed partial class GigaClient
    {
        internal async Task<string> CheckKey(string key,CancellationToken ct)
        {
            using (var req=new HttpRequestMessage(HttpMethod.Get,Api+"models"))
            {
                req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await Token(key,ct).ConfigureAwait(false));
                using (var res=await Send(req,"проверка API",HttpCompletionOption.ResponseContentRead,ct).ConfigureAwait(false))
                {
                    if (!res.IsSuccessStatusCode) return Diagnostics.Status(res,true);
                    var result=new JavaScriptSerializer().DeserializeObject(await res.Content.ReadAsStringAsync().ConfigureAwait(false))
                        as System.Collections.Generic.Dictionary<string,object>;
                    return result!=null && result.ContainsKey("data")?"Авторизация и доступ к списку моделей подтверждены.":"Ответ API не содержит списка моделей.";
                }
            }
        }
    }
}

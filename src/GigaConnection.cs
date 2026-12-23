using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    internal sealed partial class GigaClient
    {
        private async Task<HttpResponseMessage> Send(HttpRequestMessage request,string stage,
            HttpCompletionOption completion,CancellationToken ct)
        {
            try { return await http.SendAsync(request,completion,ct); }
            catch (HttpRequestException e) { throw ConnectionError(request.RequestUri,stage,e); }
            catch (WebException e) { throw ConnectionError(request.RequestUri,stage,e); }
            catch (IOException e) { throw ConnectionError(request.RequestUri,stage,e); }
        }

        private Notice ConnectionError(Uri url,string stage,Exception error)
        {
            // Never print exception text, request paths, tokens or proxy details.
            string where="GigaChat · "+stage+" ("+url.Host+":"+url.Port+"). ";
            string help=direct ? "Проверьте сеть или отключите «Напрямую без прокси» в настройках GigaChat."
                : "Проверьте сеть. Если используете прокси, попробуйте «Напрямую без прокси» в настройках GigaChat.";
            string reason="Соединение прервано. ";
            for (var cause=error;cause!=null;cause=cause.InnerException)
            {
                if (cause is System.Security.Authentication.AuthenticationException)
                    reason="Не удалось установить защищённое соединение. ";
                var web=cause as WebException;
                if (web==null) continue;
                switch (web.Status)
                {
                    case WebExceptionStatus.TrustFailure:
                        return new Notice(where+"Не удалось подтвердить сертификат. Проверьте дату и время Windows и настройки HTTPS.");
                    case WebExceptionStatus.SecureChannelFailure:
                        reason="Не удалось установить защищённое соединение. "; break;
                    case WebExceptionStatus.NameResolutionFailure:
                        reason="Не удалось определить адрес сервера (DNS). "; break;
                    case WebExceptionStatus.ProxyNameResolutionFailure:
                        reason="Не удалось найти прокси-сервер. "; break;
                    case WebExceptionStatus.Timeout:
                        reason="Время ожидания истекло. "; break;
                    case WebExceptionStatus.ConnectFailure:
                        reason="Не удалось подключиться. "; break;
                }
            }
            return new Notice(where+reason+help);
        }

        // Same route and certificate validation as normal requests. Authorization
        // headers are per request and never attached to these anonymous probes.
        internal async Task<string> CheckConnection(CancellationToken ct)
        {
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(8));
                var results=await Task.WhenAll(Probe(OAuth,"Авторизация",limit.Token),
                    Probe(Api+"models","API",limit.Token));
                ct.ThrowIfCancellationRequested();
                return string.Join("\n",results);
            }
        }

        private async Task<string> Probe(string url,string label,CancellationToken ct)
        {
            var uri=new Uri(url);
            string prefix=label+" · "+uri.Host+":"+uri.Port+" — ";
            try
            {
                using (var request=new HttpRequestMessage(HttpMethod.Head,uri))
                using (var response=await Send(request,label,HttpCompletionOption.ResponseHeadersRead,ct))
                {
                    // HEAD is unsupported by OAuth. The models endpoint expects a token.
                    int code=(int)response.StatusCode;
                    bool reachable=response.IsSuccessStatusCode || code==401 || code==405;
                    return prefix+(reachable?"есть связь":"HTTP "+code);
                }
            }
            catch (OperationCanceledException) { return prefix+"время ожидания истекло"; }
            catch (Notice ex) { return ex.Message; }
        }
    }
}

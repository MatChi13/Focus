using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Focus
{
    internal static class Reasoning
    {
        internal const string OpenAIModel="gpt-5.4-mini";
        private static readonly string[] All={"none","minimal","low","medium","high","xhigh","max"};
        private static readonly string[] Empty=new string[0];

        internal static string[] Levels(Mode mode,string model,ServiceSettings profile=null)
        {
            if (Provider.IsOpenAI(mode)) return new[]{"none","low","medium","high","xhigh"};
            string name=(model??"").Trim().ToLowerInvariant();
            if (mode==Mode.OpenRouter)
            {
                if (profile!=null && profile.RouterModel==model && profile.RouterLevels!=null)
                    return All.Intersect(profile.RouterLevels).ToArray();
                // Only known upstream models have a preset. Other routes use the public catalog.
                var id=name.Split(':')[0].Split('/');
                if (id.Length!=2) return Empty;
                if (id[0]=="google") return Levels(Mode.Gemini,id[1]);
                if (id[0]=="openai" && id[1]==OpenAIModel) return Levels(Mode.Balance,id[1]);
                if (id[0]=="anthropic" && !ManualClaude(id[1].Replace('.','-')))
                    return Levels(Mode.Claude,id[1].Replace('.','-'));
                return Empty;
            }
            if (mode==Mode.Gemini)
            {
                switch (name)
                {
                    case "gemini-helium": return new[]{"minimal","low","medium","high","xhigh"};
                    case "gemini-4-neon": case "gemini-4-hydrogen": return new[]{"low","medium","high","xhigh"};
                    case "gemini-4-carbon": case "gemini-3.8-flash": case "gemini-3.7-flash":
                    case "gemini-3.1-pro-preview": case "gemini-3.1-pro-preview-customtools":
                        return new[]{"low","medium","high"};
                    case "gemini-3.6-flash": case "gemini-3.5-flash": case "gemini-3.5-flash-lite":
                    case "gemini-3.1-flash-lite": case "gemini-3-flash-preview": case "gemini-robotics-er-2-preview":
                        return new[]{"minimal","low","medium","high"};
                    case "gemini-3-pro-preview": return new[]{"low","high"};
                    case "gemini-2.5-flash-lite": return new[]{"none","low","medium","high"};
                }
            }
            if (mode==Mode.DeepSeek && (name=="deepseek-flash" || name=="deepseek-v4-pro" || name=="deepseek-v4-flash"))
                return new[]{"none","low","high","max"};
            if (mode==Mode.Claude)
            {
                name=Regex.Replace(name,@"-\d{8}$","");
                if (ManualClaude(name)) return new[]{"none","low","medium","high"};
                if (name=="claude-sonnet-4-6" || name=="claude-opus-4-6" || name=="claude-mythos-preview")
                    return new[]{"low","medium","high","max"};
                if (Regex.IsMatch(name,@"^claude-((opus|sonnet|haiku|fable|mythos)-5(-\d+)?|opus-4-[789])$"))
                    return new[]{"low","medium","high","xhigh","max"};
            }
            return Empty;
        }

        internal static bool ManualClaude(string name)
        {
            return Regex.IsMatch(name,@"^claude-((haiku|sonnet|opus)-4-5|opus-4-1|(opus|sonnet)-4)(-\d{8})?$");
        }

        internal static string Selected(Mode mode,string model,ServiceSettings profile,string openAI=null)
        {
            var levels=Levels(mode,model,profile);
            string value=openAI;
            if (profile!=null && profile.Efforts!=null) profile.Efforts.TryGetValue(model,out value);
            if (value==null)
            {
                if (Provider.IsOpenAI(mode) || mode==Mode.DeepSeek) value="none";
                else if (mode==Mode.Gemini && model==Provider.For(mode).DefaultModel) value="minimal";
            }
            return levels.Contains(value) ? value : "";
        }

        internal static string Label(string level,bool tokens)
        {
            switch(level)
            {
                case "none": return "Отключено · none";
                case "minimal": return "Минимальная · minimal";
                case "low": return tokens?"Низкая · 1 024 токена":"Низкая · low";
                case "medium": return tokens?"Средняя · 4 096 токенов":"Средняя · medium";
                case "high": return tokens?"Высокая · 8 192 токена":"Высокая · high";
                case "xhigh": return "Очень высокая · xhigh";
                case "max": return "Максимальная · max";
                default: return "По умолчанию у модели";
            }
        }

        // Output limits include reasoning on several APIs. Keep room for the visible answer.
        internal static int OutputLimit(string level,int normal)
        {
            switch(level)
            {
                case "low": return 3072;
                case "medium": return 6144;
                case "high": return 10240;
                case "xhigh": case "max": return 16384;
                default: return normal;
            }
        }

        internal static void Apply(Dictionary<string,object> body, Mode mode,string model,ServiceSettings profile)
        {
            var level=Selected(mode,model,profile);
            if (level=="") return;
            body["max_tokens"]=OutputLimit(level,(int)body["max_tokens"]);
            switch (mode)
            {
                case Mode.Gemini:
                    body["reasoning_effort"]=level;
                    break;
                case Mode.DeepSeek:
                    body["thinking"]=new {type=level=="none"?"disabled":"enabled"};
                    if (level!="none") body["reasoning_effort"]=level;
                    break;
                case Mode.OpenRouter:
                    body["reasoning"]=new {effort=level,exclude=true};
                    break;
                case Mode.Claude:
                    if (ManualClaude(model))
                    {
                        if (level=="none") body["thinking"]=new {type="disabled"};
                        else
                        {
                            body["thinking"]=new {type="enabled",budget_tokens=level=="low"?1024:level=="medium"?4096:8192};
                            if (model.StartsWith("claude-opus-4-5")) body["output_config"]=new {effort=level};
                        }
                    }
                    else
                    {
                        body["thinking"]=new {type="adaptive"};
                        body["output_config"]=new {effort=level};
                    }
                    break;
            }
        }

        private sealed class Catalog { public Route[] data { get; set; } }
        private sealed class Route
        {
            public string id { get; set; }
            public Dictionary<string,object> reasoning { get; set; }
        }

        internal static string[] RouterOptions(string json,string model)
        {
            var list=new JavaScriptSerializer {MaxJsonLength=12000000}.Deserialize<Catalog>(json);
            var route=list.data.FirstOrDefault(x=>x.id==model);
            if (route==null) throw new Notice("Такого идентификатора нет в каталоге OpenRouter.");
            object values,mandatory;
            if (route.reasoning==null || !route.reasoning.TryGetValue("supported_efforts",out values)) return Empty;
            bool required=route.reasoning.TryGetValue("mandatory",out mandatory) && true.Equals(mandatory);
            var allowed=values==null?All:((System.Collections.IEnumerable)values).OfType<string>();
            return All.Where(v=>(v!="none" || !required) && allowed.Contains(v)).ToArray();
        }

        internal static async Task<string[]> LoadRouterOptions(string model,CancellationToken token)
        {
            using (var client=new HttpClient(new HttpClientHandler {
                AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate
            }) {MaxResponseContentBufferSize=12000000})
            using (var response=await client.GetAsync("https://openrouter.ai/api/v1/models",token).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                var json=await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                return RouterOptions(json,model);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Focus
{
    // Keep the existing OpenAI enum values and legacy opt-ins for provider searches.
    internal enum Plan { Balance, Precise, Fast }

    internal sealed partial class Options
    {
        public bool GigaPrecise, Light, CheckUpdates;
        public Mode LastOpenAI=Mode.Balance;
        public bool? OpenAuto;
        public bool OpenParallel;
        internal Plan CurrentPlan
        {
            get
            {
                if (Provider.IsOpenAI(Mode)) return Mode==Mode.Fast?Plan.Fast:Mode==Mode.Web?Plan.Precise:Plan.Balance;
                if (!ParallelWeb) return Plan.Fast;
                return (Mode==Mode.GigaChat ? GigaPrecise : Service(Mode).Precise) ? Plan.Precise:Plan.Balance;
            }
            set
            {
                if (Provider.IsOpenAI(Mode))
                    LastOpenAI=Mode=value==Plan.Fast?Mode.Fast:value==Plan.Precise?Mode.Web:Mode.Balance;
                else if (Mode==Mode.GigaChat)
                {
                    GigaBalance=value!=Plan.Fast;
                    GigaPrecise=value==Plan.Precise;
                }
                else if (Provider.IsNew(Mode))
                {
                    var p=Service(Mode);
                    p.Balance=value!=Plan.Fast;
                    p.Precise=value==Plan.Precise;
                }
            }
        }
        internal bool AutoDepth(string id)
        {
            if (Provider.IsOpenAI(Mode)) return OpenAuto??OpenAIEffort==null;
            if (!Provider.IsNew(Mode)) return false;
            var p=Service(Mode);
            return p.Automatic??(p.Efforts==null || !p.Efforts.ContainsKey(id));
        }

        internal static string PlanName(Plan plan)
        {
            return plan==Plan.Precise?"Точный":plan==Plan.Fast?"Быстрый":"Баланс";
        }

        internal static string PlanHint(Plan plan)
        {
            switch(plan)
            {
                case Plan.Fast: return "Цель 1–2 с · один ответ без веб-поиска.";
                case Plan.Precise: return "Цель 5–15 с · расширенный поиск и повторное решение. До двух генераций, выше расход API.";
                default: return "Цель 2–5 с · поиск и проверка при сомнениях. До двух генераций.";
            }
        }

        internal static string Depth(Mode mode,Plan plan,string model,ServiceSettings profile,List<Line> lines)
        {
            string[] levels=Reasoning.Levels(mode,model,profile);
            if (levels.Length==0) return "";
            if (plan==Plan.Fast) return levels.First();
            string level="high";
            if (plan==Plan.Balance)
            {
                string text=lines==null ? "" : string.Join(" ",lines.Take(8).Select(l=>l.Text));
                bool hard=text.Length==0 || text.Length>320 || Quiz.ComplexFormula(text) ||
                    Regex.IsMatch(text,@"\d.*\d.*\d|вычисли|вероятност|выберите все|несколько|сравни|обосну|докаж|оптимальн|минимизи|максимизи",RegexOptions.IgnoreCase);
                level=hard?"medium":"low";
                if (hard && !levels.Contains("medium")) level="high";
            }
            return levels.Contains(level)?level:levels.Last();
        }
    }
}

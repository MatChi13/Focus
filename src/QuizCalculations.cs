using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Focus
{
    internal sealed partial class Quiz
    {
        // Require an explicit target, a positive unit margin and one exact
        // integer answer. Never silently round or mix different currencies.
        private Answer TargetUnits(string q)
        {
            if (!q.Contains("прибыли") || !q.Contains("продать") ||
                Regex.IsMatch(q,@"[%$€]|налог|скидк|ставк|доплат|убыт|тыс|млн|миним|максим|от\s+\d|более|менее")) return null;
            const string amount=@"(\d{1,9}(?: \d{3}){0,2})\s*(?:₽|р\b|руб\w*\b)";
            const string sep=@"\s*(?:равн[аы]|составля(?:ет|ют)|[=—–:])?\s*";
            var values=Regex.Matches(q,@"\d+(?: \d{3})*");
            if (values.Count!=4) return null;
            var price=Regex.Match(q,@"\bцена(?: за единицу)?"+sep+amount);
            var variable=Regex.Match(q,@"\bпеременные (?:затраты|расходы|издержки) на единицу"+sep+amount);
            var fixedCost=Regex.Match(q,@"\bпостоянные (?:затраты|расходы|издержки)"+sep+amount);
            var profit=Regex.Match(q,@"\bсколько (?:единиц|штук|изделий|товаров) (?:нужно |необходимо )?продать для (?:получения )?(?:целевой )?прибыли(?: в размере)?"+sep+amount+@"[.?]?$");
            if (!price.Success || !variable.Success || !fixedCost.Success || !profit.Success) return null;
            Func<Match,decimal> read=m=>decimal.Parse(m.Groups[1].Value.Replace(" ",""),CultureInfo.InvariantCulture);
            decimal p=read(price),v=read(variable),f=read(fixedCost),t=read(profit);
            if (p<=v || t<=0 || (f+t)%(p-v)!=0) return null;
            string units=Amount((f+t)/(p-v));
            var hits=Options.Where(l=>Regex.IsMatch(Canonical(l.Text),"^"+units+@"(?: шт| единиц)?$")).ToList();
            return hits.Count==1?Calculated(hits[0],units,"К постоянным расходам прибавляем целевую прибыль и делим на маржу с единицы. ("+
                Amount(f)+" + "+Amount(t)+") / ("+Amount(p)+" − "+Amount(v)+") = "+units+"."):null;
        }

        // A single unknown entry makes the determinant affine in that entry.
        // Evaluate at 0 and 1, then verify the exact zero against the choices.
        private Answer Singular(string q)
        {
            var m=Regex.Match(q,@"^при каком (?:значении )?([a-zа-я]) матрица(?: [a-zа-я])? со строками "+
                @"(\([^()]+\)(?:\s*[,;]\s*\([^()]+\)){1,2}) (?:вырождена|вырожденная)\?$");
            if (!m.Success) return null;
            string name=m.Groups[1].Value;
            if ("оoз".Contains(name)) return null;
            var rows=Regex.Matches(m.Groups[2].Value,@"\(([^()]+)\)").Cast<Match>()
                .Select(r=>r.Groups[1].Value.Split(',').Select(s=>s.Trim().Replace('−','-').Replace('—','-')).ToArray()).ToArray();
            if (rows.Any(r=>r.Length!=rows.Length)) return null;
            var entries=rows.SelectMany(r=>r).ToArray();
            if (entries.Count(x=>x==name)!=1 || entries.Any(x=>x!=name && !Regex.IsMatch(x,@"^-?[\dзoо]{1,5}$"))) return null;
            Func<int,decimal> determinant=t=>{
                var a=entries.Select(x=>x==name?(decimal)t:Digit(x)).ToArray();
                if (a.Length==4) return a[0]*a[3]-a[1]*a[2];
                return a[0]*(a[4]*a[8]-a[5]*a[7])-a[1]*(a[3]*a[8]-a[5]*a[6])+a[2]*(a[3]*a[7]-a[4]*a[6]);
            };
            decimal intercept=determinant(0),slope=determinant(1)-intercept;
            if (slope==0 || intercept%slope!=0) return null;
            string value=Amount(-intercept/slope);
            var hit=Match(value);
            if (hit==null) return null;
            return Calculated(hit,value,"Приравниваем определитель к нулю. "+Amount(slope)+" × "+name+
                (intercept<0?" − ":" + ")+Amount(Math.Abs(intercept))+" = 0, откуда "+name+" = "+value+".");
        }

        // A² = kA, k ≠ 0: all eigenvalues are 0 or k. The trace gives the
        // multiplicity of k, including the zero-rank and full-rank cases.
        private Answer ShiftedDeterminant(string q)
        {
            if (!q.Contains("матрица") || !q.Contains("det")) return null;
            string s=q.Replace('a','а').Replace('−','-').Replace('—','-');
            var m=Regex.Match(s,@"^(?:вещественная )?матрица ([a-zа-я]) размера (\d{1,2})\s*[xх×]\s*(\d{1,2}) "+
                @"удовлетворяет \1\s*(?:\^?2|²)\s*=\s*(-?[\dз]{1,2})\s*\1\. след \1 равен (-?[\dзoо]{1,4})\. "+
                @"найдите det\(\s*[ilеe]\s*([+-])\s*\1\s*\)[.?]$");
            if (!m.Success) return null;
            int n=Digit(m.Groups[2].Value),k=Digit(m.Groups[4].Value),trace=Digit(m.Groups[5].Value);
            if (n<1 || n!=Digit(m.Groups[3].Value) || k==0 || trace%k!=0) return null;
            int rank=trace/k;
            if (rank<0 || rank>n) return null;
            int factor=1+(m.Groups[6].Value=="+"?k:-k);
            decimal d=1;
            for (int i=0;i<rank;i++)
            {
                if (Math.Abs(d)>1000000000000m) return null;
                d*=factor;
            }
            string value=Amount(d);
            var hit=Match(value);
            return hit==null?null:Calculated(hit,value,"Возможные собственные значения матрицы — 0 и "+k+
                ". По следу кратность ненулевого значения равна "+trace+" / "+k+" = "+rank+
                ". Определитель равен ("+factor+")^"+rank+" = "+value+".");
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Focus
{
    internal sealed class QuizPrompt
    {
        internal readonly string SystemText, Question;
        internal QuizPrompt(bool image,string text,List<WebHit> hits,Quiz quiz,bool review,bool native=false)
        {
            Question=!image ? "Распознанный текст задания:\n"+Quiz.Readable(text) : "Ответь на вопрос в приложенном изображении.";
            var json=new JavaScriptSerializer();
            SystemText=native ? Search.NativePrompt : hits==null ? Search.GigaPrompt : Search.GigaDraftPrompt;
            if (hits!=null && hits.Count>0)
            {
                SystemText=Search.GigaWebPrompt;
                Question+="\nДанные для проверки (JSON):\n"+json.Serialize(new {
                    results=hits.Select(h=>new { site=h.Url.Host,title=h.Title,excerpt=h.Snippet }).ToArray()
                });
            }
            if (quiz!=null)
            {
                SystemText+=Search.ChoiceInstructions;
                if (System.Text.RegularExpressions.Regex.IsMatch(quiz.Question,@"\d"))
                    SystemText+=" Проверь вычисления без промежуточного округления. Для оптимизации сравни значения цели у допустимых вариантов. "+
                        "Для математического ожидания учти все исходы, их вероятности и безусловные расходы ровно один раз.";
                if (quiz.Question.IndexOf("насыщени",StringComparison.OrdinalIgnoreCase)>=0 && quiz.Question.Contains("="))
                    SystemText+=" При убывающей предельной полезности в точке насыщения реши MU=0.";
                if (quiz.Question.IndexOf("равновеси",StringComparison.OrdinalIgnoreCase)>=0 &&
                    (quiz.Question.Contains("потребител") || quiz.Question.Contains("покупател")))
                    SystemText+=" Для внутреннего равновесия потребителя сопоставь MUx/MUy и Px/Py.";
                if (image && Quiz.ComplexFormula(quiz.Question))
                {
                    // Broken OCR (exponents, limits, integral bounds) must not
                    // displace the original notation during either generation.
                    SystemText+=" Читай формулу прямо на снимке. Проверь показатели степеней, пределы интегрирования и знаки. "+
                        "Сначала упрости выражение. Для ответа числом укажи само значение. "+
                        "Скопируй знаки неравенства и переменные точно как на снимке, без LaTeX.";
                }
                else Question+="\nРаспознанные данные теста (JSON):\n"+quiz.Context();
            }
            if (review) SystemText+=" Это независимая перепроверка. Заново реши задание по условию. "+
                "Верни полный текст ответа и краткое обоснование. Одной буквы или номера недостаточно.";
        }
    }

    internal static class WebReview
    {
        internal delegate Task<Answer> Generate(List<WebHit> hits,Quiz quiz,bool review,bool textReview,
            Action<string> progress,CancellationToken token);

        internal static async Task<Answer> Run(string engine,Generate generate,Action<string> progress,
            Task<SearchResults> search,Task<List<Line>> ocr,CancellationToken ct,System.Diagnostics.Stopwatch elapsed=null,bool precise=false,bool native=false)
        {
            var quiz=ocr!=null && ocr.Status==TaskStatus.RanToCompletion ? Quiz.Extract(ocr.Result) : null;
            var available=search.IsCompleted ? await search : new SearchResults();
            bool ready=available.Count>0;
            string displayed=null;
            Action<string> show=line=>{
                if (quiz==null ? Quiz.OnlyLabel(line) : quiz.IsAmbiguous(line)) return;
                if (quiz!=null) line=Quiz.Readable(line);
                if (displayed!=line) progress(line);
                displayed=line;
            };
            // Only preview a complete matching line. The final marker still
            // depends on the full answer and any review, never on this event.
            Action<string> stream=line=>{
                if (!precise && (quiz==null || (elapsed!=null && engine!="GigaChat" && quiz.CanPreview(line)))) show(line);
            };
            var answer=await generate(available,quiz,false,false,stream,ct);
            ct.ThrowIfCancellationRequested();
            if (quiz==null && ocr!=null && ocr.Status==TaskStatus.RanToCompletion) quiz=Quiz.Extract(ocr.Result);
            bool ambiguous=quiz==null ? Quiz.OnlyLabel(answer.Headline) : quiz.IsAmbiguous(answer.Headline);
            bool weak=ambiguous || (quiz!=null && quiz.NeedsReview(answer));
            if (!weak && (displayed==null || answer.Retried)) show(answer.Headline);
            // Leave time for an independent answer instead of spending the entire
            // four-second target waiting for search after a malformed first reply.
            // Only a confident, uniquely located quiz answer can skip a late
            // optional review. Ambiguous choices still get an independent check.
            bool timed=!precise && elapsed!=null && !weak && quiz!=null &&
                (quiz.MultiCandidate(answer) || quiz.Match(answer.Headline)!=null);
            Func<int> remaining=()=>precise ? Math.Max(1500,15000-(int)(elapsed==null?0:elapsed.ElapsedMilliseconds)) : timed ? Math.Max(0,3900-(int)elapsed.ElapsedMilliseconds) : 6000;
            if (!precise && (weak || timed) && !search.IsCompleted)
                await Task.WhenAny(search,Task.Delay(Math.Min(850,remaining()),ct));
            var hits=!precise && (weak || timed) && !search.IsCompleted
                ? new SearchResults("Поиск не успел к повторной проверке.") : await search;
            ct.ThrowIfCancellationRequested();
            bool verified=ready || answer.RetryUsedSources;
            bool failed=false;
            bool review=precise || weak || (!verified && hits.Count>0);
            int budget=remaining();
            if (review && (answer.Retried || budget<450))
            {
                if (ambiguous) throw new Notice(engine+" вернул только обозначение варианта. Повторите запрос.");
                failed=true;
            }
            else if (review)
            {
                // At most two generations. Do not prime the second with a guessed
                // answer. For readable text tests use the OCR independently of VQA.
                using (var verify=CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    verify.CancelAfter(budget);
                    try
                    {
                        bool textReview=weak && quiz!=null && quiz.CanReviewText();
                        var final=await generate(hits,quiz,true,textReview,t=>{},verify.Token);
                        verify.Token.ThrowIfCancellationRequested();
                        if (Quiz.Guess(final) || (quiz==null ? Quiz.OnlyLabel(final.Headline) :
                            quiz.IsAmbiguous(final.Headline) || (quiz.MultiCandidate(final) ? quiz.Multiple(final)==null : !weak && quiz.Match(final.Headline)==null)))
                            throw new Notice("Неполный ответ при проверке.");
                        verified=hits.Count>0;
                        var previousRow=quiz==null?null:quiz.Match(displayed);
                        bool sameRow=previousRow!=null && previousRow==quiz.Match(final.Headline);
                        if (!weak && quiz!=null && quiz.MultiCandidate(answer) && quiz.MultiCandidate(final))
                            sameRow=quiz.Multiple(answer).SequenceEqual(quiz.Multiple(final));
                        if (displayed!=null && !sameRow && !string.Equals(final.Headline,displayed,StringComparison.OrdinalIgnoreCase))
                            final.WebNote=verified?"Ответ уточнён после веб-проверки.":"При повторном решении ответ изменился. Сверьте обоснование.";
                        if (!sameRow) show(final.Headline);
                        answer=final;
                    }
                    catch (Exception)
                    {
                        ct.ThrowIfCancellationRequested();
                        if (ambiguous) throw new Notice(engine+" вернул только обозначение варианта. Не удалось подтвердить его текст. Выделите вопрос и все варианты целиком.");
                        failed=true;
                    }
                }
            }
            if (quiz!=null && !(failed && weak)) quiz.AttachPick(answer);
            if (failed && weak || Quiz.Guess(answer)) { answer.Picks.Clear(); answer.SuppressMarker=true; }
            answer.Engine=verified ? engine+" + поиск" : failed ? engine+" · без проверки" : engine+" · без источников";
            if (Quiz.Guess(answer)) answer.WebNote="Не удалось надёжно определить вариант. Проверьте условие и ответ.";
            else if (failed && weak) answer.WebNote="Уточнить ответ не удалось. Проверьте вариант самостоятельно.";
            else if (precise && failed) answer.WebNote="Не удалось завершить повторную проверку. Показан первый полный ответ.";
            else if (!native && hits.Count==0) answer.WebNote=((answer.WebNote??"")+" "+hits.Reason+" Ответ без веб-проверки.").Trim();
            else if (failed) answer.WebNote="Повторная проверка не завершена. Показан первый ответ модели.";
            foreach (var hit in hits) answer.Link(hit.Url.AbsoluteUri);
            return answer;
        }

    }
}

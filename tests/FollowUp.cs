using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    internal static partial class Tests
    {
        static async Task TestFollowUp()
        {
            const string price="Цена равна 950 ₽, переменные затраты на единицу — 550 ₽. Постоянные затраты — 24 000 ₽. Сколько единиц нужно продать для прибыли 6 000 ₽?";
            var target=ExampleQuiz(price,"60","75","120");
            Verify(target.CheckEconomics().Boxes.Single()==target.Options[1].Box &&
                ExampleQuiz(price.Replace("6 000","6 001"),"60","75").CheckEconomics()==null &&
                ExampleQuiz(price.Replace("950","550"),"60","75").CheckEconomics()==null &&
                ExampleQuiz(price.Replace("прибыл","чистой прибыл"),"60","75").CheckEconomics()==null,
                "target profit differs from break-even and requires supported units and an exact margin");
            const string det="При каком x матрица со строками (3, x), (2, 4) вырождена?";
            var singular=ExampleQuiz(det,"3","−6","6");
            Verify(singular.CheckMath().Boxes.Single()==singular.Options[2].Box &&
                ExampleQuiz(det.Replace("(3, x)","(x, x)"),"1","0").CheckMath()==null &&
                ExampleQuiz(det.Replace("(2, 4)","(0, 0)"),"1","0").CheckMath()==null &&
                ExampleQuiz(det,"6","6").CheckMath()==null,"determinant with one variable must have a unique answer");
            var three=ExampleQuiz("При каком a матрица со строками (1, 0, 2), (0, 1, 0), (3, 0, a) вырождена?","−6","6");
            Verify(three.CheckMath().Headline=="6","determinant of a three-by-three matrix with different entries");
            const string shift="Матрица B размера 4 × 4 удовлетворяет B² = 4B. След B равен 8. Найдите det(I − B).";
            Verify(ExampleQuiz(shift,"А. 9","Б. 25").CheckMath().Headline=="9" &&
                ExampleQuiz(shift.Replace("равен 8","равен 7"),"А. 9","Б. 25").CheckMath()==null &&
                ExampleQuiz(shift.Replace("4 × 4","4 × 5"),"А. 9","Б. 25").CheckMath()==null &&
                ExampleQuiz(shift.Replace("B²","B³"),"А. 9","Б. 25").CheckMath()==null,
                "shifted determinant rejects conflicting dimensions, trace and polynomial");
            var unclear=ExampleQuiz("Какие значения подходят?","А. -2 < а < 3","Б. −2 ≤ а ≤ 3");
            Verify(unclear.Match("−2 < a < 3")==unclear.Options[0] &&
                unclear.Match("-2 <= a <= 3")==unclear.Options[1] && unclear.Match("-2 < a <= 3")==null,
                "strict and inclusive intervals remain different with mixed alphabets");
            Verify(unclear.CanPreview("-2 < a < 3") && !unclear.CanPreview("Б. -2 < a < 3") &&
                !unclear.CanPreview("А") && !unclear.CanPreview("−2 < a") && !unclear.CanPreview("0"),
                "preview only complete choices with consistent labels");
            var previewRows=Task.FromResult(new List<Line> {
                new Line("Какой вариант подходит?",new Rectangle(10,10,500,35)),
                new Line("А. 12",new Rectangle(10,100,60,30)),new Line("Б. 24",new Rectangle(10,180,60,30))});
            var seen=new List<string>();
            bool early=false;
            await WebReview.Run("Gemini",(hits,quiz,review,textReview,show,ct)=>{
                show("А"); show("А. 12");
                early=seen.SequenceEqual(new[]{"А. 12"});
                return Task.FromResult(new Answer{Headline="А. 12",Text="А. 12 Краткое объяснение."});
            },seen.Add,Task.FromResult(new SearchResults()),previewRows,CancellationToken.None,System.Diagnostics.Stopwatch.StartNew());
            Verify(early && seen.Count==1,"full answer line precedes explanation and is only emitted once");
            Verify(Quiz.Guess(new Answer{Text="0. Текст задания обрезан."}) &&
                !Quiz.Guess(new Answer{Text="0. Производная равна нулю."}),"suppress guessed answer on a truncated formula");
            Verify(Quiz.Readable("Купили за 15 ООО Р за З часа")=="Купили за 15 000 Р за 3 часа" &&
                Quiz.Readable("ООО Ромашка")=="ООО Ромашка","normalize OCR only with numeric context");
            Verify(!Quiz.ComplexFormula("Каков предел ответственности от 0 до 100 тыс. рублей?") &&
                !Quiz.ComplexFormula("Доходы от О до оо функции отдела?") &&
                Quiz.ComplexFormula("Найдите предел (ех - х) / х2 при х — О.") &&
                Quiz.ComplexFormula("Сходится интеграл от О до оо функции х / (1"),
                "recognize damaged mathematical limits without enabling ordinary image requests");

            var lines=Task.FromResult(new List<Line> {new Line("Какой город?",Rectangle.Empty)});
            foreach (bool truncated in new[]{true,false})
            {
                var server=new ModelMock(Mode.Gemini,"Москва"){truncateFirst=true,broken=truncated};
                var fake=new QuizSearch();
                bool ok=false;
                try
                {
                    var response=await new ProviderClient(server).Ask(Mode.Gemini,new ServiceSettings{Balance=true,TextOnly=true},
                        "test-Gemini",null,Size.Empty,lines,t=>{},CancellationToken.None,new GigaWeb(fake),null);
                    ok=!truncated && response.Retried && response.Headline=="Москва";
                }
                catch(Notice e) {ok=truncated && e.Message.Contains("неполный");}
                Verify(ok && server.count==2,"truncated Gemini stream shares one retry with review, persistent="+truncated);
            }
            foreach(int code in new[]{503,429,403,401,502})
            {
                var mock=new ModelMock(Mode.Gemini,"Москва"){firstCode=code};
                var client=new ProviderClient(mock);
                bool ok=false;
                try {
                    var r=await client.Ask(Mode.Gemini,new ServiceSettings{TextOnly=true},"test-Gemini",null,
                        new Size(800,600),lines,t=>{},CancellationToken.None,null,null);
                    ok=code==503 && mock.count==2 && r.Retried && r.Headline=="Москва";
                } catch(Notice e) {ok=code!=503 && mock.count==1 && e.Message.Contains(code.ToString());}
                Verify(ok,"Gemini temporary service retry policy "+code);
            }
            foreach(int seconds in new[]{0,15})
            {
                var mock=new ModelMock(Mode.Gemini,"test"){code=503,retrySeconds=seconds};
                bool failed=false;
                try {await new ProviderClient(mock).Ask(Mode.Gemini,new ServiceSettings{TextOnly=true},"test-Gemini",
                    null,Size.Empty,lines,t=>{},CancellationToken.None,null,null);}
                catch(Notice e) {failed=e.Message.Contains("503");}
                Verify(failed && mock.count==(seconds==0?2:1),"bounded retry and server backoff "+seconds);
            }
            var cancelMock=new ModelMock(Mode.Gemini,"test"){code=503};
            using(var cancel=new CancellationTokenSource())
            {
                var request=new ProviderClient(cancelMock).Ask(Mode.Gemini,new ServiceSettings{TextOnly=true},"test-Gemini",
                    null,Size.Empty,lines,t=>{},cancel.Token,null,null);
                cancel.Cancel();
                bool cancelled=false;
                try{await request;} catch(OperationCanceledException){cancelled=true;}
                Verify(cancelled && cancelMock.count==1,"cancel stops the delayed retry");
            }

            // Archive fixtures are optional for a source-only checkout.
            var folder=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SubjectsRun","cards");
            if (!Directory.Exists(folder)) return;
            foreach(var test in new[]{
                new {id=2,value="40 А и 90 Б",row=3}, new {id=7,value="2,4 млн ₽",row=3},
                new {id=8,value="Б → А, 7 млн",row=1},new {id=9,value="1/2",row=3},
                new {id=10,value="-1/4",row=1},new {id=11,value="−1 < a < 2",row=0},
                new {id=12,value="1",row=2},new {id=13,value="4",row=2}
            })
            using(var card=new Bitmap(Path.Combine(folder,test.id+".png")))
            {
                var rows=await Reader.Read(card,CancellationToken.None);
                var quiz=Quiz.Extract(rows);
                bool formula=test.id>=9 && test.id<=12;
                Verify(quiz!=null && quiz.Options.Count==4 && Quiz.NeedsFormulaImage(rows)==formula,
                    "recovered four choices and correct image routing #"+test.id);
                var server=new ModelMock(Mode.Gemini,test.value);
                var profile=new ServiceSettings{TextOnly=true,Balance=true,FormulaImages=true};
                var answer=await Overlay.ProcessImage(card,Mode.Gemini,"test-Gemini",true,t=>{},CancellationToken.None,
                    web:new GigaWeb(new QuizSearch()),profile:profile,providerClient:new ProviderClient(server));
                bool computed=test.id==8 || test.id==13;
                Verify(answer.Boxes.Count==1 && answer.Boxes.Single()==quiz.Options[test.row].Box &&
                    (computed?server.count==0:server.count==1 && server.body.Contains("image_url")==formula),
                    "actual marker with deterministic response #"+test.id);
                if (test.id==12)
                {
                    profile.FormulaImages=false;
                    var strict=new ModelMock(Mode.Gemini,"1");
                    await Overlay.ProcessImage(card,Mode.Gemini,"test-Gemini",true,t=>{},CancellationToken.None,
                        web:new GigaWeb(new QuizSearch()),profile:profile,providerClient:new ProviderClient(strict));
                    Verify(!strict.body.Contains("image_url") && !strict.body.Contains("base64"),"strict text-only mode for broken formula");
                }
            }
        }
    }
}

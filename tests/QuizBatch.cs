using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows;

namespace Focus
{
    internal static partial class Tests
    {
        static void TestQuizSettings()
        {
            var opts=new Options{Mode=Mode.Gemini};
            opts.ActiveKey="test-Gemini";
            opts.Service(Mode.Gemini).TextOnly=true;
            opts.Service(Mode.Gemini).Balance=true;
            Options saved=null;
            var dialog=new Preferences(null,opts,false,o=>{saved=o.Copy();return false;}).Dialog;
            var images=dialog.Item<CheckBox>("FormulaImages");
            var wiki=dialog.Item<CheckBox>("GeminiWiki");
            Verify(images.IsChecked==false && wiki.IsChecked==false && images.Visibility==Visibility.Visible &&
                wiki.Visibility==Visibility.Visible,"Gemini exceptions require opt-in");
            images.IsChecked=true;
            wiki.IsChecked=true;
            var hint=dialog.Item<TextBlock>("Hint").Text;
            Verify(hint.Contains("снимок всей рамки") && hint.Contains("Википедия") &&
                !opts.Service(Mode.Gemini).FormulaImages,"disclose both destinations before saving");
            dialog.Item<RadioButton>("GigaChat").IsChecked=true;
            Verify(wiki.Visibility==Visibility.Collapsed && images.Visibility==Visibility.Collapsed &&
                dialog.Item<CheckBox>("GigaWiki").IsChecked==false,"separate GigaChat preferences");
            dialog.Item<RadioButton>("Gemini").IsChecked=true;
            dialog.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var config=saved.Service(Mode.Gemini);
            Verify(config.FormulaImages && config.TextOnly && config.WikiFallback && config.Balance && !saved.GigaWiki,
                "Gemini preferences survive switching modes");
            dialog.Close();
        }

        static async Task TestNewQuizzes()
        {
            string ordered="Перед запуском обязательны две независимые проверки. А стоит 2 млн и проходит с вероятностью 40%. "+
                "Б стоит 5 млн и проходит с вероятностью 0,9. После провала проект закрывают. Какой порядок минимизирует ожидаемые затраты?";
            string[] choices={"Б → А, 4 млн","А → Б, 6,8 млн","А → Б, 4 млн"};
            var order=ExampleQuiz(ordered,choices);
            Verify(order.CheckMath().Boxes.Single()==order.Options[2].Box,"expected costs with different probabilities, prices and order");
            Verify(ExampleQuiz(ordered,choices[0],choices[1]).CheckMath()==null &&
                ExampleQuiz(ordered.Replace("0,9","1,5"),choices).CheckMath()==null &&
                ExampleQuiz(ordered.Replace("независимые","зависимые"),choices).CheckMath()==null,
                "no match from cost alone or invalid assumptions");
            var ax=ExampleQuiz("Матрица A размера 6 × 9 имеет ранг 4. Какова размерность пространства решений Ax = 0?","5","4","2","6");
            Verify(ax.CheckMath().Boxes.Single()==ax.Options[0].Box,"different rectangular matrix");
            ax.Question=ax.Question.Replace("ранг 4","ранг 7");
            Verify(ax.CheckMath()==null,"rank cannot exceed row count");
            var j=ExampleQuiz("Нильпотентный оператор N действует в пространстве размерности 8. Ранги N, N² и N³ равны 5, 2 и 0. Каковы размеры жордановых блоков?",
                "3, 2 и 1","2, 3 и 3","4, 2 и 2");
            Verify(j.CheckMath().Boxes.Single()==j.Options[1].Box,"Jordan partition with repeated sizes");
            j.Question=j.Question.Replace("5, 2","7, 2");
            Verify(j.CheckMath()==null,"reject inconsistent rank sequence");
            var history=ExampleQuiz("Какой мир завершил войну?","Ясский","Кючук-Кайнарджийский","Адрианопольский");
            Verify(history.Match("Кючук‑Кайнарджийский мир")==history.Options[1] &&
                history.Match("Адрианопольский мирный договор")==history.Options[2] &&
                history.Match("Кючук")==null && history.Match("Ясский мир неверный")==null,
                "historical suffixes must match the complete treaty name");
            var integral=ExampleQuiz("Чему равен предел при п — оо величины п 2 f01 хП(1 - х) dx?","А. 0","Б. 1/2","В. 1","Г. ∞");
            Verify(!integral.CanReviewText() && integral.Match("В. 1. Так как получаем предел")==integral.Options[2] &&
                integral.Match("1/2")==integral.Options[1] && integral.Match("1/20")==null &&
                integral.Match("бесконечность")==integral.Options[3] && !Quiz.ComplexFormula("Каков предел ответственности в 2025 году?") &&
                !Quiz.ComplexFormula("Вычислите 4 × 7 = ?") && !Quiz.ComplexFormula("Предельная цена — 100 рублей?") &&
                !Quiz.ComplexFormula("Чему равен предел выплат — 500 рублей?"),"preserve formula images and avoid false matches");
            var input=new QuizPrompt(true,null,null,integral,true);
            Verify(!input.Question.Contains("f01") && input.SystemText.Contains("степеней"),
                "no corrupt equation in image verification");
            var lines=Task.FromResult(new System.Collections.Generic.List<Line>{
                new Line("Каково условие равновесия покупателя?",Rectangle.Empty),
                new Line("А. Не отправлять",new Rectangle(0,20,100,10))});
            var source=new QuizSearch();
            var result=await new GigaWeb(source,1000,false,true).Lookup(lines,null,CancellationToken.None);
            Verify(result.Single().Url.Host=="ru.wikipedia.org" && source.requests==2 &&
                !source.wikiQuery.Contains("отправлять"),"fallback supplies a source after HTTP 202");
            var success=new FakeSearch();
            success.release.SetResult(true);
            var query=Task.FromResult(new System.Collections.Generic.List<Line>{new Line("Какую планету называют Красной планетой?",Rectangle.Empty)});
            var primary=await new GigaWeb(success,1000,false,true).Lookup(query,null,CancellationToken.None);
            Verify(primary.Count==1 && success.calls==1,"no Wikipedia request when DuckDuckGo succeeds");
        }

        static async Task CheckQuizBatch(string[] args)
        {
            var top=new[]{117,121,117,103,115,0};
            var left=new[]{3,19,13,0,9,0};
            var height=new[]{1026,856,1044,1044,1088,884};
            var expected=new[]{1,2,2,3,2,2};
            var centers=new[]{524,547,613,822,744,595};
            var response=new[]{"А → Б, 8 млн","1","4","3, 2 и 1","Кючук-Кайнарджийский мир","1"};
            for (int i=0;i<6;i++)
            using (var file=new Bitmap(args[i+1]))
            using (var image=file.Clone(new Rectangle(left[i],top[i],Math.Min(1882,file.Width-left[i]),Math.Min(height[i],file.Height-top[i])),System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                var timer=System.Diagnostics.Stopwatch.StartNew();
                var lines=await Reader.Read(image,CancellationToken.None);
                var quiz=Quiz.Extract(lines);
                Verify(quiz!=null && quiz.Options.Count==4 && !quiz.Question.Contains("•"),"four choices on screen "+(i+1));
                bool formula=i==1 || i==5;
                bool computed=i==0 || i==2 || i==3;
                var server=new ModelMock(Mode.Gemini,response[i]);
                var search=new QuizSearch();
                var profile=new ServiceSettings{Model="gemini-3.5-flash-lite",Balance=true,TextOnly=true,FormulaImages=true,WikiFallback=true};
                var result=await Overlay.ProcessImage(image,Mode.Gemini,"test-Gemini",true,t=>{},CancellationToken.None,
                    web:new GigaWeb(search,1000,false,true),profile:profile,providerClient:new ProviderClient(server));
                var choice=quiz.Options[expected[i]];
                Console.WriteLine((i+1)+" ("+timer.ElapsedMilliseconds+" ms) "+result.Engine+" "+result.Text.Split('\n')[0]);
                Verify(result.Boxes.Count==1 && result.Boxes[0]==choice.Box &&
                    choice.Box.Top<centers[i] && choice.Box.Bottom>centers[i],"marker on the expected row "+(i+1));
                if (computed)
                    Verify(server.count==0 && search.requests==0 && result.Engine.Contains("локальная"),"exact calculation bypasses the network");
                else
                {
                    Verify(profile.TextOnly && server.count==1 && server.body.Contains("image_url")==formula &&
                        !server.body.Contains("f01") && result.Text.StartsWith(choice.Text) &&
                        search.requests==2 && !search.wikiQuery.Contains("Кайнарджийский"),"correct Gemini input, display and HTTP 202 fallback");
                    if (formula)
                    {
                        profile.FormulaImages=false;
                        var text=new ModelMock(Mode.Gemini,"1");
                        await Overlay.ProcessImage(image,Mode.Gemini,"test-Gemini",false,t=>{},CancellationToken.None,
                            web:new GigaWeb(new QuizSearch()),profile:profile,providerClient:new ProviderClient(text));
                        Verify(!text.body.Contains("image_url") && !text.body.Contains("base64"),"strict text mode remains private");
                    }
                }
            }
        }
    }
}

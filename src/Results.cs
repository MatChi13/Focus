using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using D = System.Drawing;

namespace Focus
{
    internal sealed partial class Overlay
    {
        private CancellationTokenSource running;
        private string copyText="";
        private readonly DispatcherTimer clock=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
        private readonly Stopwatch watch=new Stopwatch();
        internal static string TimeLabel(TimeSpan elapsed)
        {
            return elapsed.TotalSeconds.ToString("0.00",System.Globalization.CultureInfo.GetCultureInfo("ru-RU"))+" с";
        }
        private string Seconds { get { return TimeLabel(watch.Elapsed); } }
        internal static readonly TimeSpan Target=TimeSpan.FromSeconds(4);
        internal static string ProgressLabel(string stage,TimeSpan elapsed,TimeSpan? first)
        {
            if (first.HasValue) return "Ответ за "+TimeLabel(first.Value)+" · пояснение…";
            return (elapsed>=Target ? "Нужно больше 4 с" : stage)+"  ·  "+TimeLabel(elapsed);
        }

        private void Display(string caption, string body, bool idle, bool error)
        {
            status.Text=caption;
            status.Foreground=Window.Item<System.Windows.Shapes.Ellipse>("Dot").Fill=Palette(error?"ErrorInk":"Accent");
            detail.Text=body;
            detail.Foreground=Palette(idle?"Subtle":"Body");
            detail.FontSize=idle?14:15;
            Button("Sample").Visibility=Show(idle || demo!=null);
            Button("Sample").Content=demo==null?"Пример":"Убрать пример";
            Button("Sample").ToolTip=demo==null?"Открыть задачу для нейросети. Запрос отправится по кнопке «Найти».":"Вернуться к странице";
            Button("Configure").Visibility=Show(idle && !error && demo==null && (prefs.Mode==Mode.Local || prefs.Mode==Mode.Wiki));
            Button("Copy").Visibility=Show(!idle && running==null && !error);
            Button("Copy").Content="\uE8C8";
            Button("Clear").Visibility=Show(!idle);
            Window.Item<ScrollViewer>("Scroll").ScrollToTop();
        }

        private void Idle()
        {
            string label,help;
            switch (prefs.Mode)
            {
                case Mode.Gemini: case Mode.Claude: case Mode.DeepSeek: case Mode.OpenRouter:
                    var service=prefs.Service(prefs.Mode);
                    label=(service.Balance?"Баланс · ":"")+prefs.Mode+" · "+service.Model;
                    help=Provider.Disclosure(prefs.Mode,service);
                    break;
                case Mode.GigaChat:
                    label="GigaChat "+GigaClient.Label(prefs.GigaChoice);
                    if (prefs.GigaBalance)
                    {
                        label="Баланс · "+label;
                        help="GigaChat получит "+(GigaClient.UsesImage(prefs.GigaChoice)?"снимок":"текст")+
                            ", DuckDuckGo — текст вопроса."+(prefs.GigaWiki?" Википедия получит ключевые слова.":"")+
                            " Сначала появится краткий ответ, затем результат проверки.";
                    }
                    else help=GigaClient.UsesImage(prefs.GigaChoice)
                        ? "Фокус загрузит снимок в GigaChat и запросит удаление после ответа. Веб-поиск отключён."
                        : "В GigaChat отправится распознанный текст. Снимок останется на компьютере. Веб-поиск отключён.";
                    break;
                case Mode.Balance: label="Баланс · цель 4 с"; help="Простые примеры решаются локально. Остальные снимки получит OpenAI. Поиск включается при необходимости."; break;
                case Mode.Web: label="Поиск в сети"; help="Поместите вопрос и варианты в рамку. По кнопке «Найти» снимок получит OpenAI."; break;
                case Mode.Fast: label="Быстрый ответ"; help="Поместите вопрос в рамку. OpenAI ответит по снимку без веб-поиска."; break;
                case Mode.Wiki: label="Википедия"; help="Выделите вопрос. В Википедию отправится распознанный текст. Снимок останется на компьютере."; break;
                default: label="Локально"; help="Наведите рамку на текст или арифметический пример. Для ответа по скриншоту настройте поиск."; break;
            }
            if (prefs.Mode!=Mode.Local && prefs.Mode!=Mode.Wiki)
                label=Options.PlanName(prefs.CurrentPlan)+" · "+Provider.Name(prefs.Mode)+(Provider.IsNew(prefs.Mode)?" · "+prefs.Service(prefs.Mode).Model:prefs.Mode==Mode.GigaChat?" "+GigaClient.Label(prefs.GigaChoice):"");
            if (prefs.Mode==Mode.Balance && prefs.OpenParallel) help="OpenAI получит снимок. DuckDuckGo получит текст вопроса.";
            if (demo!=null)
            {
                label="Пример · "+Provider.Name(prefs.Mode);
                help="Нажмите «Найти», чтобы отправить задание в "+Provider.Name(prefs.Mode)+". "+
                    (prefs.ParallelWeb || prefs.Mode==Mode.Web?"Включён веб-поиск. ":"")+"Запросы могут быть платными.";
            }
            if (activeKey==0) { label="Сочетание занято"; help="Выберите другие клавиши в настройках. Кнопка «Найти» доступна."; }
            Display(label,help,true,activeKey==0);
        }

        private void Waiting()
        {
            bool busy=running!=null;
            Button("Quick").IsEnabled=!busy;
            Text("RunTitle").Text=busy?"Стоп":"Найти";
            Text("RunIcon").Text=busy?"\uE71A":"\uE721";
            Button("Run").ToolTip=busy?"Отменить запрос":"Распознать область внутри рамки";
            if (busy) { watch.Restart(); clock.Start(); }
            else { watch.Stop(); clock.Stop(); }
        }

        private void Stop()
        {
            if (running==null) return;
            var old=running;
            running=null;
            old.Cancel();
            Waiting();
            if (!closed) Idle();
        }

        private async void Run()
        {
            if (closed || modal || Window.WindowState!=WindowState.Normal) return;
            if (running!=null) { Stop(); return; }
            if (switcher!=null) switcher.IsOpen=false;
            var operation = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            running=operation;
            CancellationToken token=operation.Token;
            Mode mode=prefs.Mode;
            var example=demo==null?null:(FrameworkElement)demo.Content;
            string effort=prefs.OpenAIEffort;
            var profile=Provider.IsNew(mode)?prefs.Service(mode).Copy():null;
            if (profile!=null) profile.Automatic=prefs.AutoDepth(profile.Model);
            var strategy=profile??new ServiceSettings { Precise=prefs.CurrentPlan==Plan.Precise,
                Automatic=prefs.AutoDepth(Reasoning.OpenAIModel) };
            var plan=prefs.CurrentPlan;
            bool balance=Provider.IsOpenAI(mode) || mode==Mode.GigaChat || profile!=null;
            bool web=prefs.ParallelWeb;
            var search=!web ? null : mode==Mode.Gemini && profile.WikiFallback ? GigaWeb.Fallback :
                GigaWeb.For(mode==Mode.GigaChat && prefs.GigaWiki);
            var gigaChoice=prefs.GigaChoice;
            var gigaClient=mode==Mode.GigaChat ? GigaClient.For(prefs.GigaDirect) : null;
            TimeSpan? first=null;
            string stage=mode==Mode.GigaChat ? "GigaChat" : balance ? "Баланс" : mode==Mode.Web ? "Поиск в сети" : mode==Mode.Fast ? "Анализ снимка" : mode==Mode.Wiki?"Поиск статьи":"Распознавание";
            if (mode!=Mode.Local && mode!=Mode.Wiki) stage=Provider.Name(mode)+" · "+Options.PlanName(plan);
            EventHandler tick=delegate {
                if (running==operation) status.Text=(web || plan==Plan.Precise) && first.HasValue ? "Предварительно за "+TimeLabel(first.Value)+" · проверяю…" :
                    balance && plan==Plan.Balance ? ProgressLabel(stage,watch.Elapsed,first) : stage+"  ·  "+Seconds;
            };
            clock.Tick+=tick;
            Waiting();
            Display(stage,"",false,false);
            try
            {
                bool marked=marker!=null;
                RemoveMarker();
                if (marked) Desktop.DwmFlush();
                D.Rectangle bounds=Desktop.Pixels(area);
                bool show=prefs.Mark;
                string key=prefs.ActiveKey;
                Action<string> preview=t=>Window.Dispatcher.BeginInvoke(new Action(()=>{
                    if (running==operation && !token.IsCancellationRequested && !first.HasValue) detail.Text=t;
                }));
                Action<string> partial=t=>Window.Dispatcher.BeginInvoke(new Action(()=>{
                    if (running!=operation || token.IsCancellationRequested) return;
                    detail.Text=t;
                    if (balance && !first.HasValue)
                    {
                        first=watch.Elapsed;
                        tick(null,EventArgs.Empty);
                    }
                }));
                using (var shot=example==null ? Desktop.Capture(bounds) : ExampleImage(example,bounds.Size))
                {
                    var result=await Task.Run(()=>ProcessImage(shot,mode,key,show,partial,token,gigaChoice,gigaClient,
                        search,preview,strategy,openAIEffort:effort,example:example!=null),token);
                    if (operation!=running) return;
                    token.ThrowIfCancellationRequested();
                    running=null; Waiting();
                    copyText=result.Text;
                    TimeSpan latency=watch.Elapsed;
                    string caption=balance ? result.Engine+" · ответ за "+TimeLabel(latency) : result.Engine+"  ·  "+Seconds;
                    if (example!=null && Provider.IsOpenAI(mode)) caption="OpenAI · "+caption;
                    Display(caption,result.Text,false,false);
                    if (balance && Math.Round(latency.TotalSeconds,2,MidpointRounding.AwayFromZero)>(plan==Plan.Fast?2:plan==Plan.Precise?15:5))
                        status.Foreground=Window.Item<System.Windows.Shapes.Ellipse>("Dot").Fill=Palette("ErrorInk");
                    if ((web || mode==Mode.Web) && result.Links.Count>0) detail.Inlines.Add(new Run("\nРезультаты поиска") { FontSize=13, Foreground=Palette("Subtle") });
                    AddLinks(result.Links);
                    if (show && result.Boxes.Count>0 && bounds==Desktop.Pixels(area))
                    {
                        using (var now=example==null ? Desktop.Capture(bounds) : ExampleImage(example,bounds.Size))
                        {
                            if (Unchanged(shot,now,result.Boxes)) DrawMarker(bounds,result.Boxes);
                            else status.Text="Страница изменилась  ·  "+Seconds;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                if (running==operation)
                {
                    running=null; Waiting();
                    string help=token.IsCancellationRequested?"Ожидание превысило 40 секунд. Проверьте подключение и повторите запрос." :
                        ex is Notice ? ex.Message :
                        ex is HttpRequestException || ex is System.IO.IOException ? Diagnostics.NetworkHelp(ex) :
                        "Проверьте, что область видна на экране. Откройте настройки и попробуйте ещё раз.";
                    Display("Не удалось получить ответ",help,false,true);
                }
                else if (!closed && running==null && !token.IsCancellationRequested) status.Text="Ответ без подсветки";
            }
            finally { clock.Tick-=tick; operation.Dispose(); }
        }

        private void AddLinks(List<Uri> links)
        {
            if (links.Count>0) detail.Inlines.Add(new LineBreak());
            for (int i=0; i<links.Count; i++)
            {
                var uri=links[i];
                var link=new Hyperlink(new Run("["+(i+1)+"] "+uri.Host.Replace("www.",""))) {
                    Foreground=Palette("Accent"), ToolTip=uri.AbsoluteUri, FontSize=13
                };
                link.Click+=delegate {
                    try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true}); }
                    catch { status.Text="Не удалось открыть ссылку"; }
                };
                detail.Inlines.Add(link);
                detail.Inlines.Add(new Run("   "));
            }
        }

        internal static async Task<Answer> ProcessImage(D.Bitmap shot, Mode mode, string key,
            bool mark,Action<string> progress,CancellationToken token,
            GigaVariant gigaChoice=GigaVariant.ProImage,GigaClient gigaClient=null,GigaWeb web=null,Action<string> preview=null,
            ServiceSettings profile=null,ProviderClient providerClient=null,string openAIEffort=null,bool example=false)
        {
            if (example && (mode==Mode.Local || mode==Mode.Wiki))
                throw new Notice("Для примера выберите нейросеть в настройках.");
            var elapsed=Stopwatch.StartNew();
            bool precise=mode==Mode.Web || profile!=null && profile.Precise && (profile.Balance || mode==Mode.GigaChat && web!=null);
            if (mode==Mode.Local || mode==Mode.Wiki)
            {
                var lines=await ReadLines(shot,token,true);
                if (lines.Count==0) throw new Notice("Текст не найден. Увеличьте масштаб страницы или включите поиск по снимку в настройках.");
                var calc=Matching.Calculate(lines);
                if (calc!=null) return calc;
                if (mode==Mode.Wiki) return await Search.Wiki(lines,token);
                return new Answer { Engine="Текст с экрана", Text=string.Join("\n",lines.Select(l=>l.Text)) };
            }

            bool giga=mode==Mode.GigaChat;
            bool external=Provider.IsNew(mode);
            if (external && profile==null) profile=new ServiceSettings();
            bool textOnly=external ? profile.TextOnly : giga && !GigaClient.UsesImage(gigaChoice);
            bool balance=mode==Mode.Balance || giga || external || mode==Mode.Web;
            // The copy belongs to OCR. A slow recognition job cannot keep the UI
            // waiting or use the captured bitmap after the request is disposed.
            var local=(mark || balance) ? ReadCopy((D.Bitmap)shot.Clone(),token) : Task.FromResult(new List<Line>());
            var headStart=balance ? Task.Delay(giga && web!=null ? 550 : 160,token) : null;
            byte[] bytes=textOnly ? null : Search.Encode(shot);
            token.ThrowIfCancellationRequested();
            if (balance)
            {
                if (textOnly || string.IsNullOrWhiteSpace(key)) await local;
                else await Task.WhenAny(local,headStart);
                token.ThrowIfCancellationRequested();
                if (!example && !precise && local.Status==TaskStatus.RanToCompletion)
                {
                    var computed=Matching.SimpleQuestion(local.Result);
                    if (computed==null && ((giga && web!=null) || (external && profile.Balance)))
                    {
                        var quiz=Quiz.Extract(local.Result);
                        if (quiz!=null)
                        {
                            computed=quiz.CheckMath() ?? quiz.CheckEconomics();
                            if (computed==null && giga) computed=await web.CheckRegistry(quiz,token);
                        }
                    }
                    if (computed!=null)
                    {
                        if (!mark) computed.Boxes.Clear();
                        return computed;
                    }
                }
            }
            bool formulaImage=mode==Mode.Gemini && textOnly && profile.FormulaImages && Quiz.NeedsFormulaImage(await local);
            if (formulaImage)
            {
                // This exception is per request. Never change the saved text-only profile.
                profile=profile.Copy();
                profile.TextOnly=false;
                bytes=Search.Encode(shot);
            }
            Answer answer;
            if (external)
                answer=await (providerClient??ProviderClient.Shared).Ask(mode,profile,key,bytes,shot.Size,local,progress,token,web,preview,elapsed);
            else if (giga)
            {
                string recognized=textOnly ? string.Join("\n",(await local).Select(l=>l.Text)) : null;
                answer=await (gigaClient??GigaClient.For(false)).Ask(key,gigaChoice,bytes,recognized,shot.Size,progress,token,web,local,preview,precise,elapsed);
            }
            else
            {
                if (profile!=null && profile.Automatic==true)
                    openAIEffort=Options.Depth(mode,mode==Mode.Web ? Plan.Precise : mode==Mode.Balance?Plan.Balance:Plan.Fast,
                        Reasoning.OpenAIModel,null,local.Status==TaskStatus.RanToCompletion?local.Result:null);
                answer=await Search.OpenAI(bytes,shot.Size,key,mode,progress,token,openAIEffort,web,local,preview,elapsed);
            }
            if (formulaImage) answer.Engine+=" · снимок рамки";
            if (answer.SuppressMarker || (!mark && answer.Picks.Count<2 && !(answer.Headline??"").Contains(" • "))) return answer;
            if (balance && !local.IsCompleted)
            {
                await Task.WhenAny(local,Task.Delay(400,token));
                token.ThrowIfCancellationRequested();
                if (!local.IsCompleted) return answer;
            }
            var ocr=await local;
            var options=Quiz.Extract(ocr);
            if (options!=null && options.MarkMultiple(answer,mark)) return answer;
            if (options==null && (answer.Picks.Count>1 || (answer.Headline??"").Contains(" • ")))
            {
                answer.SuppressMarker=true;
                answer.Text+="\nНе удалось распознать весь список вариантов для подсветки.";
                return answer;
            }
            if (!mark) return answer;
            // A correct answer can arrive without a machine-readable @pick.
            // Restrict recovery to the option group so a repeated term in the
            // question, hint or explanation cannot attract the marker.
            if (balance && answer.Picks.Count<=1)
            {
                if (options!=null)
                {
                    var row=options.Match(answer.Headline);
                    if (row!=null && (answer.Picks.Count==0 || options.Match(answer.Picks[0].Text)==row))
                    {
                        answer.Boxes.Add(row.Box);
                        if (external) Quiz.DisplayChoice(answer,row);
                    }
                    return answer;
                }
            }
            foreach (var pick in answer.Picks.Take(12))
            {
                var r=Matching.Find(pick,ocr,balance);
                if (r.Width>0 && r.Height>0 && !answer.Boxes.Contains(r)) answer.Boxes.Add(r);
            }
            return answer;
        }

        private static Task<List<Line>> ReadCopy(D.Bitmap copy,CancellationToken token)
        {
            return Task.Run(async ()=>{
                using (copy) return await ReadLines(copy,token,false);
            });
        }

        private static async Task<List<Line>> ReadLines(D.Bitmap shot,CancellationToken token,bool required)
        {
            try { return await Reader.Read(shot,token); }
            catch (OperationCanceledException) { throw; }
            catch (Exception) {
                if (required) throw new Notice("Распознавание Windows недоступно. Проверьте языковой пакет или выберите режим OpenAI.");
                return new List<Line>();
            }
        }

        internal static bool Unchanged(D.Bitmap previous,D.Bitmap current,IEnumerable<D.Rectangle> boxes)
        {
            foreach (var r in boxes)
            {
                int changed=0,total=0;
                for (int y=r.Top;y<r.Bottom;y+=Math.Max(1,r.Height/25))
                for (int x=r.Left;x<r.Right;x+=Math.Max(1,r.Width/120))
                {
                    if (x<0 || y<0 || x>=previous.Width || y>=previous.Height) continue;
                    var a=previous.GetPixel(x,y);
                    var b=current.GetPixel(x,y);
                    total++;
                    if (Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B)>140) changed++;
                }
                if (total==0 || changed>total*0.045) return false;
            }
            return true;
        }

        private void RemoveMarker()
        {
            if (marker!=null) { marker.Close(); marker=null; }
        }

        private void DrawMarker(D.Rectangle b,List<D.Rectangle> boxes)
        {
            double scale=Window.Scale();
            Canvas canvas=new Canvas { ClipToBounds=true };
            marker=new Window {
                Owner=Window, ShowInTaskbar=false, Topmost=true, ShowActivated=false, AllowsTransparency=true,
                WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize, Background=Brushes.Transparent,
                IsHitTestVisible=false, Focusable=false, Content=canvas,
                Left=Window.Left,Top=Window.Top,Width=b.Width/scale,Height=b.Height/scale
            };
            marker.SourceInitialized+=delegate {
                var h=marker.Handle();
                Desktop.SetWindowLongPtrW(h,-20,Desktop.GetWindowLongPtrW(h,-20)|0x080000A0);
                Desktop.Place(marker,b);
            };
            foreach (var r in boxes)
            {
                double x=Math.Max(1,r.X/scale-8), y=Math.Max(1,r.Y/scale-6);
                double w=Math.Min(b.Width/scale-x-1, r.Width/scale+16);
                double h=Math.Min(b.Height/scale-y-1,Math.Max(22,r.Height/scale+12));
                if (w<=1 || h<=1) continue;
                var highlight=new Border { Width=w, Height=h, Background=Ink("#3321E2A3"), BorderBrush=Ink("#00AB79"),
                    CornerRadius=new CornerRadius(7), BorderThickness=new Thickness(2) };
                Canvas.SetTop(highlight,y); Canvas.SetLeft(highlight,x); canvas.Children.Add(highlight);
                var check=new Border { Background=Ink("#008963"), Width=22,Height=22,CornerRadius=new CornerRadius(11),
                    Child=new TextBlock { Text="\uE73E", FontFamily=new FontFamily("Segoe MDL2 Assets"), FontSize=13,
                        Foreground=Brushes.White, HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center } };
                Canvas.SetLeft(check,x>=29?x-27:Math.Min(x+w+4,b.Width/scale-23));
                Canvas.SetTop(check,y+h/2-11); canvas.Children.Add(check);
            }
            marker.Show();
            Desktop.Place(marker,b);
        }
    }
}

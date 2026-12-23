using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Focus
{
    internal static class Appearance
    {
        internal static void Set(FrameworkElement view,bool light)
        {
            var all=view.Resources.MergedDictionaries;
            for (int i=all.Count-1;i>=0;i--)
                if (all[i].Contains("PrimaryFill")) all.RemoveAt(i);
            if (light) all.Add((ResourceDictionary)Desktop.View("Light"));
        }
    }

    internal sealed partial class Preferences
    {
        private CancellationTokenSource probe;
        private readonly CancellationTokenSource updates=new CancellationTokenSource();

        private void SetupExtras()
        {
            Appearance.Set(Dialog,edit.Light);
            var theme=Dialog.Item<ComboBox>("ThemeChoice");
            theme.SelectedIndex=edit.Light?1:0;
            theme.SelectionChanged+=delegate {
                edit.Light=theme.SelectedIndex==1;
                Appearance.Set(Dialog,edit.Light);
            };
            var parallel=Dialog.Item<CheckBox>("OpenParallel");
            parallel.Click+=delegate {edit.OpenParallel=parallel.IsChecked==true;RenderMode();};
            var auto=Dialog.Item<CheckBox>("AutoDepth");
            auto.Click+=delegate {
                if (Provider.IsOpenAI(edit.Mode)) edit.OpenAuto=auto.IsChecked==true;
                else if (Provider.IsNew(edit.Mode)) edit.Service(edit.Mode).Automatic=auto.IsChecked==true;
                RenderEffort();
            };
            Dialog.Item<Button>("ProbeKey").Click+=delegate {StartProbe(true);};
            Dialog.Item<Button>("ProbeHost").Click+=delegate {StartProbe(false);};
            Dialog.Item<TextBlock>("VersionLabel").Text=Diagnostics.VersionLabel;
            Dialog.Item<CheckBox>("Updates").IsChecked=edit.CheckUpdates;
            Dialog.Item<Button>("CheckUpdate").Click+=CheckVersion;
            Dialog.Item<Button>("ReleasePage").Click+=delegate {
                if (!Diagnostics.OpenRelease()) Error("Не удалось открыть страницу выпуска.");
            };
            Dialog.Closed+=delegate {ResetProbe(); updates.Cancel();updates.Dispose();};
        }

        private async void CheckVersion(object sender,RoutedEventArgs e)
        {
            var button=Dialog.Item<Button>("CheckUpdate");
            var view=Dialog.Item<TextBlock>("UpdateResult");
            var page=Dialog.Item<Button>("ReleasePage");
            button.IsEnabled=false;
            view.Text="Проверяю GitHub…";
            page.Visibility=Visibility.Collapsed;
            try
            {
                var recent=await Diagnostics.LatestVersion(updates.Token);
                view.Text=recent>Diagnostics.Current?"Доступна версия "+recent+".":"Установлена актуальная версия. На GitHub — "+recent+".";
                page.Visibility=Show(recent>Diagnostics.Current);
            }
            catch(Exception ex){ view.Text=Diagnostics.NetworkHelp(ex); }
            finally { button.IsEnabled=true; }
        }

        private void ResetProbe()
        {
            if (probe!=null) probe.Cancel();
            probe=null;
            Dialog.Item<TextBlock>("ProbeResult").Visibility=Visibility.Collapsed;
            Dialog.Item<Button>("ProbeKey").IsEnabled=Dialog.Item<Button>("ProbeHost").IsEnabled=true;
        }

        private async void StartProbe(bool auth)
        {
            if (probe!=null) return;
            var result=Dialog.Item<TextBlock>("ProbeResult");
            result.Visibility=Visibility.Visible;
            result.Text=auth?"Проверяю доступ без генерации…":"Проверяю HTTPS без ключа…";
            Dialog.Item<Button>("ProbeKey").IsEnabled=Dialog.Item<Button>("ProbeHost").IsEnabled=false;
            using (var op=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                probe=op;
                var clock=System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    string label=Provider.Name(edit.Mode);
                    string status=await Diagnostics.Probe(edit.Mode,auth?RequiredKey():null,edit.GigaDirect,op.Token);
                    if (probe==op) result.Text=label+" · "+Overlay.TimeLabel(clock.Elapsed)+" · "+status;
                }
                catch(Exception ex) { if (probe==op) result.Text=Diagnostics.NetworkHelp(ex); }
                finally
                {
                    if (probe==op)
                    {
                        probe=null;
                        Dialog.Item<Button>("ProbeKey").IsEnabled=Dialog.Item<Button>("ProbeHost").IsEnabled=true;
                    }
                }
            }
        }
    }

    internal sealed partial class Overlay
    {
        private readonly CancellationTokenSource updateLife=new CancellationTokenSource();
        private bool checkingVersion;
        private Popup switcher;
        private Brush Palette(string name){return (Brush)Window.FindResource(name);}

        private async void CheckAtStart()
        {
            if (!prefs.CheckUpdates || closed || checkingVersion) return;
            checkingVersion=true;
            try
            {
                var release=await Diagnostics.LatestVersion(updateLife.Token);
                if (closed || !prefs.CheckUpdates || release<=Diagnostics.Current) return;
                var badge=Button("UpdateBadge");
                badge.ToolTip="Доступен Фокус "+release+" · открыть GitHub";
                badge.Visibility=Visibility.Visible;
                Layout();
            }
            catch (Exception) { /* The manual check in Settings exposes network errors. */ }
            finally { checkingVersion=false; }
        }

        private static string ServiceName(Mode m)
        {
            return m==Mode.Local?"Локально":m==Mode.Wiki?"Википедия":Provider.Name(m);
        }

        private void QuickMenu()
        {
            if (running!=null || modal || closed) return;
            if (switcher!=null && switcher.IsOpen) {switcher.IsOpen=false;return;}
            switcher=BuildMenu(prefs,SwitchTo);
            switcher.IsOpen=true;
        }

        internal Popup BuildMenu(Options prefs,Action<Options> select)
        {
            var stack=new StackPanel();
            var popup=new Popup {PlacementTarget=Button("Quick"),Placement=PlacementMode.Bottom,
                StaysOpen=false,AllowsTransparency=true,VerticalOffset=6};
            popup.Child=new Border { Child=stack,Padding=new Thickness(10),Background=Palette("Panel"),
                BorderBrush=Palette("Outline"), BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(11),Width=282 };
            Action<string> heading=title=>stack.Children.Add(new TextBlock {Text=title,FontSize=12,Foreground=Palette("Muted"),
                Margin=new Thickness(6,4,0,5),FontWeight=FontWeights.SemiBold});
            Func<string,bool,Action,Button> item=(text,selected,action)=>{
                var b=new Button {Content=text,Margin=new Thickness(2),Padding=new Thickness(5,0,5,0),
                    Background=Palette(selected?"Tint":"Surface"),Foreground=Palette(selected?"Accent":"Body"),
                    FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal};
                b.Click+=delegate {popup.IsOpen=false;action();};
                return b;
            };
            heading("Сервис");
            var grid=new UniformGrid {Columns=2};
            var open=Provider.IsOpenAI(prefs.Mode)?prefs.Mode:Provider.IsOpenAI(prefs.LastOpenAI)?prefs.LastOpenAI:Mode.Balance;
            foreach(var m in new[]{open,Mode.GigaChat,Mode.Gemini,Mode.Claude,Mode.DeepSeek,Mode.OpenRouter,Mode.Wiki,Mode.Local})
            {
                var next=prefs.Copy();
                if (Provider.IsOpenAI(prefs.Mode)) next.LastOpenAI=prefs.Mode;
                next.Mode=m;
                var b=item(ServiceName(m),prefs.Mode==m,()=>select(next));
                if (m!=Mode.Wiki && m!=Mode.Local) b.ToolTip=Options.PlanName(next.CurrentPlan)+" · "+
                    (Provider.IsNew(m)?next.Service(m).Model:m==Mode.GigaChat?GigaClient.Label(next.GigaChoice):Reasoning.OpenAIModel);
                grid.Children.Add(b);
            }
            stack.Children.Add(grid);
            if (prefs.Mode!=Mode.Local && prefs.Mode!=Mode.Wiki)
            {
                heading("Режим ответа");
                var modes=new UniformGrid {Columns=3};
                foreach(var plan in new[]{Plan.Fast,Plan.Balance,Plan.Precise})
                {
                    var next=prefs.Copy();
                    next.CurrentPlan=plan;
                    var b=item(Options.PlanName(plan),plan==prefs.CurrentPlan,()=>select(next));
                    b.ToolTip=Options.PlanHint(plan)+(next.ParallelWeb?" DuckDuckGo получит текст вопроса.":"");
                    modes.Children.Add(b);
                }
                stack.Children.Add(modes);
            }
            return popup;
        }

        private void SwitchTo(Options next)
        {
            if (running!=null || closed) return;
            if (next.Mode!=Mode.Local && next.Mode!=Mode.Wiki)
            {
                try { Provider.ValidateKey(next.Mode,next.ActiveKey); }
                catch(Notice) { Configure(false,next);return; }
            }
            try
            {
                if (!Register(next,true)) throw new Notice("Выберите свободную горячую клавишу.");
                if (next.Mode!=Mode.GigaChat) GigaClient.ForgetAll();
                RemoveMarker();
                CloseDemo();
                Layout();
                Idle();
            }
            catch(Exception) { Display("Не удалось сменить сервис","Проверьте настройки и сочетание клавиш.",false,true); }
        }
    }
}

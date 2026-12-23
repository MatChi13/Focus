using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Focus
{
    internal sealed partial class Preferences
    {
        internal readonly Window Dialog=(Window)Desktop.View("Settings");
        private readonly Options edit;
        private readonly Func<Options,bool> commit;
        private CancellationTokenSource checking;
        private readonly Dictionary<Mode,PasswordBox> passwords=new Dictionary<Mode,PasswordBox>();

        private bool updating;
        private PasswordBox Password { get { return passwords[Provider.IsOpenAI(edit.Mode)?Mode.Balance:edit.Mode]; } }
        private static Visibility Show(bool state) { return state?Visibility.Visible:Visibility.Collapsed; }

        internal Preferences(Window owner,Options options, bool configure, Func<Options,bool> save)
        {
            edit=options.Copy();
            commit=save;
            if (owner!=null) Dialog.Owner=owner;
            Dialog.MaxHeight=SystemParameters.WorkArea.Height;
            Dialog.SizeChanged+=delegate {
                if (!Dialog.IsLoaded || double.IsNaN(Dialog.Top)) return;
                var bounds=System.Windows.Forms.Screen.FromHandle(Dialog.Handle()).WorkingArea;
                double scale=Dialog.Scale();
                double limit=bounds.Bottom/scale-Dialog.ActualHeight;
                Dialog.Top=Math.Max(bounds.Top/scale,Math.Min(limit,Dialog.Top));
            };
            Dialog.Item<TextBlock>("Head").MouseLeftButtonDown+=(s,e)=>Dialog.DragMove();
            Dialog.Item<Button>("Back").Click+=delegate { Dialog.Close(); };
            Dialog.Item<Button>("Cancel").Click+=delegate { Dialog.Close(); };
            Dialog.Item<Button>("Manual").Click+=delegate {
                try { Process.Start(new ProcessStartInfo(ManualPath()) { UseShellExecute=true }); }
                catch { Error("Не удалось открыть инструкцию. Откройте Guide.html рядом с Focus.exe в браузере."); }
            };
            Dialog.Item<CheckBox>("Mark").IsChecked=edit.Mark;
            passwords[Mode.Balance]=Dialog.Item<PasswordBox>("Secret");
            passwords[Mode.GigaChat]=Dialog.Item<PasswordBox>("GigaSecret");
            foreach (var provider in Provider.All)
            {
                var box=new PasswordBox { Background=System.Windows.Media.Brushes.Transparent, Foreground=System.Windows.Media.Brushes.White,
                    CaretBrush=System.Windows.Media.Brushes.White, BorderThickness=new Thickness(0),FontSize=14,MaxLength=2048 };
                System.Windows.Automation.AutomationProperties.SetName(box,"Ключ "+provider.Type+" API");
                box.SetResourceReference(Control.ForegroundProperty,"Body");
                box.SetResourceReference(PasswordBox.CaretBrushProperty,"Body");
                passwords.Add(provider.Type,box);
                Dialog.Item<Grid>("Passwords").Children.Add(box);
            }
            SetupExtras();
            foreach (var entry in passwords.Values) entry.PasswordChanged+=delegate {ResetProbe();};
            var wiki=Dialog.Item<CheckBox>("GigaWiki");
            wiki.IsChecked=edit.GigaWiki;
            RoutedEventHandler changeWiki=delegate {
                edit.GigaWiki=wiki.IsChecked==true;
                RenderMode();
            };
            wiki.Checked+=changeWiki;
            wiki.Unchecked+=changeWiki;
            var formula=Dialog.Item<CheckBox>("FormulaImages");
            var reserve=Dialog.Item<CheckBox>("GeminiWiki");
            RoutedEventHandler changeGemini=delegate {
                if (updating || edit.Mode!=Mode.Gemini) return;
                var profile=edit.Service(Mode.Gemini);
                profile.FormulaImages=formula.IsChecked==true;
                profile.WikiFallback=reserve.IsChecked==true;
                RenderMode();
            };
            formula.Checked+=changeGemini;
            formula.Unchecked+=changeGemini;
            reserve.Checked+=changeGemini;
            reserve.Unchecked+=changeGemini;
            var direct=Dialog.Item<CheckBox>("GigaDirect");
            direct.IsChecked=edit.GigaDirect;
            RoutedEventHandler changeRoute=delegate {
                edit.GigaDirect=direct.IsChecked==true;
                ResetProbe();
                ClearNetworkCheck();
                RenderMode();
            };
            direct.Checked+=changeRoute;
            direct.Unchecked+=changeRoute;
            Dialog.Item<Button>("CheckNetwork").Click+=CheckNetwork;
            var onlyText=Dialog.Item<CheckBox>("TextOnly");
            RoutedEventHandler switchText=delegate {
                if (updating || !Provider.IsNew(edit.Mode)) return;
                edit.Service(edit.Mode).TextOnly=onlyText.IsChecked==true;
                RenderMode();
            };
            onlyText.Checked+=switchText;
            onlyText.Unchecked+=switchText;
            var modelId=Dialog.Item<TextBox>("ModelId");
            var drafts=new Dictionary<Mode,string>();
            modelId.TextChanged+=delegate {
                if (Provider.IsNew(edit.Mode)) drafts[edit.Mode]=modelId.Text;
                CancelCatalog();
                ResetProbe();
                RenderEffort();
            };
            Dialog.Item<ComboBox>("Effort").SelectionChanged+=delegate { RememberEffort(); };
            Dialog.Item<Button>("RouterLevels").Click+=LoadLevels;
            Dialog.Item<Button>("ModelReset").Click+=delegate {modelId.Text=Provider.For(edit.Mode).DefaultModel;};
            Dialog.Item<Button>("Accept").Click+=Save;
            Dialog.Item<Button>("KeyHelp").Click+=delegate {
                bool open=Dialog.Item<Border>("KeyGuidePanel").Visibility!=Visibility.Visible;
                ShowKeyGuide(open);
                if (open && Dialog.IsLoaded)
                    Dialog.Dispatcher.BeginInvoke(new Action(()=>Dialog.Item<StackPanel>("KeyPanel").BringIntoView()));
            };
            Dialog.Item<Button>("GuidePortal").Click+=delegate { OpenGuidePage(false); };
            Dialog.Item<Button>("GuideDocs").Click+=delegate { OpenGuidePage(true); };
            Dialog.Closed+=delegate {
                CancelCatalog();
                ClearNetworkCheck();
                foreach (var field in passwords.Values) field.Clear();
                if (Dialog.DialogResult!=true) GigaClient.ForgetAll();
            };
            Dialog.Item<Button>("Forget").Click+=delegate {
                string service=Provider.Name(edit.Mode);
                if (edit.Mode==Mode.GigaChat) GigaClient.ForgetAll();
                edit.CurrentSecret="";
                Password.Clear();
                Dialog.Item<RadioButton>("Local").IsChecked=true;
                Dialog.Item<TextBlock>("Hint").Text="Для удаления ключа "+service+" нажмите «Сохранить».";
            };
            var models=Dialog.Item<ComboBox>("GigaModel");
            foreach (GigaVariant choice in Enum.GetValues(typeof(GigaVariant)))
                models.Items.Add(new ComboBoxItem { Content=GigaClient.Label(choice),Tag=choice });
            models.SelectedIndex=(int)edit.GigaChoice;
            models.SelectionChanged+=delegate {
                var selected=models.SelectedItem as ComboBoxItem;
                if (selected==null) return;
                edit.GigaChoice=(GigaVariant)selected.Tag;
                ResetProbe();
                if (edit.Mode==Mode.GigaChat) RenderMode();
            };
            if (Provider.IsOpenAI(edit.Mode)) edit.LastOpenAI=edit.Mode;
            if (configure) edit.Mode=edit.LastOpenAI;
            var openMode=Dialog.Item<ComboBox>("OpenMode");
            openMode.SelectedIndex=(int)edit.CurrentPlan;
            openMode.SelectionChanged+=delegate {
                if (updating || openMode.SelectedIndex<0) return;
                edit.CurrentPlan=(Plan)openMode.SelectedIndex;
                RenderMode();
            };
            foreach (Mode val in Enum.GetValues(typeof(Mode)))
            {
                if (val==Mode.Fast || val==Mode.Web) continue;
                Mode selected = val;
                Dialog.Item<RadioButton>(selected.ToString()).Checked+=delegate {
                    edit.Mode=selected==Mode.Balance && Provider.IsOpenAI(edit.LastOpenAI)?edit.LastOpenAI:selected;
                    ResetProbe();
                    if (Provider.IsNew(selected))
                    {
                        string draft;
                        modelId.Text=drafts.TryGetValue(selected,out draft)?draft:edit.Service(selected).Model;
                    }
                    RenderMode();
                };
            }
            Dialog.Item<RadioButton>(Provider.IsOpenAI(edit.Mode)?"Balance":edit.Mode.ToString()).IsChecked=true;
            var keys=Dialog.Item<ComboBox>("KeyList");
            foreach (int code in Enumerable.Range(65,26).Concat(Enumerable.Range(48,10)).Concat(Enumerable.Range(112,11)).Concat(new[]{32}))
                keys.Items.Add(new ComboBoxItem { Content=(code==32?"Пробел":code>=112?"F"+(code-111):((char)code).ToString()),Tag=code });
            SetKeys(edit);
            Dialog.Item<Button>("Reset").Click+=delegate { SetKeys(new Options()); Error(""); };
        }

        private void RenderMode()
        {
            Error("");
            bool giga=edit.Mode==Mode.GigaChat;
            bool external=Provider.IsNew(edit.Mode);
            bool cloud=giga || external || Provider.IsOpenAI(edit.Mode);
            updating=true;
            Dialog.Item<ComboBox>("OpenMode").SelectedIndex=(int)edit.CurrentPlan;
            Dialog.Item<CheckBox>("OpenParallel").Visibility=Show(edit.Mode==Mode.Balance);
            Dialog.Item<CheckBox>("OpenParallel").IsChecked=edit.OpenParallel;
            Dialog.Item<TextBlock>("PlanHint").Text=cloud?Options.PlanHint(edit.CurrentPlan):"";
            Dialog.Item<TextBlock>("PlanHint").Visibility=Show(cloud);
            Dialog.Item<CheckBox>("TextOnly").IsChecked=external && edit.Service(edit.Mode).TextOnly;
            Dialog.Item<CheckBox>("TextOnly").Visibility=Show(external);
            var gemini=edit.Mode==Mode.Gemini?edit.Service(Mode.Gemini):null;
            Dialog.Item<CheckBox>("FormulaImages").Visibility=Show(gemini!=null && gemini.TextOnly);
            Dialog.Item<CheckBox>("FormulaImages").IsChecked=gemini!=null && gemini.FormulaImages;
            Dialog.Item<CheckBox>("GeminiWiki").Visibility=Show(gemini!=null && gemini.Balance);
            Dialog.Item<CheckBox>("GeminiWiki").IsChecked=gemini!=null && gemini.WikiFallback;
            updating=false;
            Dialog.Item<DockPanel>("OpenPanel").Visibility=Show(cloud);
            Dialog.Item<DockPanel>("GigaPanel").Visibility=Show(giga);
            Dialog.Item<DockPanel>("GigaNetwork").Visibility=Show(giga);
            Dialog.Item<Button>("ProbeHost").Visibility=Show(!giga);
            Dialog.Item<CheckBox>("GigaWiki").Visibility=Show(giga && edit.GigaBalance);
            if (!giga) ClearNetworkCheck();
            Dialog.Item<DockPanel>("ProviderPanel").Visibility=Show(external);
            if (edit.Mode!=Mode.OpenRouter) CancelCatalog();
            RenderEffort();
            Dialog.Item<StackPanel>("KeyPanel").Visibility=Show(cloud);
            foreach (var field in passwords.Values) field.Visibility=Show(cloud && field==Password);
            Dialog.Item<TextBlock>("KeyTitle").Text=giga ? "GigaChat · Authorization Key" : "Ключ "+Provider.Name(edit.Mode)+" API";
            string hint;
            switch (edit.Mode)
            {
                case Mode.Gemini: case Mode.Claude: case Mode.DeepSeek: case Mode.OpenRouter:
                    hint=Provider.Disclosure(edit.Mode,edit.Service(edit.Mode)); break;
                case Mode.GigaChat:
                    hint=GigaClient.UsesImage(edit.GigaChoice)
                        ? "Фокус загрузит снимок в GigaChat и запросит удаление после ответа."
                        : "GigaChat получит только текст, распознанный Windows. Рисунки и формулы могут потеряться.";
                    hint+=edit.GigaBalance ? " DuckDuckGo получит вопрос."+(edit.GigaWiki?" Википедия получит ключевые слова.":"") : " Без веб-поиска.";
                    if (edit.GigaDirect) hint+=" GigaChat увидит IP прямого подключения.";
                    break;
                case Mode.Balance: hint="Простые примеры решаются на устройстве. Другие снимки получит OpenAI. Поиск по необходимости. API может быть платным."; break;
                case Mode.Web: hint="Снимок рамки отправится в OpenAI. Модель проверит ответ в интернете и укажет источники. API может быть платным."; break;
                case Mode.Fast: hint="OpenAI ответит по снимку без веб-поиска. Обычно это быстрее. API может быть платным."; break;
                case Mode.Wiki: hint="В Википедию отправятся слова из распознанного вопроса. Вы увидите фрагмент статьи. Ключ не нужен."; break;
                default: hint="Без интернета. Windows распознает текст, а Фокус решит простой пример и подсветит ответ. Ключ не нужен."; break;
            }
            if (edit.Mode==Mode.Balance && edit.OpenParallel) hint="Снимок получит OpenAI, текст вопроса — DuckDuckGo.";
            Dialog.Item<TextBlock>("Hint").Text=hint;
            ShowKeyGuide(cloud && Dialog.Item<Border>("KeyGuidePanel").Visibility==Visibility.Visible);
            if (cloud) KeyNote();
        }

        private void ShowKeyGuide(bool open)
        {
            var guide=KeyGuide.For(edit.Mode);
            open=open && guide!=null;
            var button=Dialog.Item<Button>("KeyHelp");
            button.Content=open?"Скрыть инструкцию":"Как получить ключ?";
            button.ToolTip=open?"Свернуть инструкцию":"Показать инструкцию для выбранного сервиса";
            Dialog.Item<Border>("KeyGuidePanel").Visibility=Show(open);
            Dialog.Item<TextBlock>("GuideError").Visibility=Visibility.Collapsed;
            if (!open) return;
            Dialog.Item<TextBlock>("GuideTitle").Text="Получение ключа · "+Provider.Name(edit.Mode);
            Dialog.Item<TextBlock>("GuideFirst").Text=guide.First;
            Dialog.Item<TextBlock>("GuideSecond").Text=guide.Second;
            Dialog.Item<TextBlock>("GuideNote").Text=guide.Note;
            var portal=Dialog.Item<Button>("GuidePortal");
            portal.Content="Открыть "+guide.Portal;
            portal.ToolTip=guide.Keys.AbsoluteUri;
            Dialog.Item<Button>("GuideDocs").ToolTip=guide.Help.AbsoluteUri;
        }

        private void OpenGuidePage(bool documentation)
        {
            var guide=KeyGuide.For(edit.Mode);
            if (guide==null) return;
            var url=documentation ? guide.Help : guide.Keys;
            var error=Dialog.Item<TextBlock>("GuideError");
            error.Visibility=Visibility.Collapsed;
            try { Process.Start(new ProcessStartInfo(url.AbsoluteUri){ UseShellExecute=true }); }
            catch (Exception)
            {
                error.Text="Не удалось открыть браузер. Откройте страницу вручную — "+url.AbsoluteUri;
                error.Visibility=Visibility.Visible;
            }
        }

        private void ClearNetworkCheck()
        {
            if (checking!=null) checking.Cancel();
            checking=null;
            Dialog.Item<TextBlock>("NetworkResult").Visibility=Visibility.Collapsed;
            Dialog.Item<Button>("CheckNetwork").IsEnabled=true;
        }

        private async void CheckNetwork(object sender,RoutedEventArgs e)
        {
            if (checking!=null || edit.Mode!=Mode.GigaChat) return;
            var button=Dialog.Item<Button>("CheckNetwork");
            var result=Dialog.Item<TextBlock>("NetworkResult");
            var client=GigaClient.For(edit.GigaDirect);
            button.IsEnabled=false;
            result.Visibility=Visibility.Visible;
            result.Text="Проверяю связь с двумя серверами без ключа и снимка…";
            using (var operation=new CancellationTokenSource())
            {
                checking=operation;
                try
                {
                    string status=await Task.Run(()=>client.CheckConnection(operation.Token));
                    if (checking==operation) result.Text=status;
                }
                catch (Exception)
                {
                    if (checking==operation) result.Text="Не удалось проверить соединение с GigaChat.";
                }
                finally
                {
                    if (checking==operation) { checking=null; button.IsEnabled=true; }
                }
            }
        }

        private void SetKeys(Options value)
        {
            Dialog.Item<ToggleButton>("Ctrl").IsChecked=(value.Mods&2)!=0;
            Dialog.Item<ToggleButton>("Alt").IsChecked=(value.Mods&1)!=0;
            Dialog.Item<ToggleButton>("Shift").IsChecked=(value.Mods&4)!=0;
            var list=Dialog.Item<ComboBox>("KeyList");
            list.SelectedItem=list.Items.Cast<ComboBoxItem>().FirstOrDefault(k=>(int)k.Tag==value.VirtualKey);
        }
        private void KeyNote()
        {
            bool giga=edit.Mode==Mode.GigaChat;
            bool saved=!string.IsNullOrEmpty(edit.CurrentSecret);
            string variable=giga?"GIGACHAT_CREDENTIALS":Provider.IsNew(edit.Mode)?Provider.For(edit.Mode).Variable:"OPENAI_API_KEY";
            bool env=!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(variable));
            Dialog.Item<Button>("Forget").Visibility=saved ? Visibility.Visible : Visibility.Collapsed;
            Dialog.Item<TextBlock>("KeyInfo").Text= saved ? "Ключ сохранён. Чтобы заменить его, вставьте новый." :
                env ? "Найден "+variable+". Поле можно оставить пустым." :
                giga ? "Ключ для физлиц. Сохраняется в зашифрованном виде." : "Ключ шифруется для вашей учётной записи Windows.";
        }

        private string InputKey()
        {
            string key=Password.Password.Trim();
            return key.Length==0?"":Provider.ValidateKey(edit.Mode,key);
        }

        private string RequiredKey()
        {
            string key=InputKey();
            if (key.Length==0) key=edit.ActiveKey;
            return Provider.ValidateKey(edit.Mode,key);
        }

        private void Error(string text)
        {
            var error=Dialog.Item<TextBlock>("Error");
            error.Text=text; error.Visibility=text.Length>0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private ServiceSettings SelectedService()
        {
            if (!Provider.IsNew(edit.Mode)) return null;
            var service=edit.Service(edit.Mode).Copy();
            service.Model=Provider.For(edit.Mode).ModelId(Dialog.Item<TextBox>("ModelId").Text);
            return service;
        }

        private void Save(object sender,RoutedEventArgs e)
        {
            edit.Mods=(Dialog.Item<ToggleButton>("Alt").IsChecked==true?1:0) |
                (Dialog.Item<ToggleButton>("Ctrl").IsChecked==true?2:0) |
                (Dialog.Item<ToggleButton>("Shift").IsChecked==true?4:0);
            var combo=Dialog.Item<ComboBox>("KeyList").SelectedItem as ComboBoxItem;
            if (combo==null) { Error("Выберите клавишу в списке."); return; }
            edit.VirtualKey=(int)combo.Tag;
            if ((edit.Mods&3)==0 && (edit.VirtualKey<112 || edit.VirtualKey>122))
            { Error("Для буквы, цифры или пробела включите Ctrl или Alt."); return; }
            try
            {
                if (edit.Mode!=Mode.Local && edit.Mode!=Mode.Wiki)
                {
                    var service=SelectedService();
                    if (service!=null) edit.Service(edit.Mode).Model=service.Model;
                    var key=InputKey();
                    if (key.Length>0) edit.ActiveKey=key;
                    RequiredKey();
                }
                edit.CheckUpdates=Dialog.Item<CheckBox>("Updates").IsChecked==true;
                edit.Mark=Dialog.Item<CheckBox>("Mark").IsChecked==true;
                if (!commit(edit)) { Error("Сочетание уже занято. Выберите другое."); return; }
                if (edit.Mode!=Mode.GigaChat) GigaClient.ForgetAll();
                else GigaClient.For(!edit.GigaDirect).Forget();
                Dialog.DialogResult=true;
            }
            catch (Notice ex) { Error(ex.Message); }
            catch (Exception) { Error("Не удалось сохранить настройки. Проверьте доступ к папке LocalAppData."); }
        }
    }
}


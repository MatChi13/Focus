using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Focus
{
    internal sealed partial class Preferences
    {
        private bool bindingEffort;
        private CancellationTokenSource catalog;
        private string displayedModel;

        internal static string ManualPath()
        {
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"Guide.html");
            if (File.Exists(path)) return path;
            // Keep the manual available if the executable is copied on its own.
            var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FocusFrame","Help");
            Directory.CreateDirectory(folder);
            path=Path.Combine(folder,"Guide.html");
            using (var stream=typeof(Preferences).Assembly.GetManifestResourceStream("Guide.html"))
            using (var file=File.Create(path)) stream.CopyTo(file);
            return path;
        }

        private string CurrentModel()
        {
            if (Provider.IsOpenAI(edit.Mode)) return Reasoning.OpenAIModel;
            if (!Provider.IsNew(edit.Mode)) return "";
            try { return Provider.For(edit.Mode).ModelId(Dialog.Item<TextBox>("ModelId").Text); }
            catch (Notice) { return ""; }
        }

        private void RenderEffort()
        {
            var box=Dialog.Item<ComboBox>("Effort");
            var mode=edit.Mode;
            var model=displayedModel=CurrentModel();
            var profile=Provider.IsNew(mode)?edit.Service(mode):null;
            var levels=Reasoning.Levels(mode,model,profile);
            bool tokens=mode==Mode.Claude && Reasoning.ManualClaude(model);
            Dialog.Item<DockPanel>("RouterPanel").Visibility=Show(mode==Mode.OpenRouter);
            if (mode==Mode.OpenRouter && catalog==null)
            {
                Dialog.Item<TextBlock>("RouterStatus").Text=profile.RouterModel==model && profile.RouterLevels!=null
                    ? (levels.Length==0?"У этой модели нет выбора уровня.":"Уровни из каталога OpenRouter.")
                    : "Уточнить уровни в каталоге без ключа и снимка.";
            }
            Dialog.Item<StackPanel>("ReasoningPanel").Visibility=Show(levels.Length>0);
            var auto=Dialog.Item<CheckBox>("AutoDepth");
            auto.Visibility=Show(levels.Length>0);
            bindingEffort=true;
            auto.IsChecked=levels.Length>0 && edit.AutoDepth(model);
            Dialog.Item<DockPanel>("ManualDepth").Visibility=Show(auto.IsChecked!=true);
            try
            {
                box.Items.Clear();
                if (levels.Length==0) return;
                string selected=Reasoning.Selected(mode,model,profile,edit.OpenAIEffort);
                foreach (var level in new[]{""}.Concat(levels))
                {
                    var item=new ComboBoxItem {Tag=level,Content=Reasoning.Label(level,tokens)};
                    box.Items.Add(item);
                    if (level==selected) box.SelectedItem=item;
                }
                string param=tokens?"thinking.budget_tokens":mode==Mode.Claude?"output_config.effort":
                    Provider.IsOpenAI(mode)||mode==Mode.OpenRouter?"reasoning.effort":"reasoning_effort";
                box.ToolTip=param+" · "+model;
                Dialog.Item<TextBlock>("EffortHint").Text=auto.IsChecked==true ?
                    "Глубина рассуждения · "+(edit.CurrentPlan==Plan.Balance?"зависит от сложности вопроса":Reasoning.Label(Options.Depth(mode,edit.CurrentPlan,model,profile,null),tokens)) : param+" · Чем глубже рассуждение, тем больше времени и токенов может потребоваться.";
            }
            finally { bindingEffort=false; }
        }

        private void RememberEffort()
        {
            if (bindingEffort) return;
            var item=Dialog.Item<ComboBox>("Effort").SelectedItem as ComboBoxItem;
            if (item==null || displayedModel!=CurrentModel()) return;
            if (Provider.IsOpenAI(edit.Mode)) { edit.OpenAIEffort=(string)item.Tag; edit.OpenAuto=false; }
            else if (Provider.IsNew(edit.Mode))
            {
                var service=edit.Service(edit.Mode);
                service.Efforts[displayedModel]=(string)item.Tag;
                service.Automatic=false;
            }
        }

        private void CancelCatalog()
        {
            if (catalog!=null) { catalog.Cancel(); catalog=null; }
            Dialog.Item<Button>("RouterLevels").IsEnabled=true;
        }

        private async void LoadLevels(object sender,RoutedEventArgs args)
        {
            string model=CurrentModel();
            if (catalog!=null || edit.Mode!=Mode.OpenRouter) return;
            var status=Dialog.Item<TextBlock>("RouterStatus");
            if (model=="") { status.Text="Укажите идентификатор модели."; return; }
            using (var operation=new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                catalog=operation;
                Dialog.Item<Button>("RouterLevels").IsEnabled=false;
                status.Text="Загружаю каталог OpenRouter…";
                try
                {
                    var levels=await Reasoning.LoadRouterOptions(model,operation.Token);
                    if (catalog!=operation) return;
                    var profile=edit.Service(Mode.OpenRouter);
                    profile.RouterModel=model;
                    profile.RouterLevels=levels;
                    catalog=null;
                    Dialog.Item<Button>("RouterLevels").IsEnabled=true;
                    RenderEffort();
                }
                catch (Exception ex)
                {
                    if (catalog!=operation) return;
                    status.Text=ex is Notice?ex.Message:"Каталог недоступен. Повторите позже.";
                    CancelCatalog();
                }
            }
        }
    }
}

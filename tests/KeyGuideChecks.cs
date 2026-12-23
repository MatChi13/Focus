using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Focus
{
    internal static partial class Tests
    {
        static void TestKeyGuides()
        {
            var pages=new Dictionary<Mode,string> {
                {Mode.Balance,"https://platform.openai.com/api-keys"},
                {Mode.GigaChat,"https://developers.sber.ru/studio/"},
                {Mode.Gemini,"https://aistudio.google.com/apikey"},
                {Mode.Claude,"https://platform.claude.com/keys/api-keys"},
                {Mode.DeepSeek,"https://platform.deepseek.com/api_keys"},
                {Mode.OpenRouter,"https://openrouter.ai/settings/keys"}
            };
            var options=new Options { Mode=Mode.Balance, Key="test-only", GigaKey=fakeKey };
            foreach (var provider in Provider.All) options.Service(provider.Type).Secret="stored";
            bool saved=false;
            var dialog=new Preferences(null,options,false,o=>{saved=true;return false;}).Dialog;
            var toggle=dialog.Item<Button>("KeyHelp");
            var panel=dialog.Item<Border>("KeyGuidePanel");
            var field=dialog.Item<PasswordBox>("Secret");
            field.Password="draft-only";
            Verify(panel.Visibility==Visibility.Collapsed && (string)toggle.Content=="Как получить ключ?",
                "key help begins collapsed without growing settings");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var root=(FrameworkElement)dialog.Content;
            foreach (var item in pages)
            {
                dialog.Item<RadioButton>(item.Key.ToString()).IsChecked=true;
                var guide=KeyGuide.For(item.Key);
                Verify(panel.Visibility==Visibility.Visible && guide.Keys.AbsoluteUri==item.Value &&
                    guide.Help.Scheme=="https" && guide.Help.UserInfo=="" &&
                    (string)dialog.Item<Button>("GuidePortal").ToolTip==item.Value &&
                    (string)dialog.Item<Button>("GuideDocs").ToolTip==guide.Help.AbsoluteUri &&
                    dialog.Item<TextBlock>("GuideTitle").Text.Contains(Provider.Name(item.Key)) &&
                    dialog.Item<TextBlock>("GuideFirst").Text==guide.First &&
                    dialog.Item<TextBlock>("GuideSecond").Text==guide.Second &&
                    dialog.Item<TextBlock>("GuideNote").Text==guide.Note,
                    item.Key+" instructions and official pages follow service selection");
                root.Measure(new Size(492,680));
                root.Arrange(new Rect(0,0,492,680));
                root.UpdateLayout();
                var links=(StackPanel)dialog.Item<Button>("GuidePortal").Parent;
                var title=dialog.Item<TextBlock>("KeyTitle");
                var remove=dialog.Item<Button>("Forget");
                Verify(panel.ActualWidth>360 && links.Children.Cast<FrameworkElement>().Sum(c=>c.DesiredSize.Width)<=links.ActualWidth+1 &&
                    toggle.ActualWidth>105 && title.ActualWidth+toggle.DesiredSize.Width+remove.DesiredSize.Width<=
                    ((DockPanel)title.Parent).ActualWidth+1,item.Key+" saved key and both links fit with a vertical scrollbar");
            }
            dialog.Item<RadioButton>("Balance").IsChecked=true;
            dialog.Item<ComboBox>("OpenMode").SelectedIndex=1;
            dialog.Item<ComboBox>("OpenMode").SelectedIndex=2;
            Verify(KeyGuide.For(Mode.Fast)==KeyGuide.For(Mode.Balance) && KeyGuide.For(Mode.Web)==KeyGuide.For(Mode.Fast) &&
                panel.Visibility==Visibility.Visible && field.Password=="draft-only" && !saved,
                "OpenAI modes share key help and retain an unsaved key without committing it");
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Verify(panel.Visibility==Visibility.Collapsed && field.Password=="draft-only","closing the guide preserves the key");
            foreach (var mode in new[]{Mode.Wiki,Mode.Local})
            {
                dialog.Item<RadioButton>(mode.ToString()).IsChecked=true;
                Verify(KeyGuide.For(mode)==null && dialog.Item<StackPanel>("KeyPanel").Visibility==Visibility.Collapsed &&
                    dialog.Item<TextBlock>("Hint").Text.Contains("Ключ не нужен"),mode+" needs no key or portal");
            }
            dialog.Close();
        }
    }
}

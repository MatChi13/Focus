using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;

namespace Focus
{
    internal static partial class Tests
    {
        private static void TestNewSettings()
        {
            var o=new Options{Mode=Mode.Gemini};
            var p=o.Service(Mode.Gemini);
            p.Model="gemini-helium";
            o.ActiveKey="test-only";
            Options saved=null;
            var w=new Preferences(null,o,false,x=>{saved=x.Copy();return false;}).Dialog;
            var box=w.Item<ComboBox>("Effort");
            var model=w.Item<TextBox>("ModelId");
            var panel=w.Item<StackPanel>("ReasoningPanel");
            Func<string> value=()=> (string)((ComboBoxItem)box.SelectedItem).Tag;
            Action<string> select=level=>box.SelectedItem=box.Items.Cast<ComboBoxItem>().Single(i=>(string)i.Tag==level);
            var manual=w.Item<Button>("Manual");
            using (var stream=typeof(Preferences).Assembly.GetManifestResourceStream("Guide.html"))
            using (var reader=new StreamReader(stream))
            {
                string guide=reader.ReadToEnd();
                Verify((string)manual.Content=="Инструкция" && guide.Contains("gemini-helium") && guide.Contains("Глубина рассуждения")
                    && guide.Contains("Как проверить ответ") && !guide.Contains("Проверить на квизе") &&
                    guide==File.ReadAllText(Path.GetFullPath("Guide.html")),"local and bundled browser guide match");
            }
            Verify(panel.Visibility==Visibility.Visible && box.Items.Cast<ComboBoxItem>().Select(i=>(string)i.Tag)
                .SequenceEqual(new[]{"","minimal","low","medium","high","xhigh"}),"Helium exposes five efforts and model default");
            select("xhigh");
            model.Text="gemini-3.1-flash-lite";
            Verify(value()=="minimal" && box.Items.Count==5,"Flash-Lite defaults stay fast");
            select("low");
            model.Text="gemini-3.8-flash";
            Verify(value()=="" && box.Items.Count==4,"incompatible effort levels hidden");
            model.Text="unknown";
            Verify(panel.Visibility==Visibility.Collapsed,"unrecognized models do not send speculative parameters");
            model.Text="gemini-helium";
            Verify(value()=="xhigh" && p.Efforts.Count==0,"settings retain choices independently before save");
            w.Item<Button>("Accept").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var json=new JavaScriptSerializer();
            var restored=json.Deserialize<Options>(json.Serialize(saved)).Service(Mode.Gemini);
            Verify(restored.Efforts["gemini-helium"]=="xhigh" && restored.Efforts["gemini-3.1-flash-lite"]=="low",
                "per-model choices survive saving and reloading");
            w.Item<RadioButton>("Balance").IsChecked=true;
            Verify(value()=="none","OpenAI retains the original fast setting");
            select("high");
            w.Item<ComboBox>("OpenMode").SelectedIndex=2;
            Verify(value()=="high" && Search.Request(new byte[]{137},Mode.Fast,value()).Contains("\"effort\":\"high\""),
                "OpenAI effort carried across modes into Responses API");
            w.Item<RadioButton>("GigaChat").IsChecked=true;
            Verify(panel.Visibility==Visibility.Collapsed,"no unsupported effort sent to GigaChat");
            w.Item<RadioButton>("Local").IsChecked=true;
            Verify(panel.Visibility==Visibility.Collapsed,"no effort for local mode");
            w.Close();
            Func<Mode,string,string,string> body=(mode,id,effort)=>{
                var profile=new ServiceSettings{Model=id};
                profile.Efforts[id]=effort;
                var data=new Dictionary<string,object>{{"max_tokens",900}};
                Reasoning.Apply(data,mode,id,profile);
                return json.Serialize(data);
            };
            Verify(body(Mode.Gemini,"gemini-4-carbon","minimal")=="{\"max_tokens\":900}" &&
                !body(Mode.Gemini,"gemini-helium","").Contains("reasoning_effort"),"invalid or automatic choices omit effort");
            Verify(body(Mode.DeepSeek,"deepseek-flash","max").Contains("\"reasoning_effort\":\"max\"") &&
                body(Mode.DeepSeek,"deepseek-flash","max").Contains("enabled") &&
                body(Mode.DeepSeek,"deepseek-flash","none").Contains("disabled"),"DeepSeek toggle and effort");
            Verify(body(Mode.Claude,"claude-haiku-4-5","low").Contains("\"budget_tokens\":1024") &&
                body(Mode.Claude,"claude-sonnet-4-6","high").Contains("\"output_config\":{\"effort\":\"high\"}"),
                "manual and adaptive Claude configurations");
            Verify(Reasoning.RouterOptions("{\"data\":[{\"id\":\"vendor/model\",\"reasoning\":{\"supported_efforts\":[\"high\",\"low\",\"none\"],\"mandatory\":true}}]}","vendor/model")
                .SequenceEqual(new[]{"low","high"}) && body(Mode.OpenRouter,"google/gemini-helium","medium").Contains("\"reasoning\":{\"effort\":\"medium\""),
                "OpenRouter mandatory levels and Chat Completions format");
        }

        private static void TestExample()
        {
            var page=Overlay.ExamplePage();
            page.Measure(new Size(636,335));
            page.Arrange(new Rect(0,0,636,335));
            page.UpdateLayout();
            foreach (int scale in new[]{1,2})
            using (var image=Overlay.ExampleImage(page,new System.Drawing.Size(636*scale,335*scale)))
            {
                var fake=new ModelMock(Mode.Gemini,"Около 79 процентов");
                var profile=new ServiceSettings{Model="gemini-helium"};
                profile.Efforts[profile.Model]="medium";
                var answer=Task.Run(()=>Overlay.ProcessImage(image,Mode.Gemini,"test-Gemini",true,x=>{},CancellationToken.None,
                    profile:profile,providerClient:new ProviderClient(fake),example:true)).GetAwaiter().GetResult();
                Verify(fake.count==1 && fake.body.Contains("image_url") && fake.body.Contains("\"reasoning_effort\":\"medium\"") &&
                    answer.Engine=="Gemini","example image is sent to the configured model with selected effort");
                var lines=Task.Run(()=>Reader.Read(image,CancellationToken.None)).GetAwaiter().GetResult();
                var quiz=Quiz.Extract(lines);
                if (quiz==null || quiz.Options.Count!=4 || answer.Boxes.Count!=1)
                    Console.WriteLine("Example OCR "+string.Join(" | ",lines.Select(l=>l.Text)));
                Verify(quiz!=null && quiz.Options.Count==4 && answer.Boxes.Single()==quiz.Options[2].Box,"example highlights the model's answer");
                profile.TextOnly=true;
                var other=new ModelMock(Mode.Gemini,"Около 60 процентов");
                var reply=Task.Run(()=>Overlay.ProcessImage(image,Mode.Gemini,"test-Gemini",true,x=>{},CancellationToken.None,
                    profile:profile,providerClient:new ProviderClient(other),example:true)).GetAwaiter().GetResult();
                Verify(other.count==1 && !other.body.Contains("image_url") && other.body.Contains("процентов") &&
                    reply.Boxes.Single()==quiz.Options[0].Box,"text example uses OCR and follows the service instead of a fixed result");
            }
        }
    }
}

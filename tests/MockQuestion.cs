using System;
using System.Drawing;
using System.Text.RegularExpressions;

namespace Focus
{
    internal static class MockQuestion
    {
        // Small fixture reserved for offline protocol and OCR unit tests.
        internal static Bitmap Image()
        {
            var sample=new Bitmap(1000,480);
            using (var g=Graphics.FromImage(sample))
            using (var question=new Font("Segoe UI",32,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var option=new Font("Segoe UI",30,GraphicsUnit.Pixel))
            {
                g.Clear(Color.White);
                g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.DrawString("Какую планету называют Красной планетой?",question,Brushes.Black,42,40);
                g.DrawString("А. Венера",option,Brushes.Black,54,150);
                g.DrawString("Б. Марс",option,Brushes.Black,54,240);
                g.DrawString("В. Юпитер",option,Brushes.Black,54,330);
            }
            return sample;
        }

        internal static string Report(Answer answer,TimeSpan elapsed)
        {
            string headline=(answer.Headline??"").Trim();
            bool correct=Regex.IsMatch(headline,@"^(?:[БB2][).:\s—–-]+\s*)?Марс[.!]?$",RegexOptions.IgnoreCase);
            string time=Overlay.TimeLabel(elapsed)+(elapsed<=Overlay.Target?" · в пределах 4 с":" · дольше 4 с");
            return time+Environment.NewLine+(correct ? "Верно. Ответ модели совпал с эталоном «Марс»."
                : "Эталон «Марс». Ответ модели — "+headline);
        }
    }
}

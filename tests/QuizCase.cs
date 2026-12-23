using System.Drawing;

namespace Focus
{
    // Test images exercise the same OCR and answer highlighting as a captured window.
    internal sealed class QuizCase
    {
        internal readonly string Topic,Question;
        internal readonly string[] Choices;
        internal readonly int Expected;
        private const int FirstTop=269,Step=103;

        internal QuizCase(string topic,string question,int expected,params string[] choices)
        {
            Topic=topic; Question=question; Expected=expected; Choices=choices;
        }

        internal Bitmap Image()
        {
            var image=new Bitmap(1392,702);
            using (var g=Graphics.FromImage(image))
            using (var title=new Font("Segoe UI",34,FontStyle.Bold,GraphicsUnit.Pixel))
            using (var body=new Font("Segoe UI",30,GraphicsUnit.Pixel))
            using (var ink=new SolidBrush(Color.FromArgb(29,35,43)))
            using (var outline=new Pen(Color.FromArgb(208,215,221),2))
            {
                g.Clear(Color.White);
                g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawString(Question,title,ink,new RectangleF(38,28,1316,228));
                for (int i=0;i<Choices.Length;i++)
                {
                    int y=FirstTop+i*Step;
                    g.DrawRectangle(outline,38,y,1316,87);
                    g.DrawEllipse(outline,65,y+27,33,33);
                    g.DrawString(Choices[i],body,ink,124,y+22);
                }
            }
            return image;
        }

        internal bool RightRow(Answer answer)
        {
            if (answer.Boxes.Count!=1) return false;
            var box=answer.Boxes[0];
            int y=FirstTop+Step*Expected;
            return box.Width>0 && box.Height>0 && box.Right>124 && box.Top>=y-3 && box.Bottom<=y+90;
        }

        internal static readonly QuizCase[] Samples={
            new QuizCase("Экономическая прибыль",
                "Мастерская получила за месяц 620 тыс. руб. выручки. Явные расходы составили 395 тыс. руб. "+
                "Закрыв дело, владелец мог бы получать зарплату 140 тыс. руб. и сдавать помещение за 55 тыс. руб. в месяц. Какова экономическая прибыль за месяц?",
                1,
                "85 тыс. руб.","30 тыс. руб.","225 тыс. руб.","170 тыс. руб."),
            new QuizCase("Предельный продукт",
                "При пяти работниках выпуск равен 90 единицам, при шести — 114, при семи — 126. "+
                "Чему равен предельный продукт седьмого работника и как изменился средний продукт при его найме?",
                3,
                "18 единиц, средний продукт снизился","12 единиц, средний продукт вырос",
                "24 единицы, средний продукт вырос","12 единиц, средний продукт снизился"),
            new QuizCase("Условная вероятность",
                "Первый цех выпускает 60 % деталей, второй — остальные 40 %. Доля брака в первом цехе равна 5 %, во втором — 2 %. "+
                "Случайная деталь оказалась бракованной. С точностью до целого процента, какова вероятность, что её сделал первый цех?",
                0,
                "Около 79 процентов","Около 71 процента","Около 60 процентов","Около 21 процента")
        };
    }
}

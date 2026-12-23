using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using D=System.Drawing;

namespace Focus
{
    internal sealed partial class Overlay
    {
        private void CloseDemo()
        {
            if (demo!=null) { var old=demo; demo=null; old.Close(); }
        }

        internal static Grid ExamplePage()
        {
            var surface=new Grid { Background=Ink("#FAFBFE") };
            var quiz=new StackPanel { Width=575, Margin=new Thickness(22,16,22,16), VerticalAlignment=VerticalAlignment.Center };
            var prompt=new TextBlock { Text="Первый цех выпускает 60 % деталей, второй — 40 %. Доля брака в первом цехе — 5 %, во втором — 2 %. Какова вероятность, что случайно выбранную бракованную деталь изготовил первый цех?",
                FontSize=20, TextWrapping=TextWrapping.Wrap, FontWeight=FontWeights.SemiBold,
                Foreground=Ink("#1C2D44"), Margin=new Thickness(2,0,0,12) };
            quiz.Children.Add(prompt);
            foreach (string text in new[]{"Около 60 процентов","Около 71 процента","Около 79 процентов","Около 21 процента"})
            {
                var choice=new RadioButton { Margin=new Thickness(0,4,0,4), Background=Ink("#EAF0F6"),
                    Style=null, Padding=new Thickness(10,0,0,0), VerticalContentAlignment=VerticalAlignment.Center,
                    Foreground=Ink("#1C2D44"), Content=text, FontSize=18, FontWeight=FontWeights.Medium };
                quiz.Children.Add(new Border { Background=Ink("#EAF0F6"),Padding=new Thickness(14,3,14,3),
                    Margin=new Thickness(0,3,0,3), CornerRadius=new CornerRadius(8), Child=choice });
            }
            surface.Children.Add(new Viewbox { Stretch=Stretch.Uniform, Child=quiz });
            return surface;
        }

        // Only the rendered exercise is sent to the model, even if another window overlaps it.
        internal static D.Bitmap ExampleImage(FrameworkElement page,D.Size size)
        {
            page.UpdateLayout();
            var pixels=new RenderTargetBitmap(size.Width,size.Height,
                96*size.Width/page.ActualWidth,96*size.Height/page.ActualHeight,PixelFormats.Pbgra32);
            pixels.Render(page);
            var bmp=new D.Bitmap(size.Width,size.Height,D.Imaging.PixelFormat.Format32bppPArgb);
            var data=bmp.LockBits(new D.Rectangle(D.Point.Empty,size),D.Imaging.ImageLockMode.WriteOnly,bmp.PixelFormat);
            try { pixels.CopyPixels(Int32Rect.Empty,data.Scan0,data.Stride*size.Height,data.Stride); }
            finally { bmp.UnlockBits(data); }
            return bmp;
        }

        private void ToggleDemo()
        {
            Stop(); RemoveMarker();
            if (demo!=null) { CloseDemo(); Idle(); return; }
            if (prefs.Mode==Mode.Local || prefs.Mode==Mode.Wiki)
            {
                Configure(true);
                if (prefs.Mode==Mode.Local || prefs.Mode==Mode.Wiki) return;
            }
            var b=Desktop.Pixels(area);
            var surface=ExamplePage();
            demo=new Window { Title="Фокус · Пример", WindowStyle=WindowStyle.None, ResizeMode=ResizeMode.NoResize,
                Background=Brushes.White, ShowInTaskbar=false, Width=b.Width/Window.Scale(),Height=b.Height/Window.Scale(),
                Left=Window.Left,Top=Window.Top,Content=surface, Topmost=true };
            demo.SourceInitialized+=delegate {
                var h=demo.Handle();
                Desktop.SetWindowLongPtrW(h,-20,Desktop.GetWindowLongPtrW(h,-20)|0x08000000);
            };
            demo.Closed+=delegate {
                if (demo!=null) { demo=null; Stop(); RemoveMarker(); Idle(); }
            };
            demo.Show();
            Desktop.Place(demo,b);
            Window.Activate();
            Idle();
        }
    }
}

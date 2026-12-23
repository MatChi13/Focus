using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using D = System.Drawing;
using Forms = System.Windows.Forms;

namespace Focus
{
    internal sealed partial class Overlay
    {
        internal readonly Window Window=(Window)Desktop.View("Main");
        private Options prefs=Options.Load();
        private int activeKey;
        private bool modal, closed;
        private Window marker, demo;
        private Grid area;
        private readonly RowDefinition answerRow;
        private readonly double minimumAbovePanel;
        private const double MinPanelHeight=78;
        private TextBlock status, detail;
        private Button Button(string name) { return Window.Item<Button>(name); }
        private TextBlock Text(string name) { return Window.Item<TextBlock>(name); }
        private static Visibility Show(bool state) { return state ? Visibility.Visible : Visibility.Collapsed; }
        private static Brush Ink(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        internal Overlay()
        {
            using (var logo=typeof(Overlay).Assembly.GetManifestResourceStream("Focus.ico"))
            {
                var icon=new System.Windows.Media.Imaging.IconBitmapDecoder(logo,
                    System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                Window.Icon=Window.Item<Image>("BrandIcon").Source=icon.Frames.OrderByDescending(f=>f.PixelWidth).First();
            }
            Appearance.Set(Window,prefs.Light);
            Button("Quick").Click+=delegate { QuickMenu(); };
            Button("UpdateBadge").Click+=delegate { if (!Diagnostics.OpenRelease()) status.Text="Не удалось открыть GitHub"; };
            area=Window.Item<Grid>("Area");
            answerRow=(RowDefinition)Window.FindName("AnswerRow");
            minimumAbovePanel=Window.MinHeight-answerRow.Height.Value;
            status=Text("Status"); detail=Text("Detail");
            var bounds=Forms.Screen.PrimaryScreen.WorkingArea;
            double scale = SystemParameters.WorkArea.Width>0 ? bounds.Width/SystemParameters.WorkArea.Width : 1;
            Window.Width=Math.Min(Window.Width,SystemParameters.WorkArea.Width);
            Window.Height=Math.Min(Window.Height,SystemParameters.WorkArea.Height);
            Window.Left=(bounds.Left+bounds.Width/2)/scale-Window.Width/2;
            Window.Top=(bounds.Top+bounds.Height/2)/scale-Window.Height/2;
            Window.SourceInitialized+=delegate {
                HwndSource.FromHwnd(Window.Handle()).AddHook(Messages);
                Register(prefs,false);
                var saved=new D.Rectangle(prefs.X,prefs.Y,prefs.Width,prefs.Height);
                if (prefs.Width>0 && prefs.Height>0 && Forms.Screen.AllScreens.Any(s=>s.Bounds.Contains(new D.Rectangle(prefs.X+12,prefs.Y+10,230,44))) &&
                    Forms.SystemInformation.VirtualScreen.Contains(saved))
                {
                    SetPanelHeight(Math.Min(prefs.PanelHeight,saved.Height/Window.Scale()-minimumAbovePanel));
                    Desktop.Place(Window,saved);
                }
            };
            Window.Loaded+=delegate { Layout(); Idle(); CheckAtStart(); };
            // Only changes to the capture area invalidate a pending answer or marker.
            area.SizeChanged+=delegate { if (Window.IsLoaded) Moved(); };
            Window.SizeChanged+=delegate { if (Window.IsLoaded) { Remember(prefs); Layout(); } };
            Window.LocationChanged+=delegate { if (Window.IsLoaded) Moved(); };
            Window.StateChanged+=delegate { if (Window.WindowState==WindowState.Minimized) { Stop(); RemoveMarker(); if (demo!=null) demo.Hide(); } else Moved(); };
            Window.Closing+=delegate {
                closed=true; updateLife.Cancel(); updateLife.Dispose(); if (switcher!=null) switcher.IsOpen=false; Stop(); RemoveMarker(); CloseDemo();
                if (activeKey!=0) Desktop.UnregisterHotKey(Window.Handle(),activeKey);
                Remember(prefs);
                try { prefs.Save(); } catch { }
            };
            Window.Item<StackPanel>("Move").MouseLeftButtonDown+=(s,e)=>{
                if (e.ClickCount==2)
                {
                    var work=Forms.Screen.FromHandle(Window.Handle()).WorkingArea;
                    SetPanelHeight(Options.DefaultPanelHeight);
                    int w=Math.Min(work.Width,(int)(650*Window.Scale()));
                    int h=Math.Min(work.Height,(int)(508*Window.Scale()));
                    Desktop.Place(Window,new D.Rectangle(work.Left+(work.Width-w)/2,work.Top+(work.Height-h)/2,w,h));
                }
                else if (e.LeftButton==MouseButtonState.Pressed) Window.DragMove();
            };
            Button("Quit").Click+=delegate { Window.Close(); };
            Button("Minimize").Click+=delegate { Window.WindowState=WindowState.Minimized; };
            Button("Settings").Click+=delegate { Configure(false); };
            Button("Configure").Click+=delegate { Configure(true); };
            Button("Run").Click+=delegate { Run(); };
            Button("Sample").Click+=delegate { ToggleDemo(); };
            Button("Clear").Click+=delegate { Stop(); RemoveMarker(); Idle(); };
            Button("Copy").Click+=delegate {
                try { Clipboard.SetText(copyText); Button("Copy").Content="\uE73E"; }
                catch { status.Text="Буфер обмена занят"; }
            };
            Window.PreviewKeyDown+=(s,e)=>{
                if (e.Key==Key.Escape) { Stop(); RemoveMarker(); Idle(); e.Handled=true; }
            };
            BuildGrips();
            BindPanelGrip();
            Layout();
        }

        private void Remember(Options target)
        {
            if (Window.WindowState!=WindowState.Normal) return;
            var b=Desktop.BoundsOf(Window);
            target.X=b.X; target.Y=b.Y; target.Width=b.Width; target.Height=b.Height;
            target.PanelHeight=answerRow.Height.Value;
        }

        private void SetPanelHeight(double height)
        {
            height=Math.Max(MinPanelHeight,height);
            answerRow.Height=new GridLength(height);
            Window.MinHeight=minimumAbovePanel+height;
        }

        // Use physical pixels for both bounds so the capture rectangle stays
        // fixed, including on displays using fractional scaling.
        internal static int PanelPixels(int wanted,int available,double scale)
        {
            return Math.Max((int)Math.Ceiling(MinPanelHeight*scale),Math.Min(wanted,available));
        }

        private void ResizePanel(int wanted)
        {
            var b=Desktop.BoundsOf(Window);
            double scale=Window.Scale();
            int current=(int)Math.Round(answerRow.ActualHeight*scale);
            int fixedHeight=b.Height-current;
            var work=Forms.Screen.FromHandle(Window.Handle()).WorkingArea;
            int pixels=PanelPixels(wanted,work.Bottom-b.Y-fixedHeight,scale);
            if (pixels==current) return;
            SetPanelHeight(pixels/scale);
            b.Height=fixedHeight+pixels;
            Desktop.Place(Window,b);
        }

        private void BindPanelGrip()
        {
            var grip=Window.Item<Thumb>("AnswerGrip");
            int originY=0, originalHeight=0;
            grip.PreviewMouseLeftButtonDown+=(s,e)=>{
                if (e.ClickCount!=2) return;
                e.Handled=true;
                ResizePanel((int)Math.Round(Options.DefaultPanelHeight*Window.Scale()));
            };
            grip.DragStarted+=delegate {
                originY=Desktop.MouseMessagePosition().Y;
                originalHeight=(int)Math.Round(answerRow.ActualHeight*Window.Scale());
            };
            grip.DragDelta+=delegate { ResizePanel(originalHeight+Forms.Cursor.Position.Y-originY); };
            grip.DragCompleted+=(s,e)=>{
                ResizePanel(originalHeight+(e.Canceled ? 0 : Forms.Cursor.Position.Y-originY));
            };
            grip.KeyDown+=(s,e)=>{
                if (e.Key!=Key.Up && e.Key!=Key.Down) return;
                e.Handled=true;
                ResizePanel((int)Math.Round((answerRow.ActualHeight+(e.Key==Key.Up?-12:12))*Window.Scale()));
            };
        }

        private void Moved()
        {
            if (closed || Window.WindowState!=WindowState.Normal) return;
            if (running!=null) { Stop(); Idle(); }
            RemoveMarker();
            Remember(prefs);
            Window.Dispatcher.BeginInvoke(new Action(() => {
                if (closed || !Window.IsVisible || Window.WindowState!=WindowState.Normal) return;
                var b=Desktop.Pixels(area);
                Text("SizeText").Text=b.Width+" × "+b.Height;
                if (demo!=null) { if (!demo.IsVisible) demo.Show(); Desktop.Place(demo,b); }
            }),DispatcherPriority.Loaded);
        }

        private void Layout()
        {
            double w=Window.ActualWidth;
            Text("Hot").Text=prefs.Label;
            double space=w-(Button("UpdateBadge").Visibility==Visibility.Visible?32:0);
            Text("QuickName").Text=space>455?ServiceName(prefs.Mode):"";
            Window.Item<Border>("KeyBadge").Visibility=Show(space>590 && activeKey!=0);
            Text("Brand").Visibility=Show(space>422 && (space<=455 || space>510));
            Text("SizeText").Visibility=Show(space>725);
            if (Window.IsLoaded && Window.IsVisible && Window.WindowState==WindowState.Normal)
            {
                var b=Desktop.Pixels(area);
                Text("SizeText").Text=b.Width+" × "+b.Height;
            }
        }

        private bool Register(Options next, bool save)
        {
            bool change=activeKey==0 || next.Mods!=prefs.Mods || next.VirtualKey!=prefs.VirtualKey;
            int trial=activeKey==1 ? 2 : 1;
            if (change && !Desktop.RegisterHotKey(Window.Handle(),trial,(uint)(next.Mods|0x4000),(uint)next.VirtualKey)) return false;
            try { if (save) { Remember(next); next.Save(); } }
            catch { if (change) Desktop.UnregisterHotKey(Window.Handle(),trial); throw; }
            if (change)
            {
                if (activeKey!=0) Desktop.UnregisterHotKey(Window.Handle(),activeKey);
                activeKey=trial;
            }
            prefs=next;
            return true;
        }

        private IntPtr Messages(IntPtr h,int msg,IntPtr id,IntPtr arg,ref bool handled)
        {
            if (msg==0x0312 && id.ToInt32()==activeKey)
            {
                handled=true;
                if (!modal && !closed && Window.WindowState==WindowState.Normal)
                    Window.Dispatcher.BeginInvoke(new Action(Run));
            }
            return IntPtr.Zero;
        }

        private void Configure(bool configure,Options suggested=null)
        {
            Stop(); RemoveMarker();
            modal=true;
            try
            {
                var p=new Preferences(Window,suggested??prefs,configure,o=>Register(o,true));
                bool wasChecking=prefs.CheckUpdates;
                if (p.Dialog.ShowDialog()==true)
                {
                    Appearance.Set(Window,prefs.Light);
                    if (!prefs.CheckUpdates) Button("UpdateBadge").Visibility=Visibility.Collapsed;
                    else if (!wasChecking) CheckAtStart();
                    CloseDemo(); Layout();
                }
            }
            finally { modal=false; Idle(); }
        }

        private void BuildGrips()
        {
            Grid host=Window.Item<Grid>("Grips");
            for (int y=-1; y<=1; y++)
            for (int x=-1; x<=1; x++)
            {
                if (x==0 && y==0) continue;
                int dx=x,dy=y;
                bool corner=x*y!=0;
                var grip=new Grid {
                    HorizontalAlignment=x==0 ? HorizontalAlignment.Stretch : x<0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment=y==0 ? VerticalAlignment.Stretch : y<0 ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    Width=x==0 ? double.NaN : corner ? 16 : 7,
                    Height=y==0 ? double.NaN : 10,
                    Margin=new Thickness(x==0?16:0,y==0?10:0,x==0?16:0,y==0?10:0),
                    Background=Ink("#01000000"),
                    Cursor=corner ? (x==y ? Cursors.SizeNWSE : Cursors.SizeNESW) : x==0 ? Cursors.SizeNS : Cursors.SizeWE
                };
                var knob = new Border {
                    Width=corner?10:x==0?28:6, Height=corner?10:y==0?28:6,
                    Background=Ink("#9AF7E2"), BorderBrush=Ink("#153933"), BorderThickness=new Thickness(1),
                    CornerRadius=new CornerRadius(3),
                    HorizontalAlignment=x==0?HorizontalAlignment.Center:x<0?HorizontalAlignment.Left:HorizontalAlignment.Right,
                    VerticalAlignment=y==0?VerticalAlignment.Center:y<0?VerticalAlignment.Bottom:VerticalAlignment.Top,
                    IsHitTestVisible=false
                };
                grip.Children.Add(knob);
                D.Point origin=D.Point.Empty;
                D.Rectangle before=D.Rectangle.Empty;
                grip.PreviewMouseLeftButtonDown+=(s,e)=>{
                    origin=Desktop.MouseMessagePosition(); before=Desktop.BoundsOf(Window); grip.CaptureMouse(); e.Handled=true;
                };
                Action<D.Point> resize=p=>{
                    int w=Math.Max((int)Math.Ceiling(Window.MinWidth*Window.Scale()),before.Width+dx*(p.X-origin.X));
                    int h=Math.Max((int)Math.Ceiling(Window.MinHeight*Window.Scale()),before.Height+dy*(p.Y-origin.Y));
                    Desktop.Place(Window,new D.Rectangle(dx<0?before.Right-w:before.X,dy<0?before.Bottom-h:before.Y,w,h));
                };
                grip.MouseMove+=(s,e)=>{
                    if (grip.IsMouseCaptured && e.LeftButton==MouseButtonState.Pressed) resize(Forms.Cursor.Position);
                };
                grip.MouseLeftButtonUp+=delegate {
                    if (grip.IsMouseCaptured) { resize(Forms.Cursor.Position); grip.ReleaseMouseCapture(); }
                };
                host.Children.Add(grip);
            }
        }
    }
}

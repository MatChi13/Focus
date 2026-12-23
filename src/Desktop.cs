using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Reflection;
using System.Threading;
using Drawing = System.Drawing;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyTitle("Фокус")]
[assembly: AssemblyDescription("Поиск в выделенной области экрана")]
[assembly: AssemblyVersion("0.2.0.0")]

namespace Focus
{
    internal static class Desktop
    {
        [DllImport("user32.dll")] internal static extern bool RegisterHotKey(IntPtr hwnd,int id,uint mods,uint key);
        [DllImport("user32.dll")] internal static extern bool UnregisterHotKey(IntPtr hwnd,int id);
        [DllImport("user32.dll")] internal static extern long GetWindowLongPtrW(IntPtr hwnd,int index);
        [DllImport("user32.dll")] internal static extern long SetWindowLongPtrW(IntPtr hwnd,int index,long value);
        [DllImport("user32.dll")] internal static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int cx,int cy,int flags);
        [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
        [DllImport("user32.dll")] private static extern uint GetMessagePos();
        internal static Drawing.Point MouseMessagePosition()
        {
            uint pos=GetMessagePos();
            return new Drawing.Point(unchecked((short)pos), unchecked((short)(pos>>16)));
        }
        [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd,out Bounds rect);
        [StructLayout(LayoutKind.Sequential)] internal struct Bounds { public int Left,Top,Right,Bottom; }

        internal static object View(string name)
        {
            using (var file=Assembly.GetExecutingAssembly().GetManifestResourceStream(name+".xaml"))
                return XamlReader.Load(file);
        }

        internal static T Item<T>(this Window w,string name) where T:FrameworkElement { return (T)w.FindName(name); }
        internal static IntPtr Handle(this Window w) { return new WindowInteropHelper(w).Handle; }
        internal static double Scale(this Window w) { return PresentationSource.FromVisual(w).CompositionTarget.TransformToDevice.M11; }
        internal static Drawing.Rectangle BoundsOf(Window w)
        {
            Bounds b;
            GetWindowRect(w.Handle(),out b);
            return Drawing.Rectangle.FromLTRB(b.Left,b.Top,b.Right,b.Bottom);
        }

        internal static Drawing.Rectangle Pixels(FrameworkElement e)
        {
            var a = e.PointToScreen(new Point(0,0));
            var b = e.PointToScreen(new Point(e.ActualWidth,e.ActualHeight));
            return Drawing.Rectangle.FromLTRB((int)Math.Ceiling(a.X),(int)Math.Ceiling(a.Y),
                (int)Math.Floor(b.X),(int)Math.Floor(b.Y));
        }

        internal static void Place(Window w,Drawing.Rectangle b)
        {
            SetWindowPos(w.Handle(),IntPtr.Zero,b.X,b.Y,b.Width,b.Height,0x14);
        }

        internal static Drawing.Bitmap Capture(Drawing.Rectangle bounds)
        {
            if (bounds.Width<2 || bounds.Height<2 || !System.Windows.Forms.SystemInformation.VirtualScreen.Contains(bounds))
                throw new Notice("Переместите рамку целиком в видимую часть экрана.");
            var bmp = new Drawing.Bitmap(bounds.Width,bounds.Height,Drawing.Imaging.PixelFormat.Format32bppRgb);
            try
            {
                using (var g=Drawing.Graphics.FromImage(bmp))
                    g.CopyFromScreen(bounds.Location,Drawing.Point.Empty,bounds.Size,Drawing.CopyPixelOperation.SourceCopy);
                return bmp;
            }
            catch { bmp.Dispose(); throw; }
        }

        [STAThread]
        internal static void Main()
        {
            bool first;
            using (var mutex = new Mutex(true,@"Local\FocusFrame.7510",out first))
            {
                if (!first) { MessageBox.Show("Фокус уже открыт. Выберите его на панели задач.","Фокус"); return; }
                try
                {
                    System.Net.ServicePointManager.SecurityProtocol=System.Net.SecurityProtocolType.SystemDefault;
                    System.Net.ServicePointManager.Expect100Continue=false;
                    var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
                    app.Resources=(ResourceDictionary)View("Theme");
                    var main = new Overlay();
                    app.Run(main.Window);
                }
                catch (Exception e) { MessageBox.Show("Не удалось запустить Фокус.\n" + e.GetBaseException().Message, "Фокус"); }
            }
        }
    }

    internal sealed partial class Options
    {
        public int X,Y,Width,Height;
        public double PanelHeight=DefaultPanelHeight;
        internal const double DefaultPanelHeight=108;
        public bool Mark=true;
        public int Mods=3, VirtualKey=0x46;
        public Mode Mode=Mode.Local;
        public string Secret="";
        public string OpenAIEffort;
        public string GigaSecret="";
        public GigaVariant GigaChoice=GigaVariant.ProImage;
        public bool GigaBalance, GigaDirect, GigaWiki;
        public Dictionary<string,ServiceSettings> Services=new Dictionary<string,ServiceSettings>();
        private static string FileName { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FocusFrame","settings.json"); } }

        internal Options Copy()
        {
            var edit=(Options)MemberwiseClone();
            edit.Services=new Dictionary<string,ServiceSettings>();
            if (Services!=null)
                foreach (var item in Services)
                    if (item.Value!=null) edit.Services[item.Key]=item.Value.Copy();
            return edit;
        }

        internal ServiceSettings Service(Mode mode)
        {
            if (Services==null) Services=new Dictionary<string,ServiceSettings>();
            ServiceSettings profile;
            if (!Services.TryGetValue(mode.ToString(),out profile) || profile==null)
            {
                profile=new ServiceSettings {Model=Provider.For(mode).DefaultModel};
                Services[mode.ToString()]=profile;
            }
            return profile;
        }

        internal bool ParallelWeb
        {
            get { return Mode==Mode.Balance ? OpenParallel : Mode==Mode.GigaChat ? GigaBalance : Provider.IsNew(Mode) && Service(Mode).Balance; }
        }

        internal string CurrentSecret
        {
            get { return Mode==Mode.GigaChat ? GigaSecret : Provider.IsNew(Mode) ? Service(Mode).Secret : Secret; }
            set
            {
                if (Mode==Mode.GigaChat) GigaSecret=value;
                else if (Provider.IsNew(Mode)) Service(Mode).Secret=value;
                else Secret=value;
            }
        }

        internal static Options Load()
        {
            try
            {
                var o = new JavaScriptSerializer().Deserialize<Options>(File.ReadAllText(FileName));
                if (o!=null && !Enum.IsDefined(typeof(GigaVariant),o.GigaChoice)) o.GigaChoice=GigaVariant.ProImage;
                if (o!=null && Enum.IsDefined(typeof(Mode), o.Mode) && o.Mods>=0 && o.Mods<8 && o.VirtualKey>0 && o.VirtualKey<255)
                    return o;
            }
            catch { }
            return new Options();
        }

        internal void Save()
        {
            string name=FileName;
            Directory.CreateDirectory(Path.GetDirectoryName(name));
            string temp = name + ".tmp";
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(this),Encoding.UTF8);
            if (File.Exists(name)) File.Replace(temp,name,null);
            else File.Move(temp,name);
        }

        private static string ReadKey(string encrypted,string variable)
        {
            if (string.IsNullOrEmpty(encrypted)) return Environment.GetEnvironmentVariable(variable)??"";
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(encrypted),null,DataProtectionScope.CurrentUser));
            }
            catch (Exception) { throw new Notice("Не удалось прочитать ключ. Введите его заново в настройках."); }
        }

        private static string ProtectKey(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? "" :
                Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value.Trim()),null,DataProtectionScope.CurrentUser));
        }

        internal string Key
        {
            get { return ReadKey(Secret,"OPENAI_API_KEY"); }
            set { Secret=ProtectKey(value); }
        }

        internal string GigaKey
        {
            get { return ReadKey(GigaSecret,"GIGACHAT_CREDENTIALS"); }
            set { GigaSecret=ProtectKey(value); }
        }

        internal string ActiveKey
        {
            get
            {
                if (Mode==Mode.GigaChat) return GigaKey;
                if (Provider.IsNew(Mode)) return ReadKey(Service(Mode).Secret,Provider.For(Mode).Variable);
                if (Mode==Mode.Web || Mode==Mode.Fast || Mode==Mode.Balance) return Key;
                return "";
            }
            set { CurrentSecret=ProtectKey(value); }
        }

        internal string Label
        {
            get
            {
                var key = KeyInterop.KeyFromVirtualKey(VirtualKey);
                return ((Mods&2)!=0 ? "Ctrl+" : "") + ((Mods&1)!=0?"Alt+":"") + ((Mods&4)!=0?"Shift+":"") +
                    (key>=System.Windows.Input.Key.D0 && key<=System.Windows.Input.Key.D9 ? (VirtualKey-48).ToString() : key.ToString());
            }
        }
    }
}

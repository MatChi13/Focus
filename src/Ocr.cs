using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using Windows.Storage.Streams;
using Windows.Foundation;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Focus
{
    internal sealed class Line
    {
        internal string Text;
        internal Rectangle Box;
        internal List<Line> Words;
        public Line(string text, Rectangle box) { Text = text; Box = box; }
    }

    internal static class Reader
    {
        private static OcrEngine engine;
        private static readonly SemaphoreSlim gate = new SemaphoreSlim(1);
        internal static async Task<List<Line>> Read(Bitmap image, CancellationToken token)
        {
            var rows=MergeFragments(await Recognize(image,token,false));
            if (FormulaRows.NeedSecondPass(rows))
            {
                try { rows=await FormulaRows.Recover(image,rows,token); }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { token.ThrowIfCancellationRequested(); }
            }
            return rows;
        }

        // OCR returns blocks in column order. Rejoin adjacent fragments on one
        // baseline before locating the question mark or separating the choices.
        internal static List<Line> MergeFragments(List<Line> input)
        {
            var rows=new List<Line>();
            foreach (var next in input.OrderBy(l=>l.Box.Left).ThenBy(l=>l.Box.Top))
            {
                var b=next.Box;
                var prior=rows.LastOrDefault(l=>{
                    var a=l.Box;
                    int h=Math.Min(a.Height,b.Height);
                    return h>0 && !Regex.IsMatch(l.Text,@"^[ОоOo○◯●•☐]$") &&
                        b.Left>=a.Right-h/4 && (b.Left-a.Right<=h*5/2 ||
                            (b.Left-a.Right<=h*10 && next.Text.Contains("?") &&
                            Regex.IsMatch(l.Text,@"\b(предел|интеграл\w*|lim|integral)\b",RegexOptions.IgnoreCase))) &&
                        Math.Min(a.Bottom,b.Bottom)-Math.Max(a.Top,b.Top)>=h*0.60 &&
                        (Regex.IsMatch(l.Text,@"^[A-Za-zА-Яа-я][.):](?:\s|$)") ||
                        (Quiz.IsInstruction(l.Text) && Regex.IsMatch(next.Text,@"^[+\-−–—)∫/]")) ||
                        next.Text.Contains("?") || l.Text.Contains("=") ||
                        Regex.IsMatch(next.Text,@"^[\d∫+−=]"));
                });
                if (prior==null) { rows.Add(next); continue; }
                rows[rows.IndexOf(prior)]=new Line(prior.Text+" "+next.Text,Rectangle.Union(prior.Box,b)) {
                    Words=(prior.Words??new List<Line>{prior}).Concat(next.Words??new List<Line>{next}).ToList()
                };
            }
            return rows.OrderBy(l=>l.Box.Top).ThenBy(l=>l.Box.Left).ToList();
        }

        internal static async Task<List<Line>> Recognize(Bitmap image,CancellationToken token,bool contrast)
        {
            await gate.WaitAsync(token);
            try
            {
                if (engine == null)
                    engine = OcrEngine.TryCreateFromLanguage(new Language("ru-RU")) ??
                        OcrEngine.TryCreateFromUserProfileLanguages() ??
                        OcrEngine.TryCreateFromLanguage(new Language("en-US"));
                if (engine == null) throw new InvalidOperationException("Установите распознавание текста Windows для русского или английского языка.");
                double scale = Math.Min(contrast ? 1.1 : 1.5, Math.Min(1800, (int)OcrEngine.MaxImageDimension) /
                    (double)Math.Max(image.Width, image.Height));
                int w = Math.Max(1,(int)Math.Round(image.Width * scale));
                int h = Math.Max(1,(int)Math.Round(image.Height * scale));
                using (Bitmap copy = new Bitmap(w,h,PixelFormat.Format32bppArgb))
                using (SoftwareBitmap input = new SoftwareBitmap(BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Ignore))
                {
                    using (Graphics g = Graphics.FromImage(copy)) g.DrawImage(image,0,0,w,h);
                    var data = copy.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,copy.PixelFormat);
                    byte[] pixels = new byte[data.Stride * h];
                    try { Marshal.Copy(data.Scan0,pixels,0,pixels.Length); }
                    finally { copy.UnlockBits(data); }
                    if (contrast)
                        for (int i=0;i<pixels.Length;i+=4)
                            pixels[i]=pixels[i+1]=pixels[i+2]=(byte)(pixels[i+1]<192 ? 0 : 255);
                    using (var writer = new DataWriter())
                    {
                        writer.WriteBytes(pixels);
                        input.CopyFromBuffer(writer.DetachBuffer());
                    }
                    token.ThrowIfCancellationRequested();
                    var pending = new TaskCompletionSource<OcrResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var op = engine.RecognizeAsync(input);
                    op.Completed = (operation, status) => {
                        try { pending.TrySetResult(operation.GetResults()); }
                        catch (Exception e) { pending.TrySetException(e); }
                    };
                    var result = await pending.Task;
                    token.ThrowIfCancellationRequested();
                    List<Line> lines = new List<Line>();
                    foreach (var l in result.Lines)
                    {
                        var words = new List<Line>();
                        foreach (var word in l.Words)
                        {
                            var b = word.BoundingRect;
                            words.Add(new Line(word.Text, Rectangle.FromLTRB((int)(b.X/scale), (int)(b.Y/scale),
                                (int)Math.Ceiling((b.X + b.Width)/scale), (int)Math.Ceiling((b.Y + b.Height)/scale))));
                        }
                        if (words.Count > 0)
                            lines.Add(new Line(l.Text, words.Select(x => x.Box).Aggregate(Rectangle.Union)) { Words = words });
                    }
                    return lines;
                }
            }
            finally { gate.Release(); }
        }
    }
}

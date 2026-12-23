using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Focus
{
    // Windows OCR drops very short, isolated labels and sometimes splits a formula
    // into different columns. Locate ink on the original page, read the sparse
    // rows in one compact strip, then map only their text back to the original.
    internal static class FormulaRows
    {
        internal static bool NeedSecondPass(List<Line> lines)
        {
            if (!lines.Any(l=>l.Text.Contains("?")))
                return lines.Take(6).Any(l=>Quiz.IsInstruction(l.Text));
            return lines.Any(l=>l.Text.Contains("=") || Regex.IsMatch(l.Text,@"^(?:[А-Га-гA-Da-d]\.\s*.{0,16}|(?:[-—–]4?\s*)?[АБAВB][,.]\s*\d.+)$")) ||
                Quiz.Extract(lines)==null;
        }

        private static List<Rectangle> Bands(Bitmap image,int start)
        {
            int w=image.Width,h=image.Height;
            var boxes=new List<Rectangle>();
            var source=image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                var pixels=new byte[w*4];
                int top=-1,left=w,right=0,last=0;
                for (int y=start;y<=h+3;y++)
                {
                    int lo=w,hi=0,count=0;
                    if (y<h)
                    {
                        Marshal.Copy(IntPtr.Add(source.Scan0,source.Stride*y),pixels,0,pixels.Length);
                        for (int x=3;x<w-3;x++)
                        {
                            int p=4*x;
                            if (pixels[p+1]>=192 || Math.Abs(pixels[p+1]-pixels[p+2])>54) continue;
                            if (lo==w) lo=x;
                            hi=x; count++;
                        }
                    }
                    // A small final label such as Г. 1 can have only one or
                    // two dark pixels on its middle scan lines.
                    if (count>=1 && count<w*0.68)
                    {
                        if (top<0) top=y;
                        last=y;
                        left=Math.Min(left,lo); right=Math.Max(right,hi);
                    }
                    else if (top>=0 && y-last>3)
                    {
                        int height=last+1-top;
                        if (height>=9 && height<=86)
                            boxes.Add(Rectangle.FromLTRB(left,top,right+1,last+1));
                        top=-1; left=w; right=0;
                    }
                }
            }
            finally { image.UnlockBits(source); }
            return boxes;
        }

        internal static async Task<List<Line>> Recover(Bitmap image,List<Line> original,CancellationToken token)
        {
            var prompt=original.FirstOrDefault(l=>l.Text.Contains("?"));
            var anchor=prompt??original.FirstOrDefault(l=>Quiz.IsInstruction(l.Text));
            if (anchor==null) return original;
            var end=anchor.Box.Bottom;
            // A wrapped instruction can have a very short last line. Do not
            // mistake it for the first option and shift the whole alphabet.
            if (prompt==null)
            {
                foreach (var row in original.Where(l=>l.Box.Top>=end).OrderBy(l=>l.Box.Top))
                {
                    if (row.Box.Top-end>anchor.Box.Height || Matching.Unlabel(row.Text)!=row.Text) break;
                    end=row.Box.Bottom;
                }
            }
            if (end>image.Height*0.65 || image.Width>3600) return original;
            var all=Bands(image,end+2);
            bool multiple=original.Take(6).Any(l=>Quiz.MultiInstruction(l.Text));
            var boxes=all.Where(r=>r.Width<r.Height*(multiple?24:12) && (prompt!=null || r.Top-end>r.Height*0.7)).Take(12).ToList();
            bool formula=original.Any(l=>l.Box.Top<end && l.Text.Contains("="));
            var result=original.ToList();
            // If OCR stops at the last equality sign, the ink of the remaining
            // term still belongs to the same option. Do not cover a status badge
            // or another OCR block in the adjacent column.
            foreach (var line in original.Where(l=>l.Box.Top>end && l.Text.TrimEnd().EndsWith("=")))
            {
                var b=line.Box;
                var row=all.FirstOrDefault(r=>r.Contains(b.Left+b.Width/2,b.Top+b.Height/2));
                if (Math.Abs(row.Left-b.Left)>b.Height || row.Right<=b.Right || row.Right-b.Right>9*b.Height ||
                    original.Any(l=>l!=line && row.IntersectsWith(l.Box))) continue;
                result[result.IndexOf(line)]=new Line(line.Text,Rectangle.Union(b,row)) {Words=line.Words};
            }
            if (boxes.Count<2 && !formula) return result;
            if (boxes.Count>=2 && boxes.Count<=10 &&
                boxes.All(b=>Math.Abs(b.Left-boxes[0].Left)<=b.Height) &&
                (original.Any(l=>Regex.IsMatch(l.Text,@"^[А-Га-гA-Da-d][.)]\s|^(?:[-—–]4?\s*)?[АБAВB][,.]")) ||
                 Quiz.IsInstruction(anchor.Text) || Quiz.Extract(original)==null))
            {
                if (await ReadLabels(image,boxes,result,token))
                    return result.OrderBy(l=>l.Box.Top).ThenBy(l=>l.Box.Left).ToList();
            }
            if (prompt==null) return original;
            int strip=boxes.Count*64+25;
            using (var sheet=new Bitmap(Math.Max(550,formula?image.Width:0),strip+(formula?end+50:0)))
            {
                using(var g=Graphics.FromImage(sheet))
                using(var font=new Font("Segoe UI",30,GraphicsUnit.Pixel))
                {
                    g.Clear(Color.White);
                    for(int i=0;i<boxes.Count;i++)
                    {
                        var box=boxes[i];
                        int y=24+64*i,width=(int)Math.Round(box.Width*25.0/box.Height);
                        // Context is only for the OCR engine. Neither label is
                        // included in the recognized text or sent to the model.
                        g.DrawString("Option:",font,Brushes.Black,5,y-4);
                        g.DrawImage(image,new Rectangle(120,y+5,width,25),box,GraphicsUnit.Pixel);
                        g.DrawString("answer",font,Brushes.Black,130+width,y-4);
                    }
                    if (formula) g.DrawImage(image,new Rectangle(0,strip, image.Width,end),new Rectangle(0,0,image.Width,end),GraphicsUnit.Pixel);
                }
                var extra=await Reader.Recognize(sheet,token,true);
                for (int i=0;i<boxes.Count;i++)
                {
                    int y=41+64*i;
                    var parts=extra.Where(l=>Math.Abs(l.Box.Top+l.Box.Height/2-y)<25).OrderBy(l=>l.Box.Left);
                    var match=Regex.Match(string.Join(" ",parts.Select(l=>l.Text)),
                        @"^[OО0]ption\s*[:.]\s*(.{1,24}?)\s*answer$",RegexOptions.IgnoreCase);
                    if (!match.Success) continue;
                    string value=match.Groups[1].Value.Trim();
                    if (!Regex.IsMatch(value,@"^(?:[a-zA-Zа-яА-Я]\s*=\s*)?[+−-]?\d+(?:[.,]\d+)?\s*%?$")) continue;
                    var box=boxes[i];
                    var prior=result.Where(l=>box.IntersectsWith(l.Box)).ToArray();
                    if (prior.Any(l=>l.Text.Length>=value.Length ||
                        Regex.Replace(l.Text,@"\D","")!=Regex.Replace(value,@"\D",""))) continue;
                    foreach(var l in prior) result.Remove(l);
                    result.Add(new Line(value,box));
                }
                if (formula)
                {
                    foreach (var line in extra.Where(l=>l.Box.Top>=strip && l.Text.Contains("=")))
                    {
                        var b=line.Box;
                        b.Offset(0,-strip);
                        var previous=result.Where(l=>l.Box.IntersectsWith(b)).ToArray();
                        // Only restore a missing left-hand side, never change coefficients.
                        if (previous.Length!=1 || previous[0].Text.Contains("=") ||
                            !line.Text.EndsWith(previous[0].Text,StringComparison.Ordinal)) continue;
                        result.Remove(previous[0]);
                        result.Add(new Line(line.Text,b));
                    }
                }
            }
            return result.OrderBy(l=>l.Box.Top).ThenBy(l=>l.Box.Left).ToList();
        }

        // Stagger the rows so that Windows OCR cannot read the numbers as
        // separate columns. The padding words never enter the returned text.
        private static async Task<bool> ReadLabels(Bitmap image,List<Rectangle> boxes,List<Line> result,CancellationToken token)
        {
            using (var sheet=new Bitmap(1100,boxes.Count*70+40))
            using (var font=new Font("Segoe UI",30,GraphicsUnit.Pixel))
            {
                var recovered=new Line[boxes.Count];
                foreach (int height in new[]{25,27,21,23})
                {
                    using (var g=Graphics.FromImage(sheet))
                    {
                        g.Clear(Color.White);
                        for (int i=0;i<boxes.Count;i++)
                        {
                            int x=5+(i%3)*93,y=24+70*i;
                            var box=boxes[i];
                            int width=(int)Math.Round(box.Width*(double)height/box.Height);
                            g.DrawString("Ответ:",font,Brushes.Black,x,y-4);
                            g.DrawImage(image,new Rectangle(x+115,y+17-height/2,width,height),box,GraphicsUnit.Pixel);
                            g.DrawString("конец",font,Brushes.Black,x+125+width,y-4);
                        }
                    }
                    var extra=await Reader.Recognize(sheet,token,true);
                    if (RestoreChoices(image,boxes,extra,result,recovered)) return true;
                }
            }
            return false;
        }

        // A whole row may be lost at one size while the other rows are legible.
        // Reuse only independently labelled rows with unchanged coordinates.
        private static bool RestoreChoices(Bitmap image,List<Rectangle> boxes,List<Line> extra,List<Line> result,Line[] restored)
        {
            string[] alphabet={"АA","Б","ВB","Г","Д","Е","Ж","З","И","К"};
            const string number=@"[+\-−]?\d+(?:[.,/]\d+)?";
            for (int i=0;i<boxes.Count;i++)
            {
                if (restored[i]!=null) continue;
                var box=boxes[i];
                var parts=extra.Where(l=>Math.Abs(l.Box.Top+l.Box.Height/2-41-70*i)<25).OrderBy(l=>l.Box.Left);
                var m=Regex.Match(string.Join(" ",parts.Select(l=>l.Text)),
                    @"^ответ\s*[:.]\s*["+alphabet[i]+@"][.)]\s*(.{1,48}?)\s*кон[е€]ц$",RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string text=Quiz.Readable(m.Groups[1].Value.Trim()).Replace('—','−').Replace('–','−');
                text=Regex.Replace(text,@"^([−-])\s+(?=\d)","$1");
                text=Regex.Replace(text,@"\s*/\s*","/");
                if (Regex.IsMatch(text,@"^[ОоOo]{2}$")) text="∞";
                else text=Regex.Replace(text,@"\b[ОоOoЗз]\b",v=>"Зз".Contains(v.Value)?"3":"0");
                text=Regex.Replace(text,@"(?<=\d)\.(?=\d)",",");
                text=Regex.Replace(text,@"(?<=\d)[.,]\s+(?=\d)",", ");
                if (Regex.IsMatch(text,@"^[0-9бз](?:, [0-9бз]){2,}$",RegexOptions.IgnoreCase))
                    text=text.ToLowerInvariant().Replace('з','3').Replace('б','6');
                string interval=ReadInterval(image,box,text);
                if (interval!=null) text=interval;
                var prior=result.Where(l=>box.IntersectsWith(l.Box)).ToArray();
                if (prior.Length>1) return false;
                if (prior.Length==1 && Regex.IsMatch(text,@"^[а-яё ]{4,} − \d+(?:,\d+)?$",RegexOptions.IgnoreCase))
                {
                    string prefix=text.Split('−')[0].Trim();
                    string oldText=Matching.Unlabel(prior[0].Text);
                    if (oldText.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) &&
                        Regex.Replace(text,@"\D","").StartsWith(Regex.Replace(oldText,@"\D","")))
                    {
                        restored[i]=new Line(alphabet[i][0]+". "+text,box);
                        continue;
                    }
                }
                if (!Regex.IsMatch(text,@"^(?:∞|"+number+@"(?:%|\s*(?:А|м/с|км/ч|м|Вт|Дж|Ом|кг|Н|Гц)|\s*(?:млн|тыс|руб)\.?\s*[Р₽]?)?|\d+(?:, \d+){2,}|\d+(?:, \d+)* и \d+|"+
                    @"\d+\s*[АAБB]\s*и\s*\d+\s*[АAБB]|[АAБB]\s+(?:[-−→]\s*)?[АAБB][,.]\s*"+number+@"\s*млн|"+
                    number+@"\s*[<>≤≥]\s*[а-яa-z]\s*[<>≤≥]\s*"+number+@")$",RegexOptions.IgnoreCase))
                {
                    if (Regex.IsMatch(text,@"^(?:млн|тыс|руб)\.?\s*[Р₽]?$",RegexOptions.IgnoreCase)) continue;
                    if (prior.Length!=1 || !Regex.IsMatch(prior[0].Text,@"^["+alphabet[i]+@"][.)]\s+",RegexOptions.IgnoreCase))
                        continue;
                    restored[i]=prior[0];
                    continue;
                }
                if (prior.Length==1)
                {
                    var old=prior[0].Text;
                    var digits=Regex.Replace(Regex.Replace(old,@"^[-—–]4\s+(?=[АБAВB][,.])",""),@"\D","");
                    var fresh=Regex.Replace(text,@"\D","");
                    if (!fresh.Contains(digits) && !(text=="∞" && Matching.Unlabel(old)=="00" &&
                        ConnectedLoop(image,box))) continue;
                    if (Regex.IsMatch(old,@"^["+alphabet[i]+@"][.)]\s+",RegexOptions.IgnoreCase) &&
                        digits.Length==fresh.Length && text!="∞" && interval==null &&
                        !(text.Contains("/") && !text.Contains(" ") && Matching.Unlabel(old).Contains(" ")) &&
                        !(text.Contains(" и ") && Regex.IsMatch(old,@"^[А-Яа-яA-Za-z][.)]\s*\d+\s+\d+$")))
                    {
                        restored[i]=prior[0];
                        continue;
                    }
                }
                restored[i]=new Line(alphabet[i][0]+". "+text,box);
            }
            if (restored.Any(l=>l==null)) return false;
            result.RemoveAll(l=>boxes.Any(b=>b.IntersectsWith(l.Box)));
            result.AddRange(restored);
            return true;
        }

        // A sideways eight is one continuous glyph. Two zeros are separated.
        private static bool ConnectedLoop(Bitmap image,Rectangle box)
        {
            int width=0;
            for(int x=box.Right-1;x>=box.Left;x--)
            {
                bool ink=false;
                for(int y=box.Top;y<box.Bottom && !ink;y++) ink=image.GetPixel(x,y).G<192;
                if (ink) width++;
                else if (width>0) break;
            }
            return width>box.Height*0.9;
        }

        // OCR often drops the underline in ≤ or omits both signs entirely.
        // Only repair clearly separated, single-variable numeric bounds.
        private static string ReadInterval(Bitmap image,Rectangle box,string text)
        {
            var m=Regex.Match(text,@"^([−-]?\d+)\s*[<>≤≥']?\s*([a-zа-я])\s*[<>≤≥']?\s*([−-]?\d+)$",RegexOptions.IgnoreCase);
            if (!m.Success || m.Groups[2].Value=="и" || box.Height<12 || box.Height>55) return null;
            var ink=new bool[box.Width,box.Height];
            var spans=new List<Rectangle>();
            int start=-1;
            for(int x=0;x<=box.Width;x++)
            {
                bool dark=false;
                if(x<box.Width)
                    for(int y=0;y<box.Height;y++)
                        dark|=ink[x,y]=image.GetPixel(box.Left+x,box.Top+y).G<160;
                if(dark && start<0) start=x;
                if(!dark && start>=0)
                {
                    spans.Add(new Rectangle(start,0,x-start,box.Height));
                    start=-1;
                }
            }
            int first=2+m.Groups[1].Length;
            if(spans.Count!=first+3+m.Groups[3].Length) return null;
            string left=ReadSign(ink,spans[first]),right=ReadSign(ink,spans[first+2]);
            if(left==null || right==null) return null;
            return m.Groups[1].Value+" "+left+" "+m.Groups[2].Value+" "+right+" "+m.Groups[3].Value;
        }

        private static string ReadSign(bool[,] ink,Rectangle glyph)
        {
            var centers=new List<double>();
            bool gap=false,bar=false;
            if(glyph.Width<6 || glyph.Width>glyph.Height) return null;
            for(int y=0;y<glyph.Height;y++)
            {
                int sum=0,count=0;
                for(int x=0;x<glyph.Width;x++)
                    if(ink[glyph.Left+x,y]) { sum+=x; count++; }
                if(count==0) { if(centers.Count>0) gap=true; continue; }
                if(gap && count>=glyph.Width*0.8) { bar=true; continue; }
                if(gap || count>glyph.Width*0.65) return null;
                centers.Add((double)sum/count/(glyph.Width-1));
            }
            if(centers.Count<6) return null;
            double mid=centers[centers.Count/2];
            if(mid<0.35 && centers.First()>0.65 && centers.Last()>0.65) return bar?"≤":"<";
            if(mid>0.65 && centers.First()<0.35 && centers.Last()<0.35) return bar?"≥":">";
            return null;
        }
    }
}

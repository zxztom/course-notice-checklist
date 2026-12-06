using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Web.Script.Serialization;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

internal sealed class WeChatCapture
{
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int L,T,R,B; }
    delegate bool WindowProc(IntPtr handle, IntPtr state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowProc action, IntPtr state);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr handle, out uint id);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr handle, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr handle, out Rect rect);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr handle, IntPtr device, uint flags);

    sealed class Target { public IntPtr Handle; public string Group; public bool Dedicated { get { return Group != null; } } }
    sealed class Match { public int X,Y,H,PaneLeft; public string Group; }
    sealed class Item { public string source = "wechat"; public string group, body; }
    static OcrEngine ocr;
    static GroupTitles groups;
    static string singleGroup;
    static readonly List<string> matchedGroups = new List<string>();
    static readonly List<Item> items = new List<Item>();
    static bool debug;
    static IntPtr originalForeground;
    static List<string> diagnostics = new List<string>();
    static void Emit(string status, string detail) {
        var payload = new Dictionary<string,object> {
            {"status",status}, {"detail",detail}, {"group",singleGroup ?? ""},
            {"matchedGroups",matchedGroups}, {"lines",items.Select(item=>item.body).ToArray()}, {"items",items}
        };
        if(debug) {
            diagnostics.Add("foreground unchanged="+(GetForegroundWindow()==originalForeground));
            payload["diagnostics"] = diagnostics;
        }
        Console.WriteLine(new JavaScriptSerializer().Serialize(payload));
    }

    static List<Target> CandidateWindows() {
        var processes = new HashSet<int>();
        foreach(string name in new[]{"Weixin","WeChat"})
            foreach(var p in Process.GetProcessesByName(name)) using(p) processes.Add(p.Id);
        var result = new List<Target>();
        EnumWindows(delegate(IntPtr hwnd, IntPtr ignored) {
            uint pid; GetWindowThreadProcessId(hwnd,out pid);
            if(!processes.Contains((int)pid) || !IsWindowVisible(hwnd)) return true;
            var title = new StringBuilder(512); GetWindowText(hwnd,title,title.Capacity);
            string t = title.ToString();
            string dedicated = groups.Match(t);
            if(dedicated != null || t == "微信" || t == "WeChat" || t == "Weixin")
                result.Add(new Target {Handle=hwnd, Group=dedicated});
            return true;
        },IntPtr.Zero);
        return result.OrderByDescending(t=>t.Dedicated).ToList();
    }

    // PrintWindow sends a render request to this HWND. Never sample or copy the desktop.
    static Bitmap Capture(IntPtr hwnd, int width, int height) {
        var bitmap = new Bitmap(width,height,PixelFormat.Format32bppRgb);
        bool ok;
        using(var g=Graphics.FromImage(bitmap)) {
            g.Clear(Color.Black);
            IntPtr dc = g.GetHdc();
            try { ok=PrintWindow(hwnd,dc,3); }
            finally { g.ReleaseHdc(dc); }
        }
        if(!ok) { bitmap.Dispose(); return null; }
        return bitmap;
    }

    static int Zoom = 2;
    static OcrResult Read(Bitmap bitmap, Rectangle rect) {
        rect.Intersect(new Rectangle(0,0,bitmap.Width,bitmap.Height));
        int w=rect.Width*Zoom,h=rect.Height*Zoom;
        if(w<=0 || h<=0 || w>OcrEngine.MaxImageDimension || h>OcrEngine.MaxImageDimension)
            return null;
        using(var resized = new Bitmap(w,h,PixelFormat.Format32bppRgb)) {
            using(var g=Graphics.FromImage(resized)) {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                g.DrawImage(bitmap,new Rectangle(0,0,w,h),rect,GraphicsUnit.Pixel);
            }
            byte[] pixels=new byte[w*h*4];
            var data=resized.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
            try { Marshal.Copy(data.Scan0,pixels,0,pixels.Length); } finally { resized.UnlockBits(data); }
            using(var image=SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(),BitmapPixelFormat.Bgra8,
                      w,h,BitmapAlphaMode.Ignore))
                return ocr.RecognizeAsync(image).AsTask().GetAwaiter().GetResult();
        }
    }

    static int Gray(Color pixel) {return (pixel.R+pixel.G+pixel.B)/3;}

    // The Chinese OCR engine commonly labels both a short ASCII hyphen and the
    // full-width Han numeral 一 as 一. Recover the short glyph only when its
    // measured ink width clearly differs from neighboring Han characters.
    static string HeaderText(List<OcrWord> words,int start,int end) {
        var characters=words.GetRange(start,end-start);
        var han=characters.Where(w=>w.Text.Length==1 && w.Text!="一" &&
            w.Text[0]>='\u4e00' && w.Text[0]<='\u9fff').ToList();
        var hanWidths=han.Select(w=>w.BoundingRect.Width).OrderBy(v=>v).ToList();
        var hanCenters=han.Select(w=>w.BoundingRect.Y+w.BoundingRect.Height/2).OrderBy(v=>v).ToList();
        double normal=hanWidths.Count>=2 ? hanWidths[hanWidths.Count/2] : 0;
        double center=hanCenters.Count>=2 ? hanCenters[hanCenters.Count/2] : 0;
        var text=new StringBuilder();
        foreach(var part in characters){
            var box=part.BoundingRect;
            bool ambiguous=part.Text=="一" || part.Text=="．" || part.Text=="·" || part.Text==".";
            bool shortStroke=ambiguous && normal>0 && box.Width>=normal*0.2 &&
                box.Width<=normal*0.45 && box.Height<=normal*0.20 && box.Width>=2.5*box.Height &&
                Math.Abs(box.Y+box.Height/2-center)<=normal*0.20;
            text.Append(shortStroke?"-":part.Text);
        }
        return text.ToString();
    }

    // The main-window title starts just to the right of the chat/sidebar divider.
    // Confirm the vertical divider before accepting a title-like search term.
    static int FindPaneLeft(Bitmap header,int titleX,double dpi) {
        int from=Math.Max(2,(int)(titleX-24*dpi)),to=(int)(titleX-8*dpi);
        int y0=(int)(34*dpi),y1=Math.Min(header.Height-1,(int)(75*dpi));
        int best=0,column=-1;
        for(int x=from;x<=to && x<header.Width-2;x++){
            int hits=0, samples=0;
            for(int y=y0;y<=y1;y+=Math.Max(1,(int)dpi)){
                int l=Gray(header.GetPixel(x-2,y)),m=Gray(header.GetPixel(x,y)),r=Gray(header.GetPixel(x+2,y));
                bool edge=Math.Max(Math.Abs(m-l),Math.Abs(m-r))>=4;
                if(edge) hits++;
                samples++;
            }
            if(samples>0 && hits*4>=samples*3 && hits>best) {best=hits;column=x;}
        }
        return column;
    }

    // Each run must match the complete title, including an optional trailing member count.
    // The large horizontal gap separates the title from unrelated toolbar controls.
    static Match CheckHeader(Bitmap image, Target window, double dpi) {
        bool dedicated = window.Dedicated;
        int x=dedicated?0:(int)(148*dpi);
        int y=0, right=image.Width-(int)(dedicated?65*dpi:35*dpi);
        if(right<=x) return null;
        var rect=new Rectangle(x,y,Math.Min(right-x,(int)OcrEngine.MaxImageDimension/Zoom),
                               Math.Min(image.Height,(int)(79*dpi)));
        var data=Read(image,rect);
        if(data==null) return null;
        foreach(var line in data.Lines) {
            var words=line.Words.ToList();
            for(int start=0;start<words.Count;) {
                int end=start+1;
                while(end<words.Count) {
                    var a=words[end-1].BoundingRect; var b=words[end].BoundingRect;
                    if(b.X-a.Right > Math.Max(a.Height,b.Height)*1.25) break;
                    end++;
                }
                string candidate=HeaderText(words,start,end);
                string canonical=groups.Match(candidate);
                if(canonical!=null && (!dedicated || canonical==window.Group)) {
                    var first=words[start].BoundingRect;
                    int titleX=rect.X+(int)(first.X/Zoom);
                    int left=dedicated?0:FindPaneLeft(image,titleX,dpi);
                    if(left>=0) return new Match {X=titleX,Y=rect.Y+(int)(first.Y/Zoom),
                                      H=Math.Max(1,(int)(first.Height/Zoom)),PaneLeft=left,Group=canonical};
                }
                start=end;
            }
        }
        if(debug) diagnostics.Add("header OCR lines="+data.Lines.Count);
        return null;
    }

    static List<string> ReadBubbles(Bitmap image, double dpi, Match header) {
        int left=header.PaneLeft;
        int top=header.Y+header.H+(int)(21*dpi);
        if(left>=image.Width || top>=image.Height) return null;
        using(var pane=image.Clone(Rectangle.FromLTRB(left,top,image.Width,image.Height),PixelFormat.Format32bppRgb))
            return Bubbles.Read(pane,0,0,dpi,Read,diagnostics);
    }

    static void Collect(Target target, HashSet<string> seen, ref string issue) {
        if(IsHungAppWindow(target.Handle)) {issue="微信窗口没有响应。";return;}
        if(IsIconic(target.Handle)) {issue="微信窗口已最小化，无法验证群名。";return;}
        Rect bounds;
        if(!GetClientRect(target.Handle,out bounds)) return;
        int width=bounds.R-bounds.L,height=bounds.B-bounds.T;
        double scale=GetDpiForWindow(target.Handle)/96.0;
        if(scale<=0) scale=1;
        Zoom=scale>=1.65?1:2;
        if(width<(target.Dedicated?275:450)*scale || height<250*scale ||
           width>8192 || height>8192) return;
        if(debug) diagnostics.Add("window "+width+"x"+height+" dpi="+scale);
        Match initial;
        using(var header=Capture(target.Handle,width,Math.Min(height,(int)(81*scale)))) {
            initial=header==null?null:CheckHeader(header,target,scale);
            if(initial==null) {
                issue="窗口未显示可核对的指定群名，或微信未提供可读取的画面。";
                return;
            }
        }
        using(var frame=Capture(target.Handle,width,height)) {
            if(frame==null) return;
            // A window may switch chats between the header check and full-frame capture.
            var match=CheckHeader(frame,target,scale);
            if(match==null || match.Group!=initial.Group) return;
            if(debug) diagnostics.Add("matched header @"+match.X+","+match.Y+" h="+match.H);
            var bodies=ReadBubbles(frame,scale,match);
            if(bodies==null) {issue="群名已核对，但尚未识别消息区边界。";return;}
            if(!matchedGroups.Contains(match.Group)) matchedGroups.Add(match.Group);
            foreach(var body in bodies) {
                if(seen.Add(match.Group+"\0"+body)) items.Add(new Item{group=match.Group,body=body});
            }
        }
    }

    [STAThread] public static void Main(string[] args) {
        Console.OutputEncoding=new UTF8Encoding(false);
        debug=args.Contains("--diagnose");
        if(debug) originalForeground=GetForegroundWindow();
        try {
            var cli=args.Where(a=>a!="--diagnose").ToArray();
            if(cli.Length<2 || (cli[0]!="--groups" && cli[0]!="--group")) {
                Emit("unavailable","请传入 --groups 及完整群名。");return;
            }
            var names=new List<string>();
            if(cli[0]=="--group") {
                for(int i=0;i<cli.Length;i+=2){
                    if(cli[i]!="--group" || i+1>=cli.Length){Emit("unavailable","每个 --group 参数需跟一个完整群名。");return;}
                    names.Add(cli[i+1]);
                }
            } else names.AddRange(cli.Skip(1));
            if(names.Count==1)singleGroup=names[0];
            groups=new GroupTitles(names);
            try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch(EntryPointNotFoundException) {}
            ocr=OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"));
            if(ocr==null) { Emit("unavailable","Windows 简体中文 OCR 不可用。");return; }
            string issue="未找到已打开的指定群聊窗口。";
            var seen=new HashSet<string>(StringComparer.Ordinal);
            foreach(var target in CandidateWindows()) {
                try { Collect(target,seen,ref issue); }
                catch(Exception e) { issue="部分微信窗口读取未完成（"+e.GetType().Name+"）。"; }
            }
            if(matchedGroups.Count>0) Emit("ok","已核对 "+matchedGroups.Count+" 个群窗口，读到 "+items.Count+" 条完整可见文字气泡。");
            else Emit("unavailable",issue);
        } catch(Exception e) {
            Emit("unavailable","微信窗口读取未完成（"+e.GetType().Name+"）。");
            if(debug) Console.Error.WriteLine(e.GetType().Name+" "+e.Message);
        }
    }
}

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Windows.Media.Ocr;

internal static class Bubbles
{
    static int Grey(byte[] rgb,int i) { return (rgb[i]+rgb[i+1]+rgb[i+2])/3; }
    static int Median(int[] a) { Array.Sort(a); return a[a.Length/2]; }

    // The composer has a full-width top edge. Fail closed if the layout or theme
    // does not expose it; otherwise an unsent draft could resemble a message.
    static int ComposerTop(byte[] rgb,int w,int h,int left,int top,double dpi) {
        int from=left+(int)(18*dpi), to=w-(int)(24*dpi);
        if(to-from<100*dpi) return -1;
        int step=Math.Max(2,(int)Math.Round(2*dpi));
        int lowest=Math.Min(h-1-step,h-(int)(45*dpi)), earliest=top+(int)(55*dpi);
        for(int y=lowest;y>=earliest;y--) {
            int up=0,down=0,total=0,above=0,below=0,flat=0,baseGray=-1;
            for(int x=from;x<to;x+=7) {
                int i=(y*w+x)*4;
                int cur=Grey(rgb,i), prev=Grey(rgb,i-4*w*step),next=Grey(rgb,i+4*w*step);
                if(prev-cur>=3) up++;
                if(next-cur>=3) down++;
                if(cur-prev>=3) above++;
                if(cur-next>=3) below++;
                if(baseGray<0) baseGray=cur;
                if(Math.Abs(cur-baseGray)<=2) flat++;
                total++;
            }
            int limit=(int)(total*0.92);
            if(flat>=limit && ((up>=limit && down>=limit)||(above>=limit && below>=limit))) return y;
        }
        return -1;
    }

    internal static string JoinWords(IEnumerable<OcrWord> words) {
        var result=new StringBuilder();
        OcrWord previous=null;
        foreach(var word in words) {
            if(previous!=null && result.Length>0 && word.Text.Length>0) {
                char before=result[result.Length-1], after=word.Text[0];
                double gap=word.BoundingRect.X-previous.BoundingRect.Right;
                if(before<128 && after<128 && char.IsLetterOrDigit(before) && char.IsLetterOrDigit(after) &&
                    gap>Math.Min(previous.BoundingRect.Height,word.BoundingRect.Height)*0.27)
                    result.Append(' ');
            }
            result.Append(word.Text);
            previous=word;
        }
        return result.ToString().Trim();
    }

    static List<Rectangle> FindBubbles(byte[] rgb,int w,int left,int headerBottom,int bottom,double dpi) {
        int startX=Math.Max(0,left+(int)(32*dpi)),endX=w-(int)(30*dpi);
        int width=endX-startX, height=bottom-headerBottom;
        var rects=new List<Rectangle>();
        if(width<1 || height<1 || (long)width*height>16000000) return rects;
        var mask=new byte[width*height];
        var graySamples=new List<int>();
        for(int y=headerBottom+2;y<bottom-1;y+=Math.Max(1,(int)(5*dpi))) {
            graySamples.Add(Grey(rgb,(y*w+left+4)*4));
        }
        if(graySamples.Count==0) return rects;
        int background=Median(graySamples.ToArray());
        for(int y=0;y<height;y++) for(int x=0;x<width;x++) {
            int i=((y+headerBottom)*w+x+startX)*4;
            int b=rgb[i],g=rgb[i+1],r=rgb[i+2],avg=(r+g+b)/3;
            int diff=background>128 ? background-avg : avg-background;
            bool neutral=diff>=7 && diff<=70 && Math.Abs(r-g)<10 && Math.Abs(g-b)<10;
            bool green=g>104 && g-r>34 && g-b>44;
            mask[y*width+x]=(byte)(neutral?1:green?2:0);
        }
        int[] queue=new int[mask.Length];
        for(int seed=0;seed<mask.Length;seed++) {
            byte kind=mask[seed];
            if(kind==0) continue;
            mask[seed]=0;int head=0,tail=1;queue[0]=seed;
            int minX=seed%width,maxX=minX,minY=seed/width,maxY=minY;
            while(head<tail) {
                int p=queue[head++],x=p%width,y=p/width;
                minX=Math.Min(minX,x);maxX=Math.Max(maxX,x);minY=Math.Min(minY,y);maxY=Math.Max(maxY,y);
                if(x>0 && mask[p-1]==kind){mask[p-1]=0;queue[tail++]=p-1;}
                if(x+1<width && mask[p+1]==kind){mask[p+1]=0;queue[tail++]=p+1;}
                if(y>0 && mask[p-width]==kind){mask[p-width]=0;queue[tail++]=p-width;}
                if(y+1<height && mask[p+width]==kind){mask[p+width]=0;queue[tail++]=p+width;}
            }
            if(minY<2 || maxY>=height-2) continue;
            var rect=Rectangle.FromLTRB(startX+minX,headerBottom+minY,startX+maxX+1,headerBottom+maxY+1);
            int inset=kind==1?rect.Left-left:w-rect.Right;
            if(inset<44*dpi || inset>104*dpi || rect.Height<22*dpi || rect.Width<25*dpi ||
               tail<0.30*rect.Height*rect.Width) continue;
            rects.Add(rect);
        }
        return rects.OrderBy(r=>r.Top).ToList();
    }

    public static List<string> Read(Bitmap frame,int left,int top,double dpi,
        Func<Bitmap,Rectangle,OcrResult> recognize,List<string> diagnostics) {
        int w=frame.Width,h=frame.Height;
        if(left<0||left>w-100||top<0||top>=h-20) return null;
        var data=frame.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,PixelFormat.Format32bppRgb);
        var rgb=new byte[w*h*4];
        try {Marshal.Copy(data.Scan0,rgb,0,rgb.Length);} finally {frame.UnlockBits(data);}
        int bottom=ComposerTop(rgb,w,h,left,top,dpi);
        diagnostics.Add("composer y="+bottom);
        if(bottom<0) return null;
        var rects=FindBubbles(rgb,w,left,top,bottom,dpi);
        diagnostics.Add("complete bubble shapes="+rects.Count);
        var bodies=new List<string>();
        foreach(var rect in rects.Skip(Math.Max(0,rects.Count-16))) {
            var result=recognize(frame,rect);
            if(result==null) continue;
            var lines=result.Lines.Select(line=>JoinWords(line.Words)).Where(s=>s.Length>0);
            var body=String.Join("\n",lines);
            if(Regex.IsMatch(body,@"[\p{L}\p{N}]")) bodies.Add(body);
        }
        return bodies;
    }
}

using System;
using System.IO;
using System.Runtime.InteropServices;
using HyperTizen;

sealed class PpiFrame : IDisposable
{
    const int Size=960*540;
    [DllImport("libdisplay-capture-api.so.0",EntryPoint="_Z10ppicaptureP13RequestedDataPhS1_i",CallingConvention=CallingConvention.Cdecl)]
    static extern int Capture(IntPtr data,IntPtr y,IntPtr c,int length);
    readonly IntPtr data=Marshal.AllocHGlobal(512), y=Marshal.AllocHGlobal(Size*4), c=Marshal.AllocHGlobal(Size*4);
    readonly byte[] zero=new byte[512], luma=new byte[Size], chroma=new byte[Size];
    public int Mode;public int Width,Height,LastRc,RequestedWidth=960,RequestedHeight=540;
    public PpiFrame(){try{int mode;if(int.TryParse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-capture-mode.txt").Trim(),out mode)&&mode>=0&&mode<=4)Mode=mode;}catch{}try{var parts=File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-capture-size.txt").Trim().Split(' ');int w=int.Parse(parts[0]),h=int.Parse(parts[1]);if(w>=64&&w<=960&&h>=36&&h<=540&&w%2==0&&h%2==0){RequestedWidth=w;RequestedHeight=h;}}catch{}} public double LumaVariance,ChromaVariance;
    public byte[] ReadRgb()
    {
        Marshal.Copy(zero,0,data,512);
        Marshal.WriteInt32(data,0,RequestedWidth);Marshal.WriteInt32(data,4,RequestedHeight);Marshal.WriteInt32(data,28,Mode);Marshal.WriteInt32(data,36,2);Marshal.WriteInt32(data,40,6);
        LastRc=Capture(data,y,c,Size);
        if(LastRc!=0)throw new InvalidOperationException("ppicapture rc="+LastRc+"; source unavailable, restricted or unsupported");
        Width=Marshal.ReadInt32(data,0);Height=Marshal.ReadInt32(data,4);
        int ys=Marshal.ReadInt32(data,12),cs=Marshal.ReadInt32(data,16);
        IntPtr yp=Marshal.ReadIntPtr(data,20),cp=Marshal.ReadIntPtr(data,24);
        int count=Width*Height;
        if(Width<2||Width>960||Height<2||Height>1080||Width%2!=0||Height%2!=0||count>Size||ys<count||cs<count/2||yp==IntPtr.Zero||cp==IntPtr.Zero)
            throw new InvalidOperationException("Unsupported PPI geometry or buffer lengths: "+Width+"x"+Height+" Y="+ys+" C="+cs+" yp="+yp+" cp="+cp);
        Marshal.Copy(yp,luma,0,count);Marshal.Copy(cp,chroma,0,count/2);
        LumaVariance=Variance(luma,count);ChromaVariance=Variance(chroma,count/2);
        bool hasLuma=false,hasChroma=false;
        for(int i=0;i<count;i++)if(luma[i]!=0){hasLuma=true;break;}
        for(int i=0;i<count/2;i++)if(chroma[i]!=0){hasChroma=true;break;}
        if(!hasLuma||!hasChroma)throw new InvalidOperationException("Capture returned empty/zeroed planes; no usable image");
        var rgb=new byte[64*36*3];
        for(int row=0;row<36;row++)for(int col=0;col<64;col++)
        {
            int x0=col*Width/64,x1=(col+1)*Width/64,y0=row*Height/36,y1=(row+1)*Height/36;
            int sy=0,su=0,sv=0,n=0;
            for(int yy=y0;yy<y1;yy+=2)for(int x=x0;x<x1;x+=2)
            {
                int ci=(yy/2)*Width+(x&~1);sy+=luma[yy*Width+x];su+=chroma[ci];sv+=chroma[ci+1];n++;
            }
            Color color=VideoFrameMath.Rgb((byte)(sy/n),(byte)(su/n),(byte)(sv/n));int at=(row*64+col)*3;
            rgb[at]=(byte)color.R;rgb[at+1]=(byte)color.G;rgb[at+2]=(byte)color.B;
        }
        return rgb;
    }
    static double Variance(byte[] b,int count){long sum=0,sq=0;int n=0;for(int i=0;i<count;i+=17){sum+=b[i];sq+=b[i]*b[i];n++;}double mean=(double)sum/n;return (double)sq/n-mean*mean;}
    public void Dispose(){Marshal.FreeHGlobal(data);Marshal.FreeHGlobal(y);Marshal.FreeHGlobal(c);}
}

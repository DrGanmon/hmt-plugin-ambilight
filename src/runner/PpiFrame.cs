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
    public byte[] Nv12Y,Nv12Uv;public bool HdrEnabled;
    public int ReportedFormat;public int Format;public int Mode;public int Width,Height,LastRc,RequestedWidth=960,RequestedHeight=540;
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
        ReportedFormat=Marshal.ReadInt32(data,36);Format=0;int count=Width*Height;int chromaCount=Format==0?count/2:count;
        if(Width<2||Width>960||Height<2||Height>1080||Width%2!=0||Height%2!=0||count>Size||ys<count||(Format!=0&&Format!=1)||cs<chromaCount||yp==IntPtr.Zero||cp==IntPtr.Zero)
            throw new InvalidOperationException("Unsupported PPI geometry or buffer lengths: "+Width+"x"+Height+" Y="+ys+" C="+cs+" yp="+yp+" cp="+cp);
        Marshal.Copy(yp,luma,0,count);Marshal.Copy(cp,chroma,0,chromaCount);
        if(File.Exists("/home/owner/share/tmp/sdk_tools/ht-dump.request.json")){
            File.WriteAllBytes("/home/owner/share/tmp/sdk_tools/ht-native-y.bin",luma);File.WriteAllBytes("/home/owner/share/tmp/sdk_tools/ht-native-uv.bin",chroma);
            var header=new byte[512];Marshal.Copy(data,header,0,512);File.WriteAllBytes("/home/owner/share/tmp/sdk_tools/ht-native-header.bin",header);File.Delete("/home/owner/share/tmp/sdk_tools/ht-dump.request.json");
        }
        LumaVariance=Variance(luma,count);ChromaVariance=Variance(chroma,chromaCount);
        bool hasLuma=false,hasChroma=false;
        for(int i=0;i<count;i++)if(luma[i]!=0){hasLuma=true;break;}
        for(int i=0;i<chromaCount;i++)if(chroma[i]!=0){hasChroma=true;break;}
        if(!hasLuma||!hasChroma)throw new InvalidOperationException("Capture returned empty/zeroed planes; no usable image");
        if(HdrEnabled){var planes=YuvPlanes.Nv12(luma,chroma,Width,Height,Format);Nv12Y=planes[0];Nv12Uv=planes[1];}
        return YuvPlanes.Rgb(luma,chroma,Width,Height,Format);
    }
    static double Variance(byte[] b,int count){long sum=0,sq=0;int n=0;for(int i=0;i<count;i+=17){sum+=b[i];sq+=b[i]*b[i];n++;}double mean=(double)sum/n;return (double)sq/n-mean*mean;}
    public void Dispose(){Marshal.FreeHGlobal(data);Marshal.FreeHGlobal(y);Marshal.FreeHGlobal(c);}
}

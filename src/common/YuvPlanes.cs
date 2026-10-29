using System;
namespace HyperTizen {
static class YuvPlanes {
    public const int OutputWidth=256,OutputHeight=144;
    public static byte[][] Nv12(byte[] luma,byte[] chroma,int Width,int Height,int Format){
        // Midpoint sampling covers the whole returned image, without averaging
        // HDR highlights with large surrounding dark regions before tone mapping.
        var ny=new byte[OutputWidth*OutputHeight];var nuv=new byte[ny.Length/2];
        for(int row=0;row<OutputHeight;row++)for(int col=0;col<OutputWidth;col++){
            int sx=(2*col+1)*Width/(OutputWidth*2),sy=(2*row+1)*Height/(OutputHeight*2);
            ny[row*OutputWidth+col]=luma[sy*Width+sx];
        }
        for(int row=0;row<OutputHeight/2;row++)for(int col=0;col<OutputWidth/2;col++){
            int sx=((2*col+1)*Width/OutputWidth)&~1,sy=(2*row+1)*(Format==0?Height/2:Height)/OutputHeight;
            int at=sy*Width+sx;nuv[row*OutputWidth+col*2]=chroma[at];nuv[row*OutputWidth+col*2+1]=chroma[at+1];
        }
        return new[]{ny,nuv};
    }
    public static byte[] Rgb(byte[] luma,byte[] chroma,int Width,int Height,int Format){
        var rgb=new byte[64*36*3];
        for(int row=0;row<36;row++)for(int col=0;col<64;col++)
        {
            int x0=col*Width/64,x1=(col+1)*Width/64,y0=row*Height/36,y1=(row+1)*Height/36;
            int sy=0,su=0,sv=0,n=0;
            for(int yy=y0;yy<y1;yy+=2)for(int x=x0;x<x1;x+=2)
            {
                int ci=(Format==0?yy/2:yy)*Width+(x&~1);sy+=luma[yy*Width+x];su+=chroma[ci];sv+=chroma[ci+1];n++;
            }
            Color color=VideoFrameMath.Rgb((byte)(sy/n),(byte)(su/n),(byte)(sv/n));int at=(row*64+col)*3;
            rgb[at]=(byte)color.R;rgb[at+1]=(byte)color.G;rgb[at+2]=(byte)color.B;
        }
        return rgb;
    }
}
}

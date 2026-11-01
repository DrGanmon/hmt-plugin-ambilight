using System;
using System.IO;
using System.IO.Compression;
using System.Text;

static class Png
{
    static void U32(Stream s,uint v){s.WriteByte((byte)(v>>24));s.WriteByte((byte)(v>>16));s.WriteByte((byte)(v>>8));s.WriteByte((byte)v);}
    // Table-driven CRC and an uncompressed (stored) deflate stream: the 64x36 image is only ~7 KB, so compressing
    // it on the TV for every frame costs more CPU than the larger message costs on the local network.
    static readonly uint[] CrcTable=BuildCrcTable();
    static uint[] BuildCrcTable(){var t=new uint[256];for(uint n=0;n<256;n++){uint c=n;for(int i=0;i<8;i++)c=(c&1)!=0?(c>>1)^0xedb88320:c>>1;t[n]=c;}return t;}
    static uint Crc(byte[] b){uint c=0xffffffff;foreach(byte v in b)c=CrcTable[(c^v)&0xff]^(c>>8);return c^0xffffffff;}
    static void Chunk(Stream s,string name,byte[] data){byte[] tag=Encoding.ASCII.GetBytes(name),crc=new byte[tag.Length+data.Length];Buffer.BlockCopy(tag,0,crc,0,4);Buffer.BlockCopy(data,0,crc,4,data.Length);U32(s,(uint)data.Length);s.Write(tag,0,4);s.Write(data,0,data.Length);U32(s,Crc(crc));}
    public static byte[] Encode(byte[] rgb,int w,int h)
    {
        if(w<=0||h<=0||rgb.Length!=w*h*3)throw new ArgumentException("Invalid RGB buffer");
        byte[] scan=new byte[h*(w*3+1)];for(int row=0;row<h;row++)Buffer.BlockCopy(rgb,row*w*3,scan,row*(w*3+1)+1,w*3);
        using(var z=new MemoryStream())using(var png=new MemoryStream())
        {
            z.WriteByte(0x78);z.WriteByte(0x01);using(var deflate=new DeflateStream(z,CompressionLevel.NoCompression,true))deflate.Write(scan,0,scan.Length);
            uint a=1,b=0;for(int at=0;at<scan.Length;){int end=Math.Min(scan.Length,at+5552);for(;at<end;at++){a+=scan[at];b+=a;}a%=65521;b%=65521;}U32(z,(b<<16)|a);
            png.Write(new byte[]{137,80,78,71,13,10,26,10},0,8);
            using(var header=new MemoryStream()){U32(header,(uint)w);U32(header,(uint)h);header.Write(new byte[]{8,2,0,0,0},0,5);Chunk(png,"IHDR",header.ToArray());}
            Chunk(png,"IDAT",z.ToArray());Chunk(png,"IEND",new byte[0]);return png.ToArray();
        }
    }
}

using System;
using System.IO;
using System.Text;

// Small schema-specific FlatBuffers writer. Schema: HyperHDR hyperhdr_request.fbs.
// Forward uoffsets and vtables are verified against the live HyperHDR parser in tests.
static class FlatImage
{
    sealed class Builder
    {
        readonly MemoryStream stream=new MemoryStream();
        public Builder(){U32(0);}
        void Align(int n){while(stream.Position%n!=0)stream.WriteByte(0);}
        void U16(int n){stream.WriteByte((byte)n);stream.WriteByte((byte)(n>>8));}
        void U32(int n){for(int k=0;k<4;k++)stream.WriteByte((byte)(n>>(8*k)));}
        public int Table(params int[] fields){Align(2);int vt=(int)stream.Position;U16(4+fields.Length*2);U16(4+fields.Length*4);for(int i=0;i<fields.Length;i++)U16(4+4*i);Align(4);int table=(int)stream.Position;U32(table-vt);foreach(int f in fields)U32(f);return table;}
        public int Vector(byte[] data){Align(4);int p=(int)stream.Position;U32(data.Length);stream.Write(data,0,data.Length);return p;}
        public int String(string value){int p=Vector(Encoding.UTF8.GetBytes(value));stream.WriteByte(0);return p;}
        public void Offset(int table,int slot,int target){int field=table+4+slot*4;long saved=stream.Position;stream.Position=field;U32(target-field);stream.Position=saved;}
        public byte[] Finish(int root){long saved=stream.Position;stream.Position=0;U32(root);stream.Position=saved;return stream.ToArray();}
    }
    public static byte[] Register(int priority,string origin){var b=new Builder();int root=b.Table(4,0),register=b.Table(0,priority),name=b.String(origin);b.Offset(root,1,register);b.Offset(register,0,name);return b.Finish(root);}
    public static byte[] Nv12(byte[] y,byte[] uv,int w,int h)
    {
        if(w<2||h<2||w%2!=0||h%2!=0||y.Length!=w*h||uv.Length!=w*h/2)throw new ArgumentException("Invalid NV12 geometry");
        var b=new Builder();int root=b.Table(2,0),image=b.Table(2,0,1000),nv12=b.Table(0,0,w,h,w,w);b.Offset(root,1,image);b.Offset(image,1,nv12);b.Offset(nv12,0,b.Vector(y));b.Offset(nv12,1,b.Vector(uv));return b.Finish(root);
    }
    public static string ReplyError(byte[] data)
    {
        if(data.Length<8)throw new InvalidDataException("Short FlatBuffers reply");int root=BitConverter.ToInt32(data,0);if(root<4||root+4>data.Length)throw new InvalidDataException("Invalid FlatBuffers reply root");int vt=root-BitConverter.ToInt32(data,root);if(vt<0||vt+6>data.Length)throw new InvalidDataException("Invalid FlatBuffers reply vtable");int vtSize=BitConverter.ToUInt16(data,vt);if(vtSize<6)return null;int field=BitConverter.ToUInt16(data,vt+4);if(field==0)return null;int address=root+field;if(address+4>data.Length)throw new InvalidDataException("Invalid reply error field");int text=address+BitConverter.ToInt32(data,address);if(text<0||text+4>data.Length)throw new InvalidDataException("Invalid reply error offset");int size=BitConverter.ToInt32(data,text);if(size<0||text+4+size>data.Length)throw new InvalidDataException("Invalid reply error size");return Encoding.UTF8.GetString(data,text+4,size);
    }
}

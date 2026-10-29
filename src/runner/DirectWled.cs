using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Collections.Generic;
sealed class DirectWled:IDisposable
{
    public bool Enabled;public bool TestPattern;bool traceEnabled;public long Dropped;long seq;readonly Queue<object> trace=new Queue<object>();readonly UdpClient udp;readonly IPEndPoint endpoint;readonly int[][] pixels;readonly byte[] packet;
    public DirectWled()
    {
        string file="/home/owner/share/tmp/sdk_tools/ht-direct-wled.json";if(!File.Exists(file))return;
        using(var doc=JsonDocument.Parse(File.ReadAllText(file))){var root=doc.RootElement;if(!root.GetProperty("enabled").GetBoolean())return;
            var ip=IPAddress.Parse(root.GetProperty("host").GetString());var address=ip.GetAddressBytes();if(address.Length!=4||address[0]!=192||address[1]!=168)throw new ArgumentException("Expected private IPv4 WLED endpoint");
            int count=root.GetProperty("count").GetInt32();if(count<1||count>490)throw new ArgumentException("WLED count outside DRGB limit");
            packet=new byte[count*3+2];packet[0]=2;packet[1]=2;pixels=new int[count][];int n=0;
            foreach(var led in root.GetProperty("leds").EnumerateArray()){
                if(n>=count)break;int x0=Math.Max(0,Math.Min(63,(int)Math.Floor(led.GetProperty("hmin").GetDouble()*64))),x1=Math.Max(x0+1,Math.Min(64,(int)Math.Ceiling(led.GetProperty("hmax").GetDouble()*64)));
                int y0=Math.Max(0,Math.Min(35,(int)Math.Floor(led.GetProperty("vmin").GetDouble()*36))),y1=Math.Max(y0+1,Math.Min(36,(int)Math.Ceiling(led.GetProperty("vmax").GetDouble()*36)));
                var list=new List<int>();for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)list.Add((y*64+x)*3);pixels[n++]=list.ToArray();
            }
            endpoint=new IPEndPoint(ip,root.GetProperty("port").GetInt32());udp=new UdpClient(AddressFamily.InterNetwork);udp.Client.Blocking=false;Enabled=true;
        }
    }
    public void Send(byte[] rgb)
    {
        for(int i=0;i<pixels.Length;i++){var indices=pixels[i];if(indices==null||indices.Length==0)continue;int r=0,g=0,b=0;foreach(int p in indices){r+=rgb[p];g+=rgb[p+1];b+=rgb[p+2];}int at=2+i*3;packet[at]=(byte)(r/indices.Length);packet[at+1]=(byte)(g/indices.Length);packet[at+2]=(byte)(b/indices.Length);}
        if(seq%50==0){TestPattern=File.Exists("/home/owner/share/tmp/sdk_tools/ht-test-pattern");traceEnabled=File.Exists("/home/owner/share/tmp/sdk_tools/ht-trace-enabled");}
        if(TestPattern){double phase=(Timing.Now%8000)/8000.0;double wave=(1-Math.Cos(phase*2*Math.PI))*.5;for(int k=2;k<packet.Length;k+=3){packet[k]=(byte)Math.Round(80*(1-wave));packet[k+1]=8;packet[k+2]=(byte)Math.Round(80*wave);}}
        try{udp.Send(packet,packet.Length,endpoint);seq++;if(traceEnabled){uint hash=2166136261;for(int k=2;k<packet.Length;k++)hash=unchecked((hash^packet[k])*16777619);trace.Enqueue(new{seq=seq,h=hash,t=DateTime.UtcNow.Ticks});while(trace.Count>512)trace.Dequeue();if(seq%50==0)File.WriteAllText("/tmp/ht-udp-trace.json",JsonSerializer.Serialize(trace.ToArray()));}}catch(SocketException){Dropped++;}
    }
    public void Dispose(){udp?.Dispose();}
}

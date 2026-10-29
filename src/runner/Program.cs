using System;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    const string StatusPath="/tmp/hypertizen-capture-status.json",StopPath="/tmp/hypertizen-capture.stop";
    [DllImport("libc.so.6")]static extern uint geteuid();
    [DllImport("libc.so.6")]static extern int getpid();
    [DllImport("libc.so.6",SetLastError=true)]static extern int getpeername(int fd,byte[] address,ref uint length);
    [DllImport("libc.so.6",SetLastError=true)]static extern int setsockopt(int fd,int level,int option,ref int value,uint length);
    [DllImport("libc.so.6",SetLastError=true)]static extern int getsockopt(int fd,int level,int option,byte[] value,ref uint length);
    static object TcpInfo(){var b=new byte[160];uint len=160;if(networkFd<0||getsockopt(networkFd,6,11,b,ref len)!=0)return null;foreach(int offset in new[]{0,12}){if(len<104+offset)continue;uint rto=BitConverter.ToUInt32(b,8+offset),mss=BitConverter.ToUInt32(b,16+offset),mtu=BitConverter.ToUInt32(b,60+offset);if(rto<10000||rto>60000000||mss<256||mss>9000||mtu<256||mtu>9000)continue;return new{layoutOffset=offset,rttMs=BitConverter.ToUInt32(b,68+offset)/1000.0,rttVarianceMs=BitConverter.ToUInt32(b,72+offset)/1000.0,unacked=BitConverter.ToUInt32(b,24+offset),lost=BitConverter.ToUInt32(b,32+offset),retrans=BitConverter.ToUInt32(b,36+offset),totalRetrans=BitConverter.ToUInt32(b,100+offset),retransmitTimeoutMs=rto/1000.0};}return new{unsupportedLayout=true,bytes=BitConverter.ToString(b,0,(int)Math.Min(len,128))};}
    [DllImport("libc.so.6",SetLastError=true)]static extern int ioctl(int fd,uint request,out int value);
    static int networkFd=-1;static bool tcpQuickAck;
    static int NetworkBacklog(){int n;return networkFd>=0&&ioctl(networkFd,0x5411,out n)==0?n:0;}
    static void QuickAck(){if(networkFd>=0){int on=1;tcpQuickAck=setsockopt(networkFd,6,12,ref on,4)==0;}}
    static bool tcpNoDelay;static double ackMs;static long lastAckTicks;
    static readonly System.Collections.Concurrent.ConcurrentDictionary<long,long> pending=new System.Collections.Concurrent.ConcurrentDictionary<long,long>();
    static void LowLatencySocket(int port){tcpNoDelay=false;foreach(var path in Directory.GetFiles("/proc/self/fd")){int fd;if(!int.TryParse(Path.GetFileName(path),out fd))continue;var address=new byte[128];uint length=128;if(getpeername(fd,address,ref length)==0&&(address[0]==2||address[0]==10)&&((address[2]<<8)|address[3])==port){int on=1;networkFd=fd;tcpNoDelay=setsockopt(fd,6,1,ref on,4)==0;QuickAck();}}}
    static long sent,accepted,changedFrames;static byte[] previousPng;static double captureMs,encodeMs,smoothingMs=25;static int reconnects;static string lastResponse="",error="",transportError="";static bool running,connected,connectionDown;
    static string transport="hyperhdr-websocket";static long udpDropped;
    static readonly Timing captureIntervals=new Timing(),captureDurations=new Timing(),outputIntervals=new Timing(),udpDurations=new Timing(),sourceAges=new Timing();
    static long captureErrors;static double lastCaptureMono;
    static readonly CaptureRecorder recorder=new CaptureRecorder();
    static double captureFramePeriod;
    static PpiFrame capture;
    static byte[] targetRgb;static bool stopCapture;static long lastCaptureTicks;
    static void CaptureLoop()
    {
        while(!stopCapture&&!File.Exists(StopPath))
        {
            double captureStarted=Timing.Now;
            try{
                var clock=System.Diagnostics.Stopwatch.StartNew();var rgb=capture.ReadRgb();captureMs=clock.Elapsed.TotalMilliseconds;captureDurations.Add(captureMs);captureIntervals.Mark();lastCaptureMono=Timing.Now;
                recorder.Add(rgb);Interlocked.Exchange(ref targetRgb,rgb);Interlocked.Exchange(ref lastCaptureTicks,DateTime.UtcNow.Ticks);error="";
                Thread.Sleep(Math.Max(1,(int)Math.Ceiling(captureFramePeriod-(Timing.Now-captureStarted))));
            }catch(Exception e){Interlocked.Increment(ref captureErrors);error=e.Message;Status();Thread.Sleep(100);}
        }
    }
    static readonly object statusGate=new object();
    static void Status(){lock(statusGate){try{File.WriteAllText(StatusPath+".new",JsonSerializer.Serialize(new{pid=getpid(),uid=geteuid(),running,connected,sent,accepted,changedFrames,captureMs,encodeMs,smoothingMs,transport,udpDropped,captureErrors,captureFramePeriodMs=captureFramePeriod,timing=new{captureIntervals=captureIntervals.Snapshot(),captureDurations=captureDurations.Snapshot(),outputIntervals=outputIntervals.Snapshot(),udpDurations=udpDurations.Snapshot(),sourceAges=sourceAges.Snapshot(),gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)},tcpNoDelay,tcpQuickAck,networkBacklogBytes=NetworkBacklog(),tcpInfo=TcpInfo(),ackMs,pendingFrames=pending.Count,lastCaptureUtc=new DateTime(Interlocked.Read(ref lastCaptureTicks),DateTimeKind.Utc),reconnects,captureMode=capture==null?0:capture.Mode,requestedWidth=capture==null?0:capture.RequestedWidth,requestedHeight=capture==null?0:capture.RequestedHeight,width=capture==null?0:capture.Width,height=capture==null?0:capture.Height,lumaVariance=capture==null?0:capture.LumaVariance,chromaVariance=capture==null?0:capture.ChromaVariance,lastResponse,error,transportError,utc=DateTime.UtcNow}));File.Move(StatusPath+".new",StatusPath,true);}catch{}}}
    static async Task Receive(ClientWebSocket socket,CancellationToken token)
    {
        var buffer=new byte[65536];try{
            while(socket.State==WebSocketState.Open&&!token.IsCancellationRequested){
                var r=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);QuickAck();
                if(r.MessageType==WebSocketMessageType.Close){transportError="HyperHDR close: "+r.CloseStatus+" "+r.CloseStatusDescription;break;}
                string response=Encoding.UTF8.GetString(buffer,0,r.Count);lastResponse=response.Length>512?response.Substring(0,512):response;
                if(response.Contains("\"success\":true")||response.Contains("\"success\": true")){Interlocked.Increment(ref accepted);Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);
                    try{using(var doc=JsonDocument.Parse(response)){long id,ticks;if(doc.RootElement.TryGetProperty("tan",out var tan)&&tan.TryGetInt64(out id)&&pending.TryRemove(id,out ticks))ackMs=(DateTime.UtcNow.Ticks-ticks)/(double)TimeSpan.TicksPerMillisecond;}}catch{}}
                if(response.Contains("\"error\""))error=lastResponse;
            }
        }catch(Exception e){if(!token.IsCancellationRequested)transportError=e.ToString();}
        finally{connectionDown=true;connected=false;}
    }
    static async Task<int> Main(string[] args)
    {
        ThreadPool.SetMinThreads(8,8);try{double fps;if(double.TryParse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-capture-fps.txt").Trim(),out fps)&&fps>=5&&fps<=60)captureFramePeriod=1000/fps;}catch{}
        if(args.Length>0&&args[0]=="png-test"){var data=new byte[12];for(int i=0;i<4;i++)data[i*3]=255;File.WriteAllBytes(args[1],Png.Encode(data,2,2));return 0;}
        Console.WriteLine("HyperTizenRunner PID="+getpid()+" UID="+geteuid()+" LABEL="+File.ReadAllText("/proc/self/attr/current").Trim());
        try
        {
            FileStream lease;
            try{lease=new FileStream("/tmp/hypertizen-capture.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){Console.WriteLine("Capture already running; duplicate start rejected.");return 4;}
            using(lease)using(capture=new PpiFrame())
            {
                byte[] first=null;running=true;Status();
                while(first==null&&!File.Exists(StopPath))
                {
                    try{targetRgb=capture.ReadRgb();lastCaptureMono=Timing.Now;Interlocked.Exchange(ref lastCaptureTicks,DateTime.UtcNow.Ticks);first=Png.Encode(targetRgb,64,36);error="";}
                    catch(Exception e){error=e.Message;Status();if(args.Length==0||args[0]=="probe")throw;await Task.Delay(100);}
                }
                if(first==null){running=false;Status();return 0;}
                File.WriteAllBytes("/tmp/hypertizen-preview.png",first);
                Console.WriteLine("FRAME "+capture.Width+"x"+capture.Height+" variance="+capture.LumaVariance+" chromaVariance="+capture.ChromaVariance+" PNG="+first.Length);
                if(args.Length==0||args[0]=="probe"){Status();return 0;}
                Uri uri=new Uri(args[0]);if(uri.Scheme!="ws")throw new ArgumentException("Expected local HyperHDR ws:// URL");
                var smoothRgb=new double[targetRgb.Length];for(int k=0;k<smoothRgb.Length;k++)smoothRgb[k]=targetRgb[k];
                var outputClock=System.Diagnostics.Stopwatch.StartNew();double previousOutputMs=outputClock.Elapsed.TotalMilliseconds;
                stopCapture=false;var captureTask=Task.Factory.StartNew(CaptureLoop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                try{int max=args.Length>1?int.Parse(args[1]):-1,connectFailures=0,captureFailures=0;running=true;
                using(var direct=new DirectWled())if(direct.Enabled)
                {
                    transport="wled-udp";connected=true;Status();double nextOutputMs=outputClock.Elapsed.TotalMilliseconds;
                    while((max<0||sent<max)&&!File.Exists(StopPath))
                    {
                        if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastCaptureTicks)>TimeSpan.TicksPerSecond){Status();await Task.Delay(50);continue;}
                        var tick=System.Diagnostics.Stopwatch.StartNew();var target=Volatile.Read(ref targetRgb);var rgb=new byte[target.Length];
                        if(sent%50==0)try{double v;if(double.TryParse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-smoothing-ms.txt").Trim(),out v)&&v>=5&&v<=300)smoothingMs=v;}catch{}
                        double now=outputClock.Elapsed.TotalMilliseconds,alpha=1-Math.Exp(-(now-previousOutputMs)/smoothingMs);previousOutputMs=now;
                        for(int k=0;k<rgb.Length;k++){smoothRgb[k]+=(target[k]-smoothRgb[k])*alpha;rgb[k]=(byte)Math.Round(smoothRgb[k]);}
                        outputIntervals.Mark();sourceAges.Add(Math.Max(0,Timing.Now-lastCaptureMono));double sendStart=Timing.Now;direct.Send(rgb);udpDurations.Add(Timing.Now-sendStart);sent++;udpDropped=direct.Dropped;if(sent%10==0)Status();nextOutputMs+=20;double currentMs=outputClock.Elapsed.TotalMilliseconds;if(currentMs-nextOutputMs>20)nextOutputMs=currentMs;await Task.Delay(Math.Max(1,(int)Math.Ceiling(nextOutputMs-currentMs)));
                    }
                    connected=false;running=false;Status();return 0;
                }

                transport="hyperhdr-png";smoothingMs=0;
                while((max<0||sent<max)&&!File.Exists(StopPath))
                {
                    using(var socket=new ClientWebSocket())using(var cts=new CancellationTokenSource())
                    {
                        // Disable unsolicited keepalives while investigating the repeated 30-second aborts.
                        // Incoming server pings are still handled by ReceiveAsync.
                        socket.Options.KeepAliveInterval=TimeSpan.Zero;
                        Task receiver=null;double nextNetworkMs=outputClock.Elapsed.TotalMilliseconds;
                        try{
                            using(var timeout=new CancellationTokenSource(5000))await socket.ConnectAsync(uri,timeout.Token);
                            LowLatencySocket(uri.Port);pending.Clear();Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);connectFailures=0;connected=true;connectionDown=false;receiver=Receive(socket,cts.Token);Status();
                            while((max<0||sent<max)&&!File.Exists(StopPath)&&socket.State==WebSocketState.Open&&!connectionDown)
                            {
                                if(pending.Count>128)throw new IOException("Image acknowledgements stalled");
                                if(NetworkBacklog()>32768){if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastAckTicks)>TimeSpan.TicksPerSecond)throw new IOException("TCP transmission stalled");await Task.Delay(2);continue;}
                                if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastCaptureTicks)>TimeSpan.TicksPerSecond){Status();await Task.Delay(100);continue;}
                                var frameClock=System.Diagnostics.Stopwatch.StartNew();
                                byte[] png;
                                try{
                                    var encodeClock=System.Diagnostics.Stopwatch.StartNew();png=Png.Encode(Volatile.Read(ref targetRgb),64,36);encodeMs=encodeClock.Elapsed.TotalMilliseconds;
                                    bool changed=previousPng==null||previousPng.Length!=png.Length;
                                    if(!changed)for(int k=0;k<png.Length;k++)if(png[k]!=previousPng[k]){changed=true;break;}
                                    if(changed)changedFrames++;previousPng=png;captureFailures=0;
                                }
                                catch(Exception e){error=e.Message;Status();captureFailures++;await Task.Delay(100);continue;}
                                long sequence=sent+1;pending[sequence]=DateTime.UtcNow.Ticks;
                                string json="{\"tan\":"+sequence+",\"command\":\"image\",\"imagedata\":\""+Convert.ToBase64String(png)+"\",\"name\":\"HyperTizen PPI\",\"format\":\"auto\",\"priority\":99,\"origin\":\"HyperTizen\",\"duration\":1000}";
                                byte[] bytes=Encoding.UTF8.GetBytes(json);
                                outputIntervals.Mark();sourceAges.Add(Math.Max(0,Timing.Now-lastCaptureMono));
                                try{using(var timeout=new CancellationTokenSource(5000))await socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,timeout.Token);sent++;}
                                catch(Exception e){transportError=e.ToString();break;}
                                if(sent%10==0)Status();nextNetworkMs+=20;double networkNowMs=outputClock.Elapsed.TotalMilliseconds;if(networkNowMs-nextNetworkMs>20)nextNetworkMs=networkNowMs;await Task.Delay(Math.Max(1,(int)Math.Ceiling(nextNetworkMs-networkNowMs)));
                            }
                            if(max>=0&&sent>=max)await Task.Delay(300);
                        }
                        catch(InvalidDataException){throw;}
                        catch(Exception e){transportError=e.ToString();connectFailures++;}
                        finally{connected=false;cts.Cancel();socket.Abort();if(receiver!=null)try{await receiver;}catch{}Status();}
                    }
                    if((max<0||sent<max)&&!File.Exists(StopPath)){reconnects++;Status();await Task.Delay(1000);}
                }
                stopCapture=true;await captureTask;running=false;Status();Console.WriteLine("FINISH sent="+sent+" accepted="+accepted+" reconnects="+reconnects+" error="+error);return accepted>0?0:3;
                }finally{stopCapture=true;await captureTask;}
            }
        }
        catch(Exception e){running=false;connected=false;error=e.GetType().Name+": "+e.Message;Status();Console.WriteLine(error);return 1;}
    }
}

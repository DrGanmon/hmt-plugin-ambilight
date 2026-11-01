using System;
using System.IO;
using System.Net.WebSockets;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

class Program
{
    const string StatusPath="/tmp/hypertizen-capture-status.json",StopPath="/tmp/hypertizen-capture.stop";
    // Stop request: the helper's stop file, or the plugin mode (settings changed, HDR switch, token revoked).
    static volatile bool hmtStop;static bool Stopping()=>hmtStop||File.Exists(StopPath);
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
    static long sent,accepted,changedFrames;static byte[] previousRgb;static double captureMs,encodeMs,smoothingMs=25;static int reconnects;static string lastResponse="",error="",transportError="";static bool running,connected,connectionDown;
    static string transport="hyperhdr-websocket";static long udpDropped;
    static readonly Timing captureIntervals=new Timing(),captureDurations=new Timing(),outputIntervals=new Timing(),udpDurations=new Timing(),sourceAges=new Timing();
    static long captureErrors;static double lastCaptureMono;
    static readonly CaptureRecorder recorder=new CaptureRecorder();
    static double captureFramePeriod;
    static PpiFrame capture;static NativeHdrMonitor hdrMonitor;
    static FlatImage.WireFrame targetHdrPacket;static bool hdrEnabled,hdrAutomatic,waitingForHdrProfile;static string hdrProfile="pq",hdrTableSet="";
    static FlatImage.WireFrame HdrPacket(){return hdrProfile=="pq"?FlatImage.PackedYuvWire(capture.Nv12Y,capture.Nv12Uv,HyperTizen.YuvPlanes.OutputWidth,HyperTizen.YuvPlanes.OutputHeight):new FlatImage.WireFrame(FlatImage.Nv12(capture.Nv12Y,capture.Nv12Uv,HyperTizen.YuvPlanes.OutputWidth,HyperTizen.YuvPlanes.OutputHeight));}
    static long lastAutoCheck;
    static bool ProfileReady(){
        long now=DateTime.UtcNow.Ticks;if(now-lastAutoCheck>TimeSpan.TicksPerSecond){lastAutoCheck=now;try{hdrAutomatic=File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-hdr-auto.txt").Trim()=="1";}catch{}}
        waitingForHdrProfile=hdrAutomatic&&!hdrMonitor.CanUseProfile(hdrEnabled?hdrProfile:"sdr");return !waitingForHdrProfile;}
    static byte[] targetRgb;static bool stopCapture;static long lastCaptureTicks;
    // Counts captured frames so the HyperHDR output sends only new frames (plus a keepalive), not 50/s duplicates.
    static long captureSequence;
    // Released by the capture loop for each new frame: the output waits for it instead of polling every 5 ms.
    static readonly SemaphoreSlim frameReady=new SemaphoreSlim(0,1);
    static void CaptureLoop()
    {
        while(!stopCapture&&!Stopping())
        {
            double captureStarted=Timing.Now;
            try{
                var clock=System.Diagnostics.Stopwatch.StartNew();var rgb=capture.ReadRgb();captureMs=clock.Elapsed.TotalMilliseconds;captureDurations.Add(captureMs);captureIntervals.Mark();lastCaptureMono=Timing.Now;
                if(hdrEnabled)Interlocked.Exchange(ref targetHdrPacket,HdrPacket());
                recorder.Add(rgb);Interlocked.Exchange(ref targetRgb,rgb);Interlocked.Exchange(ref lastCaptureTicks,DateTime.UtcNow.Ticks);Interlocked.Increment(ref captureSequence);error="";
                if(frameReady.CurrentCount==0)try{frameReady.Release();}catch(SemaphoreFullException){}
                Thread.Sleep(Math.Max(1,(int)Math.Ceiling(captureFramePeriod-(Timing.Now-captureStarted))));
            }catch(Exception e){Interlocked.Increment(ref captureErrors);error=e.Message;Status();Thread.Sleep(100);}
        }
    }
    static readonly object statusGate=new object();
    // The status file is rewritten at most once per second from the frame and wait loops; state changes still call Status().
    static double lastStatusMs;
    static void StatusThrottled(){double now=Timing.Now;if(now-lastStatusMs<1000)return;lastStatusMs=now;Status();}
    static void Status(){lock(statusGate){try{File.WriteAllText(StatusPath+".new",JsonSerializer.Serialize(new{pid=getpid(),uid=geteuid(),running,connected,sent,accepted,changedFrames,captureMs,encodeMs,smoothingMs,transport,hdrEnabled,activeHdrProfile=hdrEnabled?hdrProfile:"sdr",activeLutSection=hdrEnabled?(hdrProfile=="pq"?0:1):-1,hdrTableSet,waitingForHdrProfile,hdrDetection=hdrMonitor==null?null:hdrMonitor.Snapshot(),transmittedWidth=hdrEnabled?HyperTizen.YuvPlanes.OutputWidth:64,transmittedHeight=hdrEnabled?HyperTizen.YuvPlanes.OutputHeight:36,udpDropped,captureErrors,captureFramePeriodMs=captureFramePeriod,nativeMs=capture==null?0:capture.NativeMs,convertMs=capture==null?0:capture.ConvertMs,timing=new{captureIntervals=captureIntervals.Snapshot(),captureDurations=captureDurations.Snapshot(),outputIntervals=outputIntervals.Snapshot(),udpDurations=udpDurations.Snapshot(),sourceAges=sourceAges.Snapshot(),gc0=GC.CollectionCount(0),gc1=GC.CollectionCount(1),gc2=GC.CollectionCount(2)},tcpNoDelay,tcpQuickAck,networkBacklogBytes=NetworkBacklog(),tcpInfo=TcpInfo(),ackMs,pendingFrames=pending.Count,lastCaptureUtc=new DateTime(Interlocked.Read(ref lastCaptureTicks),DateTimeKind.Utc),reconnects,captureMode=capture==null?0:capture.Mode,captureFormat=capture==null?0:capture.Format,reportedFormat=capture==null?0:capture.ReportedFormat,requestedWidth=capture==null?0:capture.RequestedWidth,requestedHeight=capture==null?0:capture.RequestedHeight,width=capture==null?0:capture.Width,height=capture==null?0:capture.Height,lumaVariance=capture==null?0:capture.LumaVariance,chromaVariance=capture==null?0:capture.ChromaVariance,lastResponse,error,transportError,utc=DateTime.UtcNow}));File.Move(StatusPath+".new",StatusPath,true);}catch{}}}
    static async Task Receive(ClientWebSocket socket,CancellationToken token)
    {
        var buffer=new byte[65536];try{
            while(socket.State==WebSocketState.Open&&!token.IsCancellationRequested){
                var r=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token);QuickAck();
                if(r.MessageType==WebSocketMessageType.Close){transportError="HyperHDR close: "+r.CloseStatus+" "+r.CloseStatusDescription;break;}
                string response=Encoding.UTF8.GetString(buffer,0,r.Count);lastResponse=response.Length>512?response.Substring(0,512):response;
                if(response.Contains("\"success\":true")||response.Contains("\"success\": true")){Interlocked.Increment(ref accepted);Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);
                    long id,ticks;if(TryTan(response,out id)&&pending.TryRemove(id,out ticks))ackMs=(DateTime.UtcNow.Ticks-ticks)/(double)TimeSpan.TicksPerMillisecond;}
                if(response.Contains("\"error\""))error=lastResponse;
            }
        }catch(Exception e){if(!token.IsCancellationRequested)transportError=e.ToString();}
        finally{connectionDown=true;connected=false;}
    }
    // Reads the "tan" of a reply without a JSON parser (one reply per frame).
    static bool TryTan(string r,out long id){id=0;int at=r.IndexOf("\"tan\":",StringComparison.Ordinal);if(at<0)return false;at+=6;while(at<r.Length&&r[at]==' ')at++;int start=at;while(at<r.Length&&char.IsDigit(r[at]))at++;return at>start&&long.TryParse(r.AsSpan(start,at-start),out id);}
    static async Task ReadExact(NetworkStream stream,byte[] bytes,CancellationToken token){int at=0;while(at<bytes.Length){int n=await stream.ReadAsync(bytes,at,bytes.Length-at,token);if(n==0)throw new IOException("HyperHDR connection closed");at+=n;}}
    static async Task<byte[]> FlatReply(NetworkStream stream,CancellationToken token){var size=new byte[4];await ReadExact(stream,size,token);int n=(size[0]<<24)|(size[1]<<16)|(size[2]<<8)|size[3];if(n<8||n>65536)throw new InvalidDataException("Invalid HyperHDR reply length");var data=new byte[n];await ReadExact(stream,data,token);string e=FlatImage.ReplyError(data);if(e!=null)throw new IOException("HyperHDR: "+e);return data;}
    static async Task FlatSend(NetworkStream stream,byte[] data,CancellationToken token){int n=data.Length;var packet=new byte[n+4];packet[0]=(byte)(n>>24);packet[1]=(byte)(n>>16);packet[2]=(byte)(n>>8);packet[3]=(byte)n;Buffer.BlockCopy(data,0,packet,4,n);await stream.WriteAsync(packet,0,packet.Length,token);}
    static async Task FlatSend(NetworkStream stream,FlatImage.WireFrame frame,CancellationToken token){foreach(var part in frame.Segments)await stream.WriteAsync(part,0,part.Length,token);}
    static async Task ReceiveFlat(NetworkStream stream,CancellationToken token){try{while(!token.IsCancellationRequested){await FlatReply(stream,token);QuickAck();Interlocked.Increment(ref accepted);Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);}}catch(Exception e){if(!token.IsCancellationRequested)transportError=e.Message;}finally{connectionDown=true;connected=false;}}
    static async Task SendHdr(Uri uri,int max){
        transport=hdrProfile=="pq"?"hyperhdr-pq-yuv444":"hyperhdr-hlg-nv12";smoothingMs=0;FlatImage.WireFrame previous=null;
        while((max<0||sent<max)&&!Stopping()){
            using(var client=new TcpClient())using(var cts=new CancellationTokenSource()){
                Task receiver=null;
                try{
                    var connect=client.ConnectAsync(uri.Host,19400);if(await Task.WhenAny(connect,Task.Delay(5000))!=connect)throw new IOException("HyperHDR FlatBuffers connect timeout");await connect;client.NoDelay=true;LowLatencySocket(19400);
                    var stream=client.GetStream();using(var timeout=new CancellationTokenSource(5000)){await FlatSend(stream,FlatImage.Register(99,"HyperTizen "+hdrProfile.ToUpperInvariant()),timeout.Token);await FlatReply(stream,timeout.Token);}
                    connectionDown=false;connected=true;lastResponse="NV12 registration accepted";Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);receiver=ReceiveFlat(stream,cts.Token);Status();
                    while((max<0||sent<max)&&!Stopping()&&!connectionDown){
                        if(!ProfileReady()){StatusThrottled();await Task.Delay(50);continue;}
                        var frame=Volatile.Read(ref targetHdrPacket);
                        if(ReferenceEquals(frame,previous)||frame==null){await Task.Delay(2);continue;}
                        if(NetworkBacklog()>32768){if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastAckTicks)>TimeSpan.TicksPerSecond)throw new IOException("HDR TCP transmission stalled");await Task.Delay(2);continue;}
                        if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastAckTicks)>TimeSpan.TicksPerSecond*5)throw new IOException("HDR image acknowledgements stalled");
                        using(var timeout=new CancellationTokenSource(5000))await FlatSend(stream,frame,timeout.Token);
                        previous=frame;sent++;changedFrames++;outputIntervals.Mark();sourceAges.Add(Math.Max(0,Timing.Now-lastCaptureMono));StatusThrottled();
                    }
                }catch(Exception e){transportError=e.Message;}
                finally{connected=false;cts.Cancel();client.Close();if(receiver!=null)try{await receiver;}catch{}Status();}
            }
            if(!Stopping()&&(max<0||sent<max)){reconnects++;await Task.Delay(1000);}
        }
    }
    static async Task<int> Main(string[] args)
    {
        if(args.Length>0&&args[0]=="hdr-probe"){Console.WriteLine(JsonSerializer.Serialize(NativeHdrMonitor.ReadOnce()));return 0;}
        if(args.Length>0&&args[0]=="hdr-state-test"){
            var state=new HdrState();
            Action<bool,string> check=(ok,message)=>{if(!ok)throw new Exception(message);};
            state.Observe(0,0);check(state.Confirmed==null,"Require stable initial state");state.Observe(0,0);check(state.Confirmed==false,"SDR confirmed");
            state.Observe(0,1);state.Observe(0,0);check(state.Confirmed==false,"Ignore one-frame HDR glitch");
            state.Observe(0,1);state.Observe(0,1);check(state.Confirmed==true,"HDR confirmed");
            state.Observe(-1,0);check(state.Confirmed==true&&!state.Available,"Transient read error retains last mode");state.Observe(-1,0);state.Observe(-1,0);check(state.Confirmed==false,"Repeated unavailable status falls back to SDR");
            state.Observe(0,2);check(!state.Available&&state.Confirmed==false,"Unknown enum must not enable HDR");
            state.Observe(0,1);state.Observe(0,1);state.Observe(0,0);state.Observe(0,0);check(state.Confirmed==false,"HDR to SDR switches back");
            state.Observe(0,1,"",0,1);state.Observe(0,1,"",0,1);check(state.ConfirmedFormat=="pq","PQ format confirmed");check(state.CanUseProfile("pq")&&!state.CanUseProfile("hlg")&&!state.CanUseProfile("sdr"),"Only the matching profile may send");
            state.Observe(0,1,"",0,2);check(state.ConfirmedFormat=="pq","Require stable format change");check(!state.CanUseProfile("pq"),"Pause old table as soon as a new raw format is observed");state.Observe(0,1,"",0,2);check(state.ConfirmedFormat=="hlg","HLG confirmed without SDR intermediate");
            state.Observe(0,1,"",0,3);check(!state.FormatAvailable&&state.Confirmed==true,"Unverified enum retains independently confirmed HDR status");state.Observe(0,1,"",0,3);state.Observe(0,1,"",0,3);check(state.ConfirmedFormat=="unknown","Do not guess unknown type");
            state.Observe(0,0,"",-1,-1);state.Observe(0,0,"",-1,-1);check(state.ConfirmedFormat=="sdr"&&state.Confirmed==false,"SDR does not depend on type getter");
            state.Observe(0,1,"",-1,-1);state.Observe(0,1,"",-1,-1);check(state.Confirmed==true&&!state.FormatAvailable,"Type getter failure must not break existing HDR status");
            check(HdrState.FormatName(1,0,0)=="unknown","Inconsistent HDR/type=SDR must not be called SDR");
            Console.WriteLine("PASS native HDR state and format stabilization, PQ/HLG transition, unknown enum, independent getter failure, SDR fallback and recovery");return 0;
        }
        // Host check: the in-place LED conversion must equal YuvPlanes.Rgb on the same planes.
        if(args.Length>0&&args[0]=="rgb-test"){var random=new Random(5);foreach(var (w,h) in new[]{(960,540),(640,360),(96,54)}){var l=new byte[w*h];var c=new byte[w*h/2];random.NextBytes(l);random.NextBytes(c);byte[] a=HyperTizen.YuvPlanes.Rgb(l,c,w,h,0),b;unsafe{fixed(byte* lp=l,cp=c)b=PpiFrame.Rgb(lp,cp,w,h,0);}if(!System.Linq.Enumerable.SequenceEqual(a,b)){Console.WriteLine("FAIL rgb "+w+"x"+h);return 1;}}if(args.Length>1){var image=new byte[64*36*3];random.NextBytes(image);File.WriteAllBytes(args[1]+".rgb",image);File.WriteAllBytes(args[1]+".png",Png.Encode(image,64,36));}long tan;if(!TryTan("{\"command\":\"image\",\"success\":true,\"tan\": 42}",out tan)||tan!=42||TryTan("{\"success\":true}",out tan)){Console.WriteLine("FAIL tan");return 1;}Console.WriteLine("PASS in-place LED conversion equals YuvPlanes.Rgb; reply tan without JSON parser");return 0;}
        if(args.Length>0&&args[0]=="flat-test"){var y=new byte[128*72];var uv=new byte[y.Length/2];for(int i=0;i<y.Length;i++)y[i]=64;for(int i=0;i<uv.Length;i++)uv[i]=128;File.WriteAllBytes(args[1]+".register",FlatImage.Register(201,"HyperTizen-test"));File.WriteAllBytes(args[1]+".nv12",FlatImage.Nv12(y,uv,128,72));File.WriteAllBytes(args[1]+".pq",FlatImage.PackedYuv(y,uv,128,72));return 0;}
        if(args.Length>0&&args[0]=="yuv-test"){
            const int w=128,h=72;var y=new byte[w*h];for(int i=0;i<y.Length;i++)y[i]=100;
            for(int format=0;format<=1;format++){
                int rows=format==0?h/2:h;var uv=new byte[w*rows];
                for(int row=0;row<rows;row++)for(int x=0;x<w;x+=2){bool top=row<rows/2;uv[row*w+x]=(byte)(top?80:190);uv[row*w+x+1]=(byte)(top?190:80);}
                File.WriteAllBytes(args[1]+"."+format+".rgb",HyperTizen.YuvPlanes.Rgb(y,uv,w,h,format));
                File.WriteAllBytes(args[1]+"."+format+".nv12",HyperTizen.YuvPlanes.Nv12(y,uv,w,h,format)[1]);
            }return 0;
        }
        // hack-my-tizen plugin mode: settings and HyperHDR address come from the server.
        if(HmtPlugin.Active&&args.Length==0){try{args=new[]{HmtPlugin.Prepare()};}catch(Exception e){Console.WriteLine("HMT_PREPARE_ERROR "+e.Message);return 5;}}
        ThreadPool.SetMinThreads(8,8);try{double fps;if(double.TryParse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-capture-fps.txt").Trim(),out fps)&&fps>=5&&fps<=60)captureFramePeriod=1000/fps;}catch{}
        if(args.Length>0&&args[0]=="png-test"){var data=new byte[12];for(int i=0;i<4;i++)data[i*3]=255;File.WriteAllBytes(args[1],Png.Encode(data,2,2));return 0;}
        Console.WriteLine("HyperTizenRunner PID="+getpid()+" UID="+geteuid()+" LABEL="+File.ReadAllText("/proc/self/attr/current").Trim());
        try
        {
            FileStream lease;
            try{lease=new FileStream("/tmp/hypertizen-capture.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException){Console.WriteLine("Capture already running; duplicate start rejected.");return 4;}
            using(lease)using(capture=new PpiFrame())using(hdrMonitor=new NativeHdrMonitor())
            {
                try{hdrEnabled=File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-hdr-mode.txt").Trim()=="1";}catch{}
                try{hdrProfile=File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-hdr-profile.txt").Trim();hdrAutomatic=File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-hdr-auto.txt").Trim()=="1";}catch{}
                if(hdrProfile!="pq"&&hdrProfile!="hlg")throw new InvalidDataException("Unknown HDR profile");
                if(hdrEnabled){using(var manifest=JsonDocument.Parse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/hdr-tables.json"))){if(manifest.RootElement.GetProperty("version").GetInt32()<3)throw new InvalidDataException("Separated HDR tables required");hdrTableSet=manifest.RootElement.GetProperty("raw_sha256").GetString();}}
                capture.HdrEnabled=hdrEnabled;
                if(HmtPlugin.Active)HmtPlugin.Start(()=>hdrEnabled,()=>hdrProfile,hdrMonitor,()=>hmtStop=true);
                byte[] first=null;running=true;Status();
                while(first==null&&!Stopping())
                {
                    try{targetRgb=capture.ReadRgb();lastCaptureMono=Timing.Now;Interlocked.Exchange(ref lastCaptureTicks,DateTime.UtcNow.Ticks);first=Png.Encode(targetRgb,64,36);if(hdrEnabled)targetHdrPacket=HdrPacket();error="";}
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
                    while((max<0||sent<max)&&!Stopping())
                    {
                        if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastCaptureTicks)>TimeSpan.TicksPerSecond){StatusThrottled();await Task.Delay(50);continue;}
                        var tick=System.Diagnostics.Stopwatch.StartNew();var target=Volatile.Read(ref targetRgb);var rgb=new byte[target.Length];
                        if(sent%50==0)try{double v;if(double.TryParse(File.ReadAllText("/home/owner/share/tmp/sdk_tools/ht-smoothing-ms.txt").Trim(),out v)&&v>=5&&v<=300)smoothingMs=v;}catch{}
                        double now=outputClock.Elapsed.TotalMilliseconds,alpha=1-Math.Exp(-(now-previousOutputMs)/smoothingMs);previousOutputMs=now;
                        for(int k=0;k<rgb.Length;k++){smoothRgb[k]+=(target[k]-smoothRgb[k])*alpha;rgb[k]=(byte)Math.Round(smoothRgb[k]);}
                        outputIntervals.Mark();sourceAges.Add(Math.Max(0,Timing.Now-lastCaptureMono));double sendStart=Timing.Now;direct.Send(rgb);udpDurations.Add(Timing.Now-sendStart);sent++;udpDropped=direct.Dropped;StatusThrottled();nextOutputMs+=20;double currentMs=outputClock.Elapsed.TotalMilliseconds;if(currentMs-nextOutputMs>20)nextOutputMs=currentMs;await Task.Delay(Math.Max(1,(int)Math.Ceiling(nextOutputMs-currentMs)));
                    }
                    connected=false;running=false;Status();return 0;
                }

                if(hdrEnabled){await SendHdr(uri,max);running=false;Status();return accepted>0?0:3;}
                transport="hyperhdr-png";smoothingMs=0;
                while((max<0||sent<max)&&!Stopping())
                {
                    using(var socket=new ClientWebSocket())using(var cts=new CancellationTokenSource())
                    {
                        // Disable unsolicited keepalives while investigating the repeated 30-second aborts.
                        // Incoming server pings are still handled by ReceiveAsync.
                        socket.Options.KeepAliveInterval=TimeSpan.Zero;
                        Task receiver=null;double nextNetworkMs=outputClock.Elapsed.TotalMilliseconds;long lastSentSequence=-1;double lastSendMs=0;
                        try{
                            using(var timeout=new CancellationTokenSource(5000))await socket.ConnectAsync(uri,timeout.Token);
                            LowLatencySocket(uri.Port);pending.Clear();Interlocked.Exchange(ref lastAckTicks,DateTime.UtcNow.Ticks);connectFailures=0;connected=true;connectionDown=false;receiver=Receive(socket,cts.Token);Status();
                            while((max<0||sent<max)&&!Stopping()&&socket.State==WebSocketState.Open&&!connectionDown)
                            {
                                if(!ProfileReady()){StatusThrottled();await Task.Delay(50);continue;}
                                if(pending.Count>128)throw new IOException("Image acknowledgements stalled");
                                if(NetworkBacklog()>32768){if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastAckTicks)>TimeSpan.TicksPerSecond)throw new IOException("TCP transmission stalled");await Task.Delay(2);continue;}
                                if(DateTime.UtcNow.Ticks-Interlocked.Read(ref lastCaptureTicks)>TimeSpan.TicksPerSecond){StatusThrottled();await Task.Delay(100);continue;}
                                // Only new frames are encoded and sent; an unchanged frame is repeated after 500 ms at the latest so
                                // HyperHDR keeps the priority (duration 1000 ms). With smoothing off the LEDs show the same.
                                long sequence0=Interlocked.Read(ref captureSequence);
                                if(sequence0==lastSentSequence){double keepalive=500-(outputClock.Elapsed.TotalMilliseconds-lastSendMs);if(keepalive>0){await frameReady.WaitAsync((int)Math.Ceiling(keepalive));continue;}}
                                var frameClock=System.Diagnostics.Stopwatch.StartNew();
                                // HyperHDR's JSON API only accepts encoded images ("Unsupported image type" for raw RGB), hence PNG.
                                string imagedata;
                                try{
                                    var rgb=Volatile.Read(ref targetRgb);var encodeClock=System.Diagnostics.Stopwatch.StartNew();
                                    bool changed=previousRgb==null||!rgb.AsSpan().SequenceEqual(previousRgb);
                                    if(changed)changedFrames++;previousRgb=rgb;captureFailures=0;
                                    imagedata="\",\"format\":\"auto\",\"imagedata\":\""+Convert.ToBase64String(Png.Encode(rgb,64,36));
                                    encodeMs=encodeClock.Elapsed.TotalMilliseconds;
                                }
                                catch(Exception e){error=e.Message;Status();captureFailures++;await Task.Delay(100);continue;}
                                long sequence=sent+1;pending[sequence]=DateTime.UtcNow.Ticks;
                                string json="{\"tan\":"+sequence+",\"command\":\"image\",\"name\":\"HyperTizen PPI"+imagedata+"\",\"priority\":99,\"origin\":\"HyperTizen\",\"duration\":1000}";
                                byte[] bytes=Encoding.UTF8.GetBytes(json);
                                outputIntervals.Mark();sourceAges.Add(Math.Max(0,Timing.Now-lastCaptureMono));
                                try{using(var timeout=new CancellationTokenSource(5000))await socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,timeout.Token);sent++;lastSentSequence=sequence0;lastSendMs=outputClock.Elapsed.TotalMilliseconds;}
                                catch(Exception e){transportError=e.ToString();break;}
                                StatusThrottled();nextNetworkMs+=20;double networkNowMs=outputClock.Elapsed.TotalMilliseconds;if(networkNowMs-nextNetworkMs>20)nextNetworkMs=networkNowMs;await Task.Delay(Math.Max(1,(int)Math.Ceiling(nextNetworkMs-networkNowMs)));
                            }
                            if(max>=0&&sent>=max)await Task.Delay(300);
                        }
                        catch(InvalidDataException){throw;}
                        catch(Exception e){transportError=e.ToString();connectFailures++;}
                        finally{connected=false;cts.Cancel();socket.Abort();if(receiver!=null)try{await receiver;}catch{}Status();}
                    }
                    if((max<0||sent<max)&&!Stopping()){reconnects++;Status();await Task.Delay(1000);}
                }
                stopCapture=true;await captureTask;running=false;Status();Console.WriteLine("FINISH sent="+sent+" accepted="+accepted+" reconnects="+reconnects+" error="+error);return accepted>0?0:3;
                }finally{stopCapture=true;await captureTask;}
            }
        }
        catch(Exception e){running=false;connected=false;error=e.GetType().Name+": "+e.Message;Status();Console.WriteLine(error);return 1;}
    }
}

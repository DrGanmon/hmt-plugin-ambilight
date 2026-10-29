using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// This TV's libavoc read-only status getter returns 0=SDR, 1=HDR.
// Verified against confirmed SDR and HDR playback on Tizen 6, not a pixel heuristic.
sealed class HdrState
{
    int candidate=-1,consecutive,failures;
    public bool? Confirmed {get;private set;}
    public bool Available {get;private set;}
    public int ReturnCode {get;private set;}=-1;
    public int RawStatus {get;private set;}=-1;
    public string Error {get;private set;}="Waiting for TV status";
    public DateTime SampleUtc {get;private set;}
    public void Observe(int rc,int state,string error="")
    {
        ReturnCode=rc;RawStatus=state;SampleUtc=DateTime.UtcNow;
        Available=rc==0&&(state==0||state==1);
        if(!Available){candidate=-1;consecutive=0;failures++;Error=error.Length>0?error:"TV HDR status unavailable";if(failures>=3)Confirmed=false;return;}
        failures=0;Error="";
        if(candidate==state)consecutive++;else{candidate=state;consecutive=1;}
        if(consecutive>=2)Confirmed=state==1;
    }
    public object Snapshot()=>new{source="avoc_get_hdr_status",available=Available,confirmed=Confirmed,returnCode=ReturnCode,rawStatus=RawStatus,consecutiveSamples=consecutive,failures,lastSampleUtc=SampleUtc,error=Error};
}
sealed class NativeHdrMonitor:IDisposable
{
    [DllImport("libavoc.so",CallingConvention=CallingConvention.Cdecl)]static extern int avoc_get_hdr_status(out int status);
    readonly HdrState state=new HdrState();readonly object gate=new object();readonly CancellationTokenSource cancel=new CancellationTokenSource();
    public NativeHdrMonitor(){Task.Factory.StartNew(Loop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);}
    public static object ReadOnce(){try{int raw;int rc=avoc_get_hdr_status(out raw);return new{source="avoc_get_hdr_status",returnCode=rc,rawStatus=raw};}catch(Exception e){return new{error=e.GetType().Name+": "+e.Message};}}
    void Loop()
    {
        while(!cancel.IsCancellationRequested){
            int rc=-1,raw=-1;string error="";
            try{rc=avoc_get_hdr_status(out raw);}catch(Exception e){error=e.GetType().Name+": "+e.Message;}
            lock(gate)state.Observe(rc,raw,error);
            if(cancel.Token.WaitHandle.WaitOne(1000))break;
        }
    }
    public object Snapshot(){lock(gate)return state.Snapshot();}
    // A platform IPC call must never hold up capture shutdown; its worker is a
    // background thread. Cancellation is observed as soon as the read returns.
    public void Dispose(){cancel.Cancel();}
}

using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

// This TV's libavoc read-only status getter returns 0=SDR, 1=HDR.
// Verified against confirmed SDR and HDR playback on Tizen 6, not a pixel heuristic.
sealed class HdrState
{
    int candidate=-1,consecutive,failures,formatConsecutive,formatFailures;string formatCandidate="unknown";
    public int TypeReturnCode {get;private set;}=-1;
    public int RawType {get;private set;}=-1;
    public bool FormatAvailable {get;private set;}
    public string ConfirmedFormat {get;private set;}="unknown";
    public string FormatError {get;private set;}="Waiting for TV format";
    public bool? Confirmed {get;private set;}
    public bool Available {get;private set;}
    public int ReturnCode {get;private set;}=-1;
    public int RawStatus {get;private set;}=-1;
    public string Error {get;private set;}="Waiting for TV status";
    public DateTime SampleUtc {get;private set;}
    public static string FormatName(int state,int typeRc,int rawType){
        if(state==0)return "sdr";
        if(state!=1||typeRc!=0)return "unknown";
        return rawType==1?"pq":rawType==2?"hlg":"unknown";
    }
    public void Observe(int rc,int state,string error="",int typeRc=-1,int rawType=-1,string typeError="")
    {
        ReturnCode=rc;RawStatus=state;SampleUtc=DateTime.UtcNow;
        TypeReturnCode=typeRc;RawType=rawType;
        string format=rc==0?FormatName(state,typeRc,rawType):"unknown";
        FormatAvailable=format!="unknown";
        if(FormatAvailable){
            formatFailures=0;FormatError="";
            if(formatCandidate==format)formatConsecutive++;else{formatCandidate=format;formatConsecutive=1;}
            if(formatConsecutive>=2)ConfirmedFormat=format;
        }else{
            formatCandidate="unknown";formatConsecutive=0;formatFailures++;FormatError=typeError.Length>0?typeError:"TV HDR format unavailable or unverified";
            if(formatFailures>=3)ConfirmedFormat="unknown";
        }
        Available=rc==0&&(state==0||state==1);
        if(!Available){candidate=-1;consecutive=0;failures++;Error=error.Length>0?error:"TV HDR status unavailable";if(failures>=3)Confirmed=false;return;}
        failures=0;Error="";
        if(candidate==state)consecutive++;else{candidate=state;consecutive=1;}
        if(consecutive>=2)Confirmed=state==1;
    }
    public bool CanUseProfile(string profile){
        var raw=ReturnCode==0?FormatName(RawStatus,TypeReturnCode,RawType):"unknown";
        return raw=="unknown"?profile=="sdr":raw==profile;
    }
    public object Snapshot()=>new{source="avoc_get_hdr_status",available=Available,confirmed=Confirmed,returnCode=ReturnCode,rawStatus=RawStatus,consecutiveSamples=consecutive,failures,typeSource="avoc_get_hdr_type",typeReturnCode=TypeReturnCode,rawType=RawType,formatAvailable=FormatAvailable,confirmedFormat=ConfirmedFormat,formatError=FormatError,lastSampleUtc=SampleUtc,error=Error};
}
sealed class NativeHdrMonitor:IDisposable
{
    [DllImport("libavoc.so",CallingConvention=CallingConvention.Cdecl)]static extern int avoc_get_hdr_status(out int status);
    [DllImport("libavoc.so",CallingConvention=CallingConvention.Cdecl)]static extern int avoc_get_hdr_type(out int type);
    readonly HdrState state=new HdrState();readonly object gate=new object();readonly CancellationTokenSource cancel=new CancellationTokenSource();
    public NativeHdrMonitor(){Task.Factory.StartNew(Loop,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);}
    public static object ReadOnce(){
        int raw=-1,rc=-1,type=-1,typeRc=-1;string error="",typeError="";
        try{rc=avoc_get_hdr_status(out raw);}catch(Exception e){error=e.GetType().Name+": "+e.Message;}
        try{typeRc=avoc_get_hdr_type(out type);}catch(Exception e){typeError=e.GetType().Name+": "+e.Message;}
        return new{source="avoc_get_hdr_status",returnCode=rc,rawStatus=raw,typeSource="avoc_get_hdr_type",typeReturnCode=typeRc,rawType=type,format=rc==0?HdrState.FormatName(raw,typeRc,type):"unknown",error,formatError=typeError};
    }
    void Loop()
    {
        while(!cancel.IsCancellationRequested){
            int rc=-1,raw=-1,typeRc=-1,type=-1;string error="",typeError="";
            try{rc=avoc_get_hdr_status(out raw);}catch(Exception e){error=e.GetType().Name+": "+e.Message;}
            try{typeRc=avoc_get_hdr_type(out type);}catch(Exception e){typeError=e.GetType().Name+": "+e.Message;}
            lock(gate)state.Observe(rc,raw,error,typeRc,type,typeError);
            if(cancel.Token.WaitHandle.WaitOne(1000))break;
        }
    }
    public object Snapshot(){lock(gate)return state.Snapshot();}
    public bool CanUseProfile(string profile){lock(gate)return state.CanUseProfile(profile);}
    // For the plugin's automatic HDR selection: the stabilised state and the time of its last sample.
    public (bool? confirmed,bool available,bool formatAvailable,string format,DateTime sample) Current(){lock(gate)return (state.Confirmed,state.Available,state.FormatAvailable,state.ConfirmedFormat,state.SampleUtc);}
    // A platform IPC call must never hold up capture shutdown; its worker is a
    // background thread. Cancellation is observed as soon as the read returns.
    public void Dispose(){cancel.Cancel();}
}

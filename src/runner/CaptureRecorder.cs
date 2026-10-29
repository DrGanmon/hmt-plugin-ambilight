using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading.Tasks;
sealed class CaptureRecorder
{
    const string Flag="/home/owner/share/tmp/sdk_tools/ht-record-capture";
    List<object> frames;double started,durationMs=30000;int calls;
    public void Add(byte[] rgb)
    {
        if(frames==null){if(++calls%30!=0||!File.Exists(Flag))return;try{double seconds;if(double.TryParse(File.ReadAllText(Flag).Trim(),out seconds)&&seconds>=6&&seconds<=60)durationMs=seconds*1000;}catch{}File.Delete(Flag);frames=new List<object>();started=Timing.Now;}
        frames.Add(new{ms=Timing.Now-started,rgb});
        if(Timing.Now-started>=durationMs||frames.Count>=6000){var finished=frames;frames=null;Task.Run(()=>{using(var file=File.Create("/home/owner/share/tmp/sdk_tools/ht-capture-record.json.gz"))using(var zip=new GZipStream(file,CompressionLevel.Fastest))JsonSerializer.SerializeAsync(zip,finished).GetAwaiter().GetResult();});}
    }
}

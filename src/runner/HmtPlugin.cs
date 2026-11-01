using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
// hack-my-tizen plugin mode of the runner (plugin "ambilight", docs/ARCHITECTURE.md). Active when the server's
// supervisor started the process (HMT_ROOT set): settings come from the server and are written to the files the
// capture code already reads, the process registers, sends its status as heartbeat and restarts itself (exit, the
// supervisor starts it again) when settings change or the automatic HDR selection needs another profile.
static class HmtPlugin {
 const string Stage="/home/owner/share/tmp/sdk_tools/";
 static string server="http://127.0.0.1:8097",token;static readonly HttpClient http=new HttpClient(new HttpClientHandler{UseProxy=false}){Timeout=TimeSpan.FromSeconds(40)};
 public static bool Active=>Environment.GetEnvironmentVariable("HMT_ROOT")!=null;
 // Capture profile files: in plugin mode in the plugin's own data directory ($HMT_ROOT/data/<plugin>, SDK user),
 // since the helper's files in sdk_tools belong to another user; otherwise where the helper writes them.
 public static string Config(string name)=>Active?Path.Combine(Environment.GetEnvironmentVariable("HMT_ROOT"),"data",Environment.GetEnvironmentVariable("HMT_PLUGIN")??"ambilight",name):Stage+name;
 public static JsonElement Settings;
 static async Task<JsonElement> Call(HttpMethod method,string path,object body=null){
  using var req=new HttpRequestMessage(method,server+path);req.Headers.Authorization=new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer",token);
  if(body!=null)req.Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json");
  using var r=await http.SendAsync(req);var text=await r.Content.ReadAsStringAsync();if(!r.IsSuccessStatusCode)throw new Exception("server "+(int)r.StatusCode+" "+text);
  return JsonDocument.Parse(text).RootElement.Clone();
 }
 static string S(string k,string d)=>Settings.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.String?v.GetString():d;
 static int I(string k,int d)=>Settings.TryGetProperty(k,out var v)&&v.TryGetInt32(out int n)?n:d;
 static bool B(string k)=>Settings.TryGetProperty(k,out var v)&&v.ValueKind==JsonValueKind.True;
 static long since;
 // Registers, writes the capture profile files and returns the HyperHDR URL.
 public static string Prepare(){
  string root=Environment.GetEnvironmentVariable("HMT_ROOT"),plugin=Environment.GetEnvironmentVariable("HMT_PLUGIN")??"ambilight",process=Environment.GetEnvironmentVariable("HMT_PROCESS")??"runner";
  token=File.ReadAllText(Path.Combine(root,"secrets",plugin,".token-"+process)).Trim();
  var reg=Call(HttpMethod.Post,"/hmt/v1/register",new{pid=System.Diagnostics.Process.GetCurrentProcess().Id,version="1.0.0",capabilities=new[]{"capture","hdr"}}).GetAwaiter().GetResult();
  Settings=reg.GetProperty("settings");since=reg.GetProperty("since").GetInt64();
  string url=S("hyperhdr_url","");if(!System.Text.RegularExpressions.Regex.IsMatch(url,@"^ws://[0-9.]+:[0-9]+/?$"))throw new InvalidDataException("HyperHDR address not set");
  File.WriteAllText(Config("ht-capture-mode.txt"),I("capture_mode",1).ToString());File.WriteAllText(Config("ht-capture-fps.txt"),I("fps",20).ToString());
  File.WriteAllText(Config("ht-capture-size.txt"),I("capture_width",960)+" "+I("capture_height",540));
  File.WriteAllText(Config("ht-hdr-profile.txt"),S("hdr_profile","pq"));File.WriteAllText(Config("ht-hdr-auto.txt"),B("hdr_automatic")?"1":"0");
  // The HDR mode file reflects the last automatic choice; with automatic off the setting decides.
  if(!B("hdr_automatic"))File.WriteAllText(Config("ht-hdr-mode.txt"),B("hdr_enabled")?"1":"0");
  var tables=Path.Combine(Directory.GetCurrentDirectory(),"res","hdr-tables.json");if(File.Exists(tables))File.Copy(tables,Config("hdr-tables.json"),true);
  Console.WriteLine("HMT_REGISTERED url set, fps="+I("fps",20)+" hdr_auto="+B("hdr_automatic"));
  return url;
 }
 // Heartbeat with the runner's status file, settings events, and the automatic HDR selection (formerly in the
 // helper): when the TV's confirmed format needs another table, the mode files are updated and the runner stops.
 public static void Start(Func<bool> hdrEnabled,Func<string> hdrProfile,NativeHdrMonitor monitor,Action stop){
  new Thread(()=>{while(true){Thread.Sleep(10000);try{object status=null;try{status=JsonDocument.Parse(File.ReadAllText("/tmp/hypertizen-capture-status.json")).RootElement.Clone();}catch(Exception){}
   if(status!=null&&JsonSerializer.Serialize(status).Length>4000)status=null;Call(HttpMethod.Post,"/hmt/v1/heartbeat",new{status}).GetAwaiter().GetResult();}catch(Exception e){Console.WriteLine("HMT_HEARTBEAT_ERROR "+e.Message);if(e.Message.StartsWith("server 401")){stop();return;}}}}){IsBackground=true,Name="hmt-heartbeat"}.Start();
  new Thread(()=>{while(true){try{var r=Call(HttpMethod.Get,"/hmt/v1/events?since="+since+"&wait=25").GetAwaiter().GetResult();since=r.GetProperty("last").GetInt64();
   foreach(var e in r.GetProperty("events").EnumerateArray())if(e.GetProperty("type").GetString()=="settings.changed"){Console.WriteLine("HMT_SETTINGS_CHANGED restart");stop();return;}}
   catch(Exception e){if(e.Message.StartsWith("server 401")){stop();return;}Thread.Sleep(5000);}}}){IsBackground=true,Name="hmt-events"}.Start();
  if(!B("hdr_automatic"))return;
  new Thread(()=>{while(true){Thread.Sleep(1000);try{
   var c=monitor.Current();if(c.confirmed==null||(DateTime.UtcNow-c.sample).Duration()>TimeSpan.FromSeconds(5))continue;if(c.confirmed==true&&!c.available)continue;
   string profile=c.confirmed==true&&c.formatAvailable?c.format:"sdr";bool desired=c.confirmed==true&&(profile=="pq"||profile=="hlg")&&File.Exists(Config("hdr-tables.json"));
   if(hdrEnabled()==desired&&(!desired||hdrProfile()==profile))continue;
   File.WriteAllText(Config("ht-hdr-mode.txt"),desired?"1":"0");if(desired)File.WriteAllText(Config("ht-hdr-profile.txt"),profile);
   Console.WriteLine("HMT_HDR_SWITCH "+(desired?profile:"sdr"));stop();return;
  }catch(Exception e){Console.WriteLine("HMT_HDR_ERROR "+e.Message);}}}){IsBackground=true,Name="hmt-hdr"}.Start();
 }
}

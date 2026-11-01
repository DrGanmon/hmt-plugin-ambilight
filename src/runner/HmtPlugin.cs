using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
// hack-my-tizen plugin mode of the runner (plugin "ambilight", docs/ARCHITECTURE.md). Active when the server's
// supervisor started the process (HMT_ROOT set): settings come from the server and are written to the files the
// capture code already reads (in the plugin's data directory), the process registers with its UI description and
// webhook, sends its status as heartbeat and restarts itself (exit, the supervisor starts it again) when settings
// change or the automatic HDR selection needs another profile.
static class HmtPlugin {
 const string Stage="/home/owner/share/tmp/sdk_tools/";
 public static bool Active=>HmtClient.Active;
 static HmtClient client;
 // Capture profile files: in plugin mode in the plugin's data directory ($HMT_ROOT/data/<plugin>, SDK user), since
 // the helper's files in sdk_tools belong to another user; otherwise where the helper writes them.
 public static string Config(string name)=>Active?Path.Combine(Environment.GetEnvironmentVariable("HMT_ROOT"),"data",Environment.GetEnvironmentVariable("HMT_PLUGIN")??"ambilight",name):Stage+name;
 static readonly object Ui=new{sections=new object[]{
  new{title="HyperHDR",fields=new[]{"hyperhdr_url"},hint="WebSocket-Adresse des HyperHDR-Servers im Heimnetz, z. B. ws://192.168.1.20:8090"},
  new{title="Aufnahme",fields=new[]{"fps","capture_mode","capture_width","capture_height"},hint="Der Samsung-Treiber liefert höchstens ~20 Bilder/s; 960x540 ist die verlässliche Vollbildgröße."},
  new{title="HDR",fields=new[]{"hdr_automatic","hdr_enabled","hdr_profile"},hint="Mit Automatik wählt der Runner SDR, PQ oder HLG nach dem Signal des TV."}}};
 // Registers, writes the capture profile files and returns the HyperHDR URL.
 public static string Prepare(){
  client=new HmtClient("ambilight","runner");client.Register("1.1.0",new[]{"capture","hdr"},Ui);
  string url=client.S("hyperhdr_url");if(!System.Text.RegularExpressions.Regex.IsMatch(url,@"^ws://[0-9.]+:[0-9]+/?$"))throw new InvalidDataException("HyperHDR address not set");
  File.WriteAllText(Config("ht-capture-mode.txt"),client.I("capture_mode",1).ToString());File.WriteAllText(Config("ht-capture-fps.txt"),client.I("fps",20).ToString());
  File.WriteAllText(Config("ht-capture-size.txt"),client.I("capture_width",960)+" "+client.I("capture_height",540));
  File.WriteAllText(Config("ht-hdr-profile.txt"),client.S("hdr_profile","pq"));File.WriteAllText(Config("ht-hdr-auto.txt"),client.B("hdr_automatic")?"1":"0");
  // The HDR mode file reflects the last automatic choice; with automatic off the setting decides.
  if(!client.B("hdr_automatic"))File.WriteAllText(Config("ht-hdr-mode.txt"),client.B("hdr_enabled")?"1":"0");
  var tables=Path.Combine(Directory.GetCurrentDirectory(),"res","hdr-tables.json");if(File.Exists(tables))File.Copy(tables,Config("hdr-tables.json"),true);
  return url;
 }
 // Heartbeat with the runner's status file, settings events, and the automatic HDR selection (formerly in the
 // helper): when the TV's confirmed format needs another table, the mode files are updated and the runner stops.
 public static void Start(Func<bool> hdrEnabled,Func<string> hdrProfile,NativeHdrMonitor monitor,Action stop){
  client.StartHeartbeat(()=>{try{var s=File.ReadAllText("/tmp/hypertizen-capture-status.json");return s.Length<4000?JsonDocument.Parse(s).RootElement.Clone():(object)null;}catch(Exception){return null;}},30,stop);
  client.StartEvents((type,source,data)=>{if(type=="settings.changed"){Console.WriteLine("HMT_SETTINGS_CHANGED restart");stop();}},stop);
  if(!client.B("hdr_automatic"))return;
  new Thread(()=>{while(true){Thread.Sleep(1000);try{
   var c=monitor.Current();if(c.confirmed==null||(DateTime.UtcNow-c.sample).Duration()>TimeSpan.FromSeconds(5))continue;if(c.confirmed==true&&!c.available)continue;
   string profile=c.confirmed==true&&c.formatAvailable?c.format:"sdr";bool desired=c.confirmed==true&&(profile=="pq"||profile=="hlg")&&File.Exists(Config("hdr-tables.json"));
   if(hdrEnabled()==desired&&(!desired||hdrProfile()==profile))continue;
   File.WriteAllText(Config("ht-hdr-mode.txt"),desired?"1":"0");if(desired)File.WriteAllText(Config("ht-hdr-profile.txt"),profile);
   Console.WriteLine("HMT_HDR_SWITCH "+(desired?profile:"sdr"));stop();return;
  }catch(Exception e){Console.WriteLine("HMT_HDR_ERROR "+e.Message);}}}){IsBackground=true,Name="hmt-hdr"}.Start();
 }
}

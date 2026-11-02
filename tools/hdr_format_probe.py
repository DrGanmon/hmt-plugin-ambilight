#!/usr/bin/env python3
"""Read native HDR format, or run explicit controlled SDR/PQ/HLG playback tests.
--test-clips temporarily replaces the HyperTizen UI with an AVPlay test player.
The installed service stays active; the normal signed UI is restored in finally.
"""
import argparse,base64,html,http.server,json,os,secrets,shutil,socket,statistics,struct,subprocess,sys,threading,time,zipfile
from pathlib import Path
import sys as _sys,pathlib as _pathlib;_sys.path.insert(0,str(_pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import ROOT,settings,environment,dotnet,run,LOCAL,DIST,WORKSPACE
from tvapi import api,upload
os.umask(0o077)

def reading():
 output=api('sdk-exec',{'command':'/usr/bin/dotnet /home/owner/share/tmp/sdk_tools/HyperTizenRunner.dll hdr-probe'}).get('output','')
 for line in output.splitlines():
  try:
   result=json.loads(line)
   if result.get('typeSource')=='avoc_get_hdr_type':return result
  except (ValueError,AttributeError):pass
 raise RuntimeError('No native format result. Install the current runner first.')

def sign_player(base,url):
 cfg=settings();stage=base/'player';stage.mkdir(exist_ok=True)
 config=(ROOT/'src/diagnostics/hdr-player/config.xml').read_text().replace('<name>HyperTizen Tizen 6</name>','<name>HyperTizen HDR-Prüfung</name>').replace('<content src="index.html"/>','<tizen:privilege name="http://developer.samsung.com/privilege/avplay"/><content src="index.html"/>')
 (stage/'config.xml').write_text(config);shutil.copy2(ROOT/'src/diagnostics/hdr-player/icon.png',stage/'icon.png');shutil.copy2(ROOT/'src/diagnostics/hdr-player/index.html',stage/'index.html');(stage/'hdr-test-config.js').write_text('window.HDR_TEST_BASE='+json.dumps(url)+';\n')
 sign=cfg['signing'];env=environment();env.update({'AuthorSigningPassword':(WORKSPACE/sign['author_password_file']).read_text().strip(),'DistributorSigningPassword':(WORKSPACE/sign['ui_distributor_password_file']).read_text().strip()})
 assembly=LOCAL/'nuget/tizen.net.sdk/1.1.9/tools/netstandard1.6/Tizen.NET.Build.Tasks.dll';project=base/'sign-player.proj';dest=base/'HyperTizen-Tizen6-UI.wgt';esc=lambda x:html.escape(str(x),quote=True)
 project.write_text('<Project><UsingTask AssemblyFile="'+esc(assembly)+'" TaskName="Tizen.NET.Build.Tasks.Sign"/><Target Name="Sign"><Sign RootDir="'+esc(stage)+'" AuthorFile="'+esc(WORKSPACE/sign['author'])+'" AuthorPassword="$(AuthorSigningPassword)" DistFile="'+esc(WORKSPACE/sign['ui_distributor'])+'" DistPassword="$(DistributorSigningPassword)" OutputSignedTpk="'+esc(dest)+'"/></Target></Project>')
 run([dotnet(),'msbuild',project,'-t:Sign'],env,'sign-hdr-format-player.log');return dest

def install_ui(path):
 upload(path)
 if 'install completed' not in api('install-ui-update').get('output',''):raise RuntimeError('UI installation not confirmed')

def test_clips():
 stable=DIST/'HyperTizen-Tizen6-UI.wgt'
 with zipfile.ZipFile(stable) as z:
  if 'js/wsClient.js' not in z.namelist():raise RuntimeError('dist does not contain the normal UI; rebuild before testing')
 base=LOCAL/'hdr-format-test';base.mkdir(exist_ok=True);clips=base/'clips'
 subprocess.run([sys.executable,str(ROOT/'tools/hdr_test_clips.py'),'--output',str(clips)],check=True,capture_output=True)
 route=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);route.connect((settings()['tv_ip'],8097));local=route.getsockname()[0];route.close();prefix='/'+secrets.token_hex(12);control={'clip':'sdr','sequence':1};reports=[]
 class Handler(http.server.BaseHTTPRequestHandler):
  def do_GET(self):
   if not self.path.startswith(prefix+'/'):self.send_error(404);return
   name=self.path[len(prefix)+1:]
   if name=='command':b=json.dumps(control).encode();typ='application/json'
   elif name in ('sdr.mp4','pq.mp4','hlg.mp4'):b=(clips/name).read_bytes();typ='video/mp4'
   else:self.send_error(404);return
   self.send_response(200);self.send_header('Content-Type',typ);self.send_header('Content-Length',str(len(b)));self.send_header('Access-Control-Allow-Origin','*');self.end_headers();self.wfile.write(b)
  def do_OPTIONS(self):
   self.send_response(204);self.send_header('Access-Control-Allow-Origin','*');self.send_header('Access-Control-Allow-Headers','Content-Type');self.end_headers()
  def do_POST(self):
   if self.path!=prefix+'/report':self.send_error(404);return
   n=int(self.headers.get('Content-Length','0'))
   if n<0 or n>16384:self.send_error(413);return
   try:r=json.loads(self.rfile.read(n));r['received']=time.time();reports.append(r)
   except ValueError:self.send_error(400);return
   self.send_response(200);self.send_header('Access-Control-Allow-Origin','*');self.end_headers();self.wfile.write(b'{}')
  def log_message(self,*args):pass
 server=http.server.HTTPServer((local,0),Handler);worker=threading.Thread(target=server.serve_forever,daemon=True);worker.start();changed=False;results=[]
 try:
  signed=sign_player(base,f'http://{local}:{server.server_port}{prefix}');changed=True;install_ui(signed);api('open-ui')
  for i,name in enumerate(('sdr','pq','hlg')):
   control={'clip':name,'sequence':i+10};started=time.time();time.sleep(8)
   if not any(r.get('event')=='playing' and r.get('clip')==name and r['received']>=started for r in reports):raise RuntimeError('No confirmed playback: '+name)
   native=reading();current=api('capture/status');api('stage',{'name':'ht-dump.request.json','data':'e30='});time.sleep(.4)
   for part in ('header','y'):
    output=api('sdk-exec',{'command':'base64 /home/owner/share/tmp/sdk_tools/ht-native-'+part+'.bin'}).get('output','');(base/(name+'-'+part+'.bin')).write_bytes(base64.b64decode(output))
   w,h=struct.unpack('<2I',(base/(name+'-header.bin')).read_bytes()[:8]);y=(base/(name+'-y.bin')).read_bytes();levels=[]
   for col in range(9):
    x=(2*col+1)*w//18;row=h//2;levels.append(statistics.median(y[(row+dy)*w+x+dx] for dy in range(-2,3) for dx in range(-2,3)))
   result={'clip':name,'native':native,'resident':current.get('hdrDetection'),'capture_size':[w,h],'captured_y':levels,'source_8bit_y':[16,32,64,96,128,160,192,224,235],'active_profile':current.get('activeHdrProfile'),'active_lut_section':current.get('activeLutSection')};results.append(result);(base/'results.json').write_text(json.dumps(results,indent=2));print(json.dumps(result),flush=True)
   expected={'sdr':0,'pq':1,'hlg':2}[name]
   if native.get('returnCode')!=0 or native.get('typeReturnCode')!=0 or native.get('rawType')!=expected or native.get('format')!=name:raise RuntimeError('Unexpected native type: '+name)
   if current.get('hdrDetection',{}).get('confirmedFormat')!=name:raise RuntimeError('Resident format not confirmed: '+name)
   if current.get('hdrAutomatic') and (current.get('activeHdrProfile')!=name or current.get('activeLutSection')!={'sdr':-1,'pq':0,'hlg':1}[name]):raise RuntimeError('Wrong active profile/table: '+name)
 finally:
  control={'clip':'done','sequence':999};time.sleep(2)
  try:
   if changed:install_ui(stable)
   api('sdk-exec',{'command':'rm -f /home/owner/share/tmp/sdk_tools/ht-dump.request.json /home/owner/share/tmp/sdk_tools/ht-native-y.bin /home/owner/share/tmp/sdk_tools/ht-native-uv.bin /home/owner/share/tmp/sdk_tools/ht-native-header.bin; printf HT_PROBE_CLEANED'})
  finally:server.shutdown();server.server_close();worker.join();(base/'player-events.json').write_text(json.dumps(reports,indent=2))
 print('PASS controlled SDR/PQ/HLG native and resident format detection; normal UI restored')

if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('--test-clips',action='store_true',help='Play known test clips and temporarily replace/restore the UI');a=p.parse_args()
 if a.test_clips:test_clips()
 else:print(json.dumps(reading(),indent=2))

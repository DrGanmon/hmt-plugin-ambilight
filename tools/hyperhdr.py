#!/usr/bin/env python3
import argparse,sys,json,os,time,http.server,threading,socket,secrets,hashlib
from pathlib import Path
from urllib.parse import urlparse
import sys as _sys,pathlib as _pathlib;_sys.path.insert(0,str(_pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import ROOT,settings,PRIVATE,LOCAL
from hdr_manifest import validate
sys.path.insert(0,str(LOCAL/'python-libs'));import websocket
os.umask(0o077)
def main():
 p=argparse.ArgumentParser();p.add_argument('action',choices=['status','backup','enable-hdr','install-hdr']);p.add_argument('--server');p.add_argument('--lut-dir',type=Path,default=LOCAL/'hdr-separated-lut');a=p.parse_args();url=a.server or settings()['hyperhdr_url'];w=websocket.create_connection(url,timeout=8);counter=0
 def call(command,**kw):
  nonlocal counter;counter+=1;w.send(json.dumps({'command':command,'tan':counter,**kw}))
  while True:
   r=json.loads(w.recv())
   if r.get('tan')==counter:return r
 try:
  password=(PRIVATE/'secrets/hyperhdr-password.txt').read_text().strip();r=call('authorize',subcommand='login',password=password)
  if not r.get('success'):raise RuntimeError('HyperHDR-Anmeldung fehlgeschlagen')
  if a.action=='install-hdr':
   config=call('config',subcommand='getconfig')['info'];backup=PRIVATE/'backups/hyperhdr'/('before-hdr-lut-'+str(int(time.time()))+'.json');backup.parent.mkdir(parents=True,exist_ok=True);backup.write_text(json.dumps(config,indent=2));backup.chmod(0o600)
   lut=a.lut_dir/'lut_lin_tables.3d.zst'
   if not lut.is_file():raise RuntimeError('Zuerst tools/hdr_calibration.py build ausführen')
   meta=json.loads((a.lut_dir/'profile.json').read_text())
   if meta.get('version',0)>=3:validate(meta)
   if hashlib.sha256(lut.read_bytes()).hexdigest()!=meta['compressed_sha256']:raise RuntimeError('LUT-Prüfsumme stimmt nicht')
   host=urlparse(url).hostname;route=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);route.connect((host,19400));local=route.getsockname()[0];route.close();prefix='/'+secrets.token_hex(16)
   class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
     if self.path!=prefix+'/lut_lin_tables.3d.zst':self.send_error(404);return
     self.send_response(200);self.send_header('Content-Type','application/octet-stream');self.send_header('Content-Length',str(lut.stat().st_size));self.end_headers()
     with lut.open('rb') as source:
      while chunk:=source.read(1024*1024):self.wfile.write(chunk)
    def log_message(self,*args):pass
   server=http.server.HTTPServer((local,0),Handler);thread=threading.Thread(target=server.serve_forever,daemon=True);thread.start()
   try:
    grabber=config.get('videoGrabber',{});request={'command':'lut-install','tan':9001,'now':int(time.time()),'subcommand':'http://'+local+':'+str(server.server_port)+prefix}
    for k in ('hardware_brightness','hardware_contrast','hardware_saturation'):request[k]=grabber.get(k,0)
    w.send(json.dumps(request));w.settimeout(60)
    while True:
     r=json.loads(w.recv())
     if r.get('tan')==9001 and not r.get('success',True):raise RuntimeError(str(r.get('error','LUT request rejected')))
     if r.get('command')=='lut-install-update':
      info=r.get('info',r.get('result',{}))
      if info.get('status')!=1:raise RuntimeError('LUT-Installation fehlgeschlagen: '+str(info.get('error')))
      print('HDR-Tabellensatz installiert und neu geladen.');break
   finally:server.shutdown();server.server_close();thread.join()
   config=call('config',subcommand='getconfig')['info']
   config['flatbufServer']['enable']=True;config['flatbufServer']['hdrToneMapping']=True
   config['automaticToneMapping']['enable']=False
   if not call('config',subcommand='setconfig',config=config).get('success'):raise RuntimeError('HDR-Eingang konnte nicht aktiviert werden')
   if not call('componentstate',componentstate={'component':'HDR','state':True}).get('success'):raise RuntimeError('HDR-Aktivierung fehlgeschlagen')
  elif a.action=='enable-hdr':
   r=call('config',subcommand='getconfig')
   if not r.get('success'):raise RuntimeError('Konfiguration konnte nicht gelesen werden')
   config=r['info'];path=PRIVATE/'backups/hyperhdr'/('before-hdr-'+str(int(time.time()))+'.json');path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(config,indent=2));path.chmod(0o600)
   config['flatbufServer']['enable']=True;config['flatbufServer']['hdrToneMapping']=True
   config['automaticToneMapping']['enable']=False
   r=call('config',subcommand='setconfig',config=config)
   if not r.get('success'):raise RuntimeError('HDR-Konfiguration fehlgeschlagen')
   print('HDR-Tonemapping am FlatBuffers-Eingang aktiv; SDR-PNG-Eingang bleibt unverändert.')
  elif a.action=='backup':
   r=call('save-db')
   if not r.get('success'):raise RuntimeError('Sicherung fehlgeschlagen')
   path=PRIVATE/'backups/hyperhdr'/('backup-'+str(int(time.time()))+'.json');path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(r['info'],indent=2));path.chmod(0o600);print('Private Sicherung:',path.relative_to(ROOT))
  else:
   r=call('serverinfo')['info'];print(json.dumps({'server':url,'instances':r.get('instance'),'sources':r.get('priorities'),'components':r.get('components')},indent=2))
 finally:w.close()
if __name__=='__main__':main()

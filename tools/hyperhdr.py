#!/usr/bin/env python3
import argparse,sys,json,os,time
from urllib.parse import urlparse
from common import ROOT,settings
sys.path.insert(0,str(ROOT/'.local/python-libs'));import websocket
os.umask(0o077)
def main():
 p=argparse.ArgumentParser();p.add_argument('action',choices=['status','backup']);p.add_argument('--server');a=p.parse_args();url=a.server or settings()['hyperhdr_url'];w=websocket.create_connection(url,timeout=8);counter=0
 def call(command,**kw):
  nonlocal counter;counter+=1;w.send(json.dumps({'command':command,'tan':counter,**kw}))
  while True:
   r=json.loads(w.recv())
   if r.get('tan')==counter:return r
 try:
  password=(ROOT/'.private/secrets/hyperhdr-password.txt').read_text().strip();r=call('authorize',subcommand='login',password=password)
  if not r.get('success'):raise RuntimeError('HyperHDR-Anmeldung fehlgeschlagen')
  if a.action=='backup':
   r=call('save-db')
   if not r.get('success'):raise RuntimeError('Sicherung fehlgeschlagen')
   path=ROOT/'.private/backups/hyperhdr'/('backup-'+str(int(time.time()))+'.json');path.parent.mkdir(parents=True,exist_ok=True);path.write_text(json.dumps(r['info'],indent=2));path.chmod(0o600);print('Private Sicherung:',path.relative_to(ROOT))
  else:
   r=call('serverinfo')['info'];print(json.dumps({'server':url,'instances':r.get('instance'),'sources':r.get('priorities'),'components':r.get('components')},indent=2))
 finally:w.close()
if __name__=='__main__':main()

#!/usr/bin/env python3
"""Measure separate PQ/HLG VideoPost mappings using known HDR colour cubes.
Run with Python + numpy; building tables also needs scipy and libzstd.
Collection temporarily uses the signed AVPlay test UI and restores it afterward.
"""
import argparse,base64,ctypes,ctypes.util,hashlib,http.server,json,os,secrets,socket,statistics,struct,subprocess,sys,threading,time
from pathlib import Path
import sys as _sys,pathlib as _pathlib;_sys.path.insert(0,str(_pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import ROOT,PRIVATE,LOCAL,DIST
sys.path.insert(0,str(LOCAL/'hdr-python'))
sys.path.append(str(LOCAL/'python-libs'))
import numpy as np
PEAK=1000.;REFERENCE=203.;N=9
TO709=np.array([[1.660491,-.587641,-.072850],[-.124550,1.132900,-.008349],[-.018151,-.100579,1.118730]])

def srgb_decode(x):return np.where(x<=.04045,x/12.92,((x+.055)/1.055)**2.4)
def srgb_encode(x):
 x=np.maximum(x,0);return np.where(x<=.0031308,12.92*x,1.055*x**(1/2.4)-.055)
def pq_encode(nits):
 x=(np.maximum(nits,0)/10000)**(2610/16384);return ((3424/4096+(2413/128)*x)/(1+(2392/128)*x))**(2523/32)
def hlg_encode(nits):
 d=np.maximum(nits,0)/PEAK;luma=np.sum(d*np.array([.2627,.678,.0593]),axis=-1,keepdims=True);scene=d*np.maximum(luma,1e-12)**((1-1.2)/1.2)
 return np.where(scene<=1/12,np.sqrt(3*scene),.17883277*np.log(np.maximum(12*scene-.28466892,1e-12))+.55991073)
def target_rgb(nits):
 rgb=np.asarray(nits)@TO709.T;maximum=np.maximum(np.max(rgb,axis=-1,keepdims=True),0);out=rgb/(REFERENCE+maximum)
 grey=np.sum(np.asarray(nits)*np.array([.2627,.678,.0593]),axis=-1,keepdims=True)/(REFERENCE+maximum)
 chroma=out-grey;low=np.min(chroma,axis=-1,keepdims=True);high=np.max(chroma,axis=-1,keepdims=True)
 factor=np.minimum(1,np.minimum(grey/np.maximum(-low,1e-12),(1-grey)/np.maximum(high,1e-12)));out=grey+factor*chroma
 return np.rint(np.clip(srgb_encode(out),0,1)*255).astype('uint8')
def chart(name,index):
 if index=='check':
  rng=np.random.default_rng(41);codes=rng.uniform(.08,.94,(4,6,3));codes[0]=np.array([[.07,.07,.07],[.25,.25,.25],[.5,.5,.5],[.8,.8,.8],[.8,.25,.08],[.94,.42,.12]])
 else:
  levels=np.linspace(0,1,N);r,g=np.meshgrid(levels,levels);codes=np.stack((r,g,np.full_like(r,levels[int(index)])),-1)
 linear=srgb_decode(codes)
 if name=='hlg':
  # HLG's display OOTF depends on scene luminance. A full-blue scene
  # cannot emit the same peak luminance as full white at 1000-nit peak.
  luma=np.sum(linear*np.array([.2627,.678,.0593]),axis=-1,keepdims=True);nits=linear*luma**.2*PEAK
 else:nits=linear*PEAK
 enc=pq_encode(nits) if name=='pq' else hlg_encode(nits)
 Y=enc@np.array([.2627,.678,.0593]);Cb=(enc[...,2]-Y)/1.8814;Cr=(enc[...,0]-Y)/1.4746
 yuv=np.stack((64+876*Y,512+896*Cb,512+896*Cr),-1);return np.rint(yuv).clip(0,1023).astype('<u2'),target_rgb(nits)

def generate(base):
 clips=base/'clips';clips.mkdir(parents=True,exist_ok=True);items=[];w,h=960,540
 for fmt in ('pq','hlg'):
  for index in list(range(N))+['check']:
   name=f'{fmt}-{index}';samples,expected=chart(fmt,index);rows,cols=samples.shape[:2];namepath=clips/(name+'.mp4')
   if not namepath.exists():
    pixels=samples[np.minimum(np.arange(h)*rows//h,rows-1)[:,None],np.minimum(np.arange(w)*cols//w,cols-1)[None,:]]
    raw=clips/(name+'.yuv');raw.write_bytes(pixels[...,0].tobytes()+pixels[::2,::2,1].tobytes()+pixels[::2,::2,2].tobytes())
    params='lossless=1:pools=1:frame-threads=1:log-level=error:colorprim=9:transfer='+('16' if fmt=='pq' else '18')+':colormatrix=9:range=limited'
    if fmt=='pq':params+=':master-display=G(8500,39850)B(6550,2300)R(35400,14600)WP(15635,16450)L(10000000,1):max-cll=1000,400'
    subprocess.run(['ffmpeg','-v','error','-y','-stream_loop','-1','-f','rawvideo','-pixel_format','yuv420p10le','-video_size',f'{w}x{h}','-framerate','5','-i',str(raw),'-t','10','-an','-c:v','libx265','-preset','ultrafast','-x265-params',params,'-tag:v','hvc1','-movflags','+faststart',str(namepath)],check=True,capture_output=True);raw.unlink()
   meta=json.loads(subprocess.check_output(['ffprobe','-v','error','-select_streams','v:0','-show_entries','stream=color_transfer,color_primaries','-of','json',str(namepath)]))['streams'][0]
   assert meta['color_transfer']==('smpte2084' if fmt=='pq' else 'arib-std-b67') and meta['color_primaries']=='bt2020'
   items.append({'name':name,'format':fmt,'rows':rows,'cols':cols,'validation':index=='check','source_yuv10':samples.tolist(),'target_rgb':expected.tolist()})
 (base/'charts.json').write_text(json.dumps(items));return items

def collect(base,formats=("pq","hlg"),validate_only=False):
 from hdr_format_probe import sign_player,install_ui
 from tvapi import api
 stable=DIST/'HyperTizen-Tizen6-UI.wgt';assert stable.is_file();items=[r for r in generate(base) if r['format'] in formats and (r['validation'] or not validate_only)];control={'clip':items[0]['name'],'sequence':1};reports=[]
 from common import settings
 route=socket.socket(socket.AF_INET,socket.SOCK_DGRAM);route.connect((settings()['tv_ip'],8097));ip=route.getsockname()[0];route.close();prefix='/'+secrets.token_hex(12)
 allowed={i['name']+'.mp4' for i in items}
 class Handler(http.server.BaseHTTPRequestHandler):
  def do_GET(self):
   if not self.path.startswith(prefix+'/'):self.send_error(404);return
   name=self.path[len(prefix)+1:]
   if name=='command':data=json.dumps(control).encode();typ='application/json'
   elif name in allowed:data=(base/'clips'/name).read_bytes();typ='video/mp4'
   else:self.send_error(404);return
   self.send_response(200);self.send_header('Content-Type',typ);self.send_header('Content-Length',str(len(data)));self.send_header('Access-Control-Allow-Origin','*');self.end_headers();self.wfile.write(data)
  def do_OPTIONS(self):
   self.send_response(204);self.send_header('Access-Control-Allow-Origin','*');self.send_header('Access-Control-Allow-Headers','Content-Type');self.end_headers()
  def do_POST(self):
   n=int(self.headers.get('Content-Length','0'))
   if self.path!=prefix+'/report' or not 0<=n<=16384:self.send_error(400);return
   try:r=json.loads(self.rfile.read(n));r['received']=time.time();reports.append(r)
   except ValueError:self.send_error(400);return
   self.send_response(200);self.send_header('Access-Control-Allow-Origin','*');self.end_headers()
  def log_message(self,*args):pass
 server=http.server.HTTPServer((ip,0),Handler);thread=threading.Thread(target=server.serve_forever,daemon=True);thread.start();changed=False;measurements=[r for r in json.loads((base/'measurements.json').read_text()) if r['format'] not in formats] if (base/'measurements.json').exists() else []
 try:
  signed=sign_player(base,f'http://{ip}:{server.server_port}{prefix}');changed=True;install_ui(signed);api('open-ui')
  for i,item in enumerate(items):
   control={'clip':item['name'],'sequence':i+20};start=time.time()
   while not any(r.get('event')=='playing' and r.get('clip')==item['name'] and r['received']>start for r in reports):
    if time.time()-start>14:raise RuntimeError('No confirmed playback: '+item['name'])
    time.sleep(.2)
   time.sleep(max(1.0,5.5-(time.time()-start)));state=api('capture/status')['hdrDetection']
   if state.get('rawType')!={'pq':1,'hlg':2}[item['format']]:time.sleep(1);state=api('capture/status')['hdrDetection']
   assert state['rawType']=={'pq':1,'hlg':2}[item['format']],state
   api('stage',{'name':'ht-dump.request.json','data':'e30='});time.sleep(.4);planes={}
   for part in ('header','y','uv'):
    out=api('sdk-exec',{'command':'base64 /home/owner/share/tmp/sdk_tools/ht-native-'+part+'.bin'}).get('output','');planes[part]=base64.b64decode(out)
   w,h=struct.unpack('<2I',planes['header'][:8]);samples=[]
   for row in range(item['rows']):
    for col in range(item['cols']):
     x=int((col+.5)*w/item['cols'])&~1;y=int((row+.5)*h/item['rows']);values=[[],[],[]]
     for dy in range(-3,4):
      for dx in range(-3,4):
       ci=((y+dy)//2)*w+((x+dx)&~1);values[0].append(planes['y'][(y+dy)*w+x+dx]);values[1].append(planes['uv'][ci]);values[2].append(planes['uv'][ci+1])
     samples.append([round(statistics.median(v)) for v in values])
   result={**item,'capture_yuv':samples,'raw_type':state['rawType']}
   if validate_only:
    from PIL import Image
    from common import settings
    import websocket,io,mmap
    ws=websocket.create_connection(settings()['hyperhdr_url'],timeout=10);counter=0
    def call(command,**kw):
     nonlocal counter;counter+=1;ws.send(json.dumps(dict(command=command,tan=counter,**kw)))
     while True:
      response=ws.recv()
      if isinstance(response,str):
       r=json.loads(response)
       if r.get('tan')==counter:return r
    assert call('authorize',subcommand='login',password=(PRIVATE/'secrets/hyperhdr-password.txt').read_text().strip())['success']
    call('ledcolors',subcommand='imagestream-start');images=[]
    while len(images)<6:
     r=ws.recv()
     if isinstance(r,bytes):images.append(r)
    ws.close();(base/(item['format']+'-live.jpg')).write_bytes(images[-1]);im=Image.open(io.BytesIO(images[-1])).convert('RGB');actual=[]
    for row in range(item['rows']):
     for col in range(item['cols']):
      x=int((col+.5)*im.width/item['cols']);y=int((row+.5)*im.height/item['rows']);pix=[im.getpixel((x+dx,y+dy)) for dx in (-1,0,1) for dy in (-1,0,1)];actual.append(np.median(pix,axis=0))
    status=api('capture/status');section=0 if item['format']=='pq' else 1;assert status['activeHdrProfile']==item['format'] and status['activeLutSection']==section,status
    predicted=[]
    with (LOCAL/'hdr-separated-lut/lut_lin_tables.3d').open('rb') as source:
     lut=mmap.mmap(source.fileno(),0,access=mmap.ACCESS_READ)
     for Y,U,V in samples:
      at=(section*256**3+Y+(U<<8)+(V<<16))*3;predicted.append(list(lut[at:at+3]))
     lut.close()
    difference=np.abs(np.asarray(actual)-np.asarray(predicted));result.update(active_profile=status['activeHdrProfile'],active_lut_section=section,table_set=status['hdrTableSet'],received_rgb=np.asarray(actual).tolist(),predicted_rgb=predicted,wire_mae=float(difference.mean()),wire_max=float(difference.max()))
    assert difference.mean()<=4 and difference.max()<=20,('Server did not apply expected table',result['wire_mae'],result['wire_max'])
    print('Verified server table',item['format'],'section',section,'mean wire difference',result['wire_mae'],flush=True)
   measurements.append(result);(base/('live-validation.pending.json' if validate_only else 'measurements.pending.json')).write_text(json.dumps(measurements));print('Measured',item['name'],len(samples),'patches',flush=True)
  (base/('live-validation.pending.json' if validate_only else 'measurements.pending.json')).replace(base/('live-validation.json' if validate_only else 'measurements.json'))
 finally:
  control={'clip':'done','sequence':999};time.sleep(2)
  try:
   if changed:install_ui(stable)
   api('sdk-exec',{'command':'rm -f /home/owner/share/tmp/sdk_tools/ht-dump.request.json /home/owner/share/tmp/sdk_tools/ht-native-y.bin /home/owner/share/tmp/sdk_tools/ht-native-uv.bin /home/owner/share/tmp/sdk_tools/ht-native-header.bin; printf HT_CALIBRATION_CLEANED'})
  finally:server.shutdown();server.server_close();thread.join();(base/'events.json').write_text(json.dumps(reports))

def interpolator(data,fmt):
 from scipy.interpolate import LinearNDInterpolator
 from scipy.spatial import cKDTree
 rows=[r for r in data if r['format']==fmt and not r['validation']];x=np.concatenate([np.asarray(r['capture_yuv']) for r in rows]);z=np.concatenate([np.asarray(r['target_rgb']).reshape(-1,3) for r in rows]);unique,inverse=np.unique(x,axis=0,return_inverse=True);sums=np.zeros((len(unique),3));np.add.at(sums,inverse,z);counts=np.bincount(inverse);averages=sums/counts[:,None];averages[np.all(unique==[0,128,128],axis=1)]=0
 linear=LinearNDInterpolator(unique,averages,fill_value=np.nan);tree=cKDTree(unique)
 def apply(q):
  value=linear(q);bad=np.isnan(value).any(axis=-1)
  if np.any(bad):value[bad]=averages[tree.query(q[bad])[1]]
  return np.rint(value.clip(0,255)).astype('uint8')
 return apply,{'samples':len(x),'unique_samples':len(unique),'duplicates':int(len(x)-len(unique))}

def build(base,out):
 from build_hdr_lut import compress_lut
 data=json.loads((base/'measurements.json').read_text());out.mkdir(parents=True,exist_ok=True);fns={};stats={}
 for fmt in ('pq','hlg'):
  fn,stats[fmt]=interpolator(data,fmt);fns[fmt]=fn;checks=[r for r in data if r['format']==fmt and r['validation']];assert len(checks)==1
  expected=np.asarray(checks[0]['target_rgb']).reshape(-1,3);actual=fn(np.asarray(checks[0]['capture_yuv']));errors=np.abs(actual.astype(float)-expected);stats[fmt].update(validation_mae=float(errors.mean()),validation_max=float(errors.max()),validation_p95=float(np.percentile(errors,95)),validation_actual=actual.tolist(),validation_expected=expected.tolist());print(fmt,stats[fmt]['validation_mae'],stats[fmt]['validation_max'],flush=True)
 (out/'validation.json').write_text(json.dumps(stats,indent=2))
 if any(s['validation_mae']>8 or s['validation_p95']>25 for s in stats.values()):raise RuntimeError('Independent validation exceeds mean 8 or 95th-percentile 25 /255; not publishing tables')
 raw=out/'lut_lin_tables.3d';table=np.memmap(raw,mode='w+',dtype='uint8',shape=(3,256,256,256,3));yy,uu=np.meshgrid(np.arange(256),np.arange(256));Y=np.maximum(yy-16,0)/219;U=(uu-128)/224
 for v in range(256):
  q=np.stack((yy,uu,np.full_like(yy,v)),-1).reshape(-1,3);table[0,v]=fns['pq'](q).reshape(256,256,3);table[1,v]=fns['hlg'](q).reshape(256,256,3);V=(v-128)/224
  rgb=np.stack((Y+1.5748*V,Y-.1873*U-.4681*V,Y+1.8556*U),-1);table[2,v]=np.rint(rgb.clip(0,1)*255).astype('uint8')
  if v%32==0:print('LUT plane',v,'/256',flush=True)
 table.flush();del table
 meta={'profile':'Measured Samsung VideoPost PQ and HLG','version':3,'reference_nits':REFERENCE,'source_peak_nits':PEAK,'sections':{'pq':0,'hlg':1,'sdr_yuv':2},'pq_carrier':'RawImage YUV444 coordinates','hlg_carrier':'NV12','measurement_sha256':hashlib.sha256((base/'measurements.json').read_bytes()).hexdigest(),'validation':{k:{x:y for x,y in s.items() if not x.startswith('validation_a') and not x.startswith('validation_e')} for k,s in stats.items()}}
 compress_lut(raw,out,meta)

if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('action',choices=['generate','collect','build','validate-live']);p.add_argument('--base',type=Path,default=LOCAL/'hdr-calibration');p.add_argument('--formats',nargs='+',choices=['pq','hlg'],default=['pq','hlg']);p.add_argument('--output',type=Path,default=LOCAL/'hdr-separated-lut');a=p.parse_args();a.base.mkdir(parents=True,exist_ok=True)
 if a.action=='generate':generate(a.base)
 elif a.action in ('collect','validate-live'):collect(a.base,a.formats,a.action=='validate-live')
 else:build(a.base,a.output)

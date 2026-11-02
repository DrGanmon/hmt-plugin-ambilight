#!/usr/bin/env python3
import array,pathlib,subprocess,json
import sys as _sys,pathlib as _pathlib;_sys.path.insert(0,str(_pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import ROOT,LOCAL
import argparse
p=argparse.ArgumentParser(description='Generate known 10-bit SDR/PQ/HLG identification clips, not a display calibration.');p.add_argument('--output',type=pathlib.Path,default=LOCAL/'hdr-format-test/clips');a=p.parse_args();base=a.output;base.mkdir(parents=True,exist_ok=True);w,h=960,540
levels=[64,128,256,384,512,640,768,896,940];y=array.array('H',(levels[min(8,x*9//w)] for row in range(h) for x in range(w)));uv=array.array('H',[512])*(w*h//2);(base/'gray.yuv').write_bytes(y.tobytes()+uv.tobytes())
for name,prim,trc,matrix in [('sdr','bt709','bt709','bt709'),('pq','bt2020','smpte2084','bt2020nc'),('hlg','bt2020','arib-std-b67','bt2020nc')]:
 args=['ffmpeg','-v','error','-y','-stream_loop','-1','-f','rawvideo','-pixel_format','yuv420p10le','-video_size',f'{w}x{h}','-framerate','25','-i',str(base/'gray.yuv'),'-t','15','-an','-c:v','libx265','-preset','ultrafast','-x265-params','lossless=1:pools=1:frame-threads=1:log-level=error:colorprim='+('1' if name=='sdr' else '9')+':transfer='+str({'sdr':1,'pq':16,'hlg':18}[name])+':colormatrix='+('1' if name=='sdr' else '9')+':range=limited'+(':master-display=G(8500,39850)B(6550,2300)R(35400,14600)WP(15635,16450)L(10000000,1):max-cll=1000,400' if name=='pq' else ''),'-tag:v','hvc1','-color_primaries',prim,'-color_trc',trc,'-colorspace',matrix,'-color_range','tv','-movflags','+faststart',str(base/(name+'.mp4'))]
 subprocess.run(args,check=True,stderr=subprocess.PIPE)
 r=subprocess.check_output(['ffprobe','-v','error','-select_streams','v:0','-show_entries','stream=codec_name,pix_fmt,color_range,color_space,color_transfer,color_primaries','-of','json',str(base/(name+'.mp4'))]);info=json.loads(r)['streams'][0];assert info.get('color_transfer')==trc and info.get('color_primaries')==prim,(name,info);print(name,json.dumps(info))

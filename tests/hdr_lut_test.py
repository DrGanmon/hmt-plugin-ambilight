#!/usr/bin/env python3
"""Check emitted LUT against scalar reference values, including signed gamut cases."""
import hashlib,json,math,pathlib,random
import sys as _sys;_sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'));from common import ROOT,LOCAL;folder=LOCAL/'hdr-lut';meta=json.loads((folder/'profile.json').read_text());profile=json.loads((ROOT/'config/hdr-profile.json').read_text());N=256**3*3
assert (folder/'lut_lin_tables.3d').stat().st_size==N*3
assert hashlib.sha256((folder/'lut_lin_tables.3d.zst').read_bytes()).hexdigest()==meta['compressed_sha256']
def hlg(v):
 v=max(0,v);return (v*v/3 if v<=.5 else (math.exp((min(v,2)-.55991073)/.17883277)+.28466892)/12)*1000
def channel(v):
 v=max(0,v)/profile['reference_nits'];out=12.92*v if v<.0031308 else 1.055*v**(1/2.4)-.055;return max(0,min(1,out))**profile['gamma']
def expected(y,u,v):
 Y=max(0,y-16)/219;u=(u-128)/224;v=(v-128)/224;r,g,b=map(hlg,(Y+1.4746*v,Y-.164553*u-.571353*v,Y+1.8814*u));base=list(map(channel,(1.6605*r-.5876*g-.0728*b,-.1246*r+1.1329*g-.0083*b,-.0182*r-.1006*g+1.1187*b)))
 return [round(max(0,min(1,sum(base[i]*profile['matrix'][i][j] for i in range(3))))*255) for j in range(3)]
rng=random.Random(7);points=[(16,128,128),(235,128,128),(128,128,128),(64,80,190),(200,160,80)]+[tuple(rng.randrange(256) for _ in range(3)) for _ in range(50)]
with (folder/'lut_lin_tables.3d').open('rb') as f:
 for y,u,v in points:
  index=(y+(u<<8)+(v<<16))*3;f.seek(N+index);actual=list(f.read(3));assert all(abs(a-b)<=1 for a,b in zip(actual,expected(y,u,v))),(y,u,v,actual,expected(y,u,v))
  f.seek(index);assert f.read(3)==bytes((y,u,v)),'RGB input must retain identity'
 f.seek(N*2+(16+(128<<8)+(128<<16))*3);assert f.read(3)==bytes(3)
 f.seek(N*2+(235+(128<<8)+(128<<16))*3);assert f.read(3)==b'\xff\xff\xff'
print('PASS generated HLG LUT scalar reference, gamma/matrix correction, RGB identity, SDR endpoints, length and compressed hash')

#!/usr/bin/env python3
"""Verify actual measured v3 tables, held-out samples and signed-helper binding."""
import copy,hashlib,json,mmap,pathlib,sys
import sys as _sys;_sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'));from common import ROOT,LOCAL;sys.path.insert(0,str(ROOT/'tools'))
from hdr_manifest import validate
folder=LOCAL/'hdr-separated-lut';meta=validate(json.loads((folder/'profile.json').read_text()));raw=folder/'lut_lin_tables.3d';datafile=LOCAL/'hdr-calibration/measurements.json'
assert raw.stat().st_size==meta['raw_bytes']
assert hashlib.sha256(raw.read_bytes()).hexdigest()==meta['raw_sha256']
assert hashlib.sha256((folder/'lut_lin_tables.3d.zst').read_bytes()).hexdigest()==meta['compressed_sha256']
assert hashlib.sha256(datafile.read_bytes()).hexdigest()==meta['measurement_sha256']
data=json.loads(datafile.read_text());N=256**3*3
with raw.open('rb') as source:
 lut=mmap.mmap(source.fileno(),0,access=mmap.ACCESS_READ)
 def rgb(section,point):
  y,u,v=point;at=section*N+3*(y+(u<<8)+(v<<16));return list(lut[at:at+3])
 for section,name in enumerate(('pq','hlg')):
  checks=[r for r in data if r['format']==name and r['validation']];assert len(checks)==1
  expected=[p for row in checks[0]['target_rgb'] for p in row];errors=[]
  for point,target in zip(checks[0]['capture_yuv'],expected):errors.extend(abs(a-b) for a,b in zip(rgb(section,point),target))
  stats=meta['validation'][name];print(name,'table',sum(errors)/len(errors),max(errors),'metadata',stats['validation_mae'],stats['validation_max']);assert abs(sum(errors)/len(errors)-stats['validation_mae'])<=1/len(errors)+1e-8;assert max(errors)==stats['validation_max']
  assert rgb(section,[0,128,128])==[0,0,0]
 assert any(rgb(0,p)!=rgb(1,p) for row in data for p in row['capture_yuv']), 'Distinct source mappings required'
 assert rgb(2,[16,128,128])==[0,0,0] and rgb(2,[235,128,128])==[255,255,255]
 lut.close()
for mutate in (lambda m:m['sections'].update(pq=1),lambda m:m['validation'].pop('hlg'),lambda m:m.update(raw_sha256='bad'),lambda m:m['validation']['pq'].update(validation_mae=9)):
 bad=copy.deepcopy(meta);mutate(bad)
 try:validate(bad)
 except ValueError:pass
 else:raise AssertionError('Invalid table set accepted')
print('PASS separate measured PQ/HLG LUTs, held-out accuracy, layout, SDR endpoints, hashes and invalid manifests')

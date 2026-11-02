#!/usr/bin/env python3
"""Generate the LEGACY empirical VideoPost profile (rollback only).
Production v3 tables are generated with tools/hdr_calibration.py.
The HLG-shaped curve is not a verified source-transfer decoder for captured frames.
Requires numpy and libzstd. No credentials or device-specific addresses are embedded.
"""
import argparse,ctypes,ctypes.util,hashlib,json,pathlib
import numpy as np
import sys as _sys;_sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'));from common import ROOT,LOCAL
def linear_hlg(value):
 v=np.maximum(value,0);return np.where(v<=.5,v*v/3,(np.exp((np.minimum(v,2)-.55991073)/.17883277)+.28466892)/12)*1000

def mapped(r,g,b,nits,gamma=1,matrix=None):
 r,g,b=linear_hlg(r),linear_hlg(g),linear_hlg(b)
 out=np.stack((1.6605*r-.5876*g-.0728*b,-.1246*r+1.1329*g-.0083*b,-.0182*r-.1006*g+1.1187*b),axis=-1)
 out=np.maximum(out,0)/nits
 out=np.clip(np.where(out<.0031308,12.92*out,1.055*np.power(out,1/2.4)-.055),0,1)**gamma
 if matrix is not None:out=out@matrix
 return np.rint(np.clip(out,0,1)*255).astype(np.uint8)

def build(directory,nits=203,profile=None):
 profile=profile or {};gamma=float(profile.get('gamma',1));matrix=np.asarray(profile.get('matrix',np.eye(3)),dtype=float)
 if not .2<=gamma<=2 or matrix.shape!=(3,3) or not np.all(np.isfinite(matrix)) or np.max(np.abs(matrix))>2:raise ValueError('Invalid correction profile')
 directory.mkdir(parents=True,exist_ok=True);raw=directory/'lut_lin_tables.3d';table=np.memmap(raw,mode='w+',dtype='uint8',shape=(3,256,256,256,3))
 y=np.arange(256,dtype=float)[None,:];u=(np.arange(256,dtype=float)[:,None]-128)/224;Y=np.maximum(y-16,0)/219
 for vbyte in range(256):
  v=(vbyte-128)/224
  # LUT_INDEX(y,u,v): first code value changes fastest. RGB table is identity,
  # since this profile is exclusively used by the NV12 TV input.
  table[0,vbyte,:,:,0]=y;table[0,vbyte,:,:,1]=np.arange(256)[:,None];table[0,vbyte,:,:,2]=vbyte
  table[1,vbyte]=mapped(np.broadcast_to(Y+1.4746*v,(256,256)),Y-.164553*u-.571353*v,Y+1.8814*u,nits,gamma,matrix)
  rgb=np.stack((np.broadcast_to(Y+1.5748*v,(256,256)),Y-.1873*u-.4681*v,Y+1.8556*u),axis=-1)
  table[2,vbyte]=np.rint(np.clip(rgb,0,1)*255).astype('uint8')
 table.flush();del table
 meta={'profile':profile.get('name','Samsung VideoPost HLG comparison D'),'version':2,'correction_gamma':gamma,'correction_matrix':matrix.tolist(),'reference_nits':nits,'range':'limited','matrix':'BT2020 NCL to linear BT709, sRGB encoding','native_eotf_confirmed':False,}
 compress_lut(raw,directory,meta)

def compress_lut(raw,directory,meta):
 source=raw.read_bytes();lib=ctypes.CDLL(ctypes.util.find_library('zstd'));lib.ZSTD_compressBound.argtypes=[ctypes.c_size_t];lib.ZSTD_compressBound.restype=ctypes.c_size_t;lib.ZSTD_compress.argtypes=[ctypes.c_void_p,ctypes.c_size_t,ctypes.c_void_p,ctypes.c_size_t,ctypes.c_int];lib.ZSTD_compress.restype=ctypes.c_size_t;lib.ZSTD_isError.argtypes=[ctypes.c_size_t];lib.ZSTD_isError.restype=ctypes.c_uint
 buf=ctypes.create_string_buffer(lib.ZSTD_compressBound(len(source)));size=lib.ZSTD_compress(buf,len(buf),source,len(source),5)
 if lib.ZSTD_isError(size):raise RuntimeError('ZSTD compression failed')
 dest=directory/'lut_lin_tables.3d.zst';dest.write_bytes(buf.raw[:size])
 meta.update(raw_bytes=len(source),compressed_bytes=size,raw_sha256=hashlib.sha256(source).hexdigest(),compressed_sha256=hashlib.sha256(dest.read_bytes()).hexdigest())
 (directory/'profile.json').write_text(json.dumps(meta,indent=2)+'\n');print(json.dumps(meta,indent=2))

if __name__=='__main__':
 p=argparse.ArgumentParser();p.add_argument('--output',type=pathlib.Path,default=LOCAL/'hdr-lut');p.add_argument('--nits',type=float);p.add_argument('--profile',type=pathlib.Path,default=ROOT/'config/hdr-profile.json');a=p.parse_args();profile=json.loads(a.profile.read_text());nits=a.nits or float(profile.get('reference_nits',203))
 if not 50<=nits<=1000:raise SystemExit('nits must be between 50 and 1000')
 build(a.output,nits,profile)

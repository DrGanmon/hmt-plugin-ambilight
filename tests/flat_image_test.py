#!/usr/bin/env python3
"""Validate the actual C# wire output. Optional live parser check at idle priority 201."""
import argparse,os,pathlib,socket,struct,subprocess,tempfile
import sys as _sys;_sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'));from common import ROOT,LOCAL
def table(b,p):
 vt=p-struct.unpack_from('<i',b,p)[0];size=struct.unpack_from('<H',b,vt)[0]
 def field(slot):
  offset=struct.unpack_from('<H',b,vt+4+slot*2)[0] if 4+slot*2<size else 0
  return p+offset if offset else None
 return field
def target(b,p):return p+struct.unpack_from('<I',b,p)[0]
def vector(b,p):
 start=target(b,p);n=struct.unpack_from('<I',b,start)[0];return b[start+4:start+4+n]
def exact(s,n):
 b=b''
 while len(b)<n:
  x=s.recv(n-len(b));assert x,'unexpected EOF';b+=x
 return b
p=argparse.ArgumentParser();p.add_argument('--server');args=p.parse_args()
with tempfile.TemporaryDirectory() as tmp:
 base=pathlib.Path(tmp)/'frame'
 subprocess.run([str(LOCAL/'toolchain/dotnet/dotnet'),str(LOCAL/'build/runner/HyperTizenRunner.dll'),'flat-test',str(base)],env={**os.environ,'DOTNET_ROLL_FORWARD':'Major'},check=True,capture_output=True)
 packets=[base.with_suffix('.'+suffix).read_bytes() for suffix in ('register','nv12','pq')]
 for data,kind in zip(packets,(4,2)):
  root=table(data,struct.unpack_from('<I',data)[0]);assert data[root(0)]==kind
 reg=table(packets[0],target(packets[0],table(packets[0],struct.unpack_from('<I',packets[0])[0])(1)))
 assert struct.unpack_from('<i',packets[0],reg(1))[0]==201;assert vector(packets[0],reg(0))==b'HyperTizen-test'
 data=packets[1];root=table(data,struct.unpack_from('<I',data)[0]);image=table(data,target(data,root(1)));assert data[image(0)]==2
 nv12=table(data,target(data,image(1)));assert struct.unpack_from('<i',data,nv12(2))[0]==128;assert struct.unpack_from('<i',data,nv12(3))[0]==72
 assert vector(data,nv12(0))==bytes([64])*9216;assert vector(data,nv12(1))==bytes([128])*4608
 data=packets[2];root=table(data,struct.unpack_from('<I',data)[0]);image=table(data,target(data,root(1)));assert data[image(0)]==1
 raw=table(data,target(data,image(1)));assert struct.unpack_from('<i',data,raw(1))[0]==128;assert struct.unpack_from('<i',data,raw(2))[0]==72
 assert vector(data,raw(0))==bytes([64,128,128])*9216,'PQ RawImage must carry exact YUV coordinates'
 if args.server:
  with socket.create_connection((args.server,19400),5) as s:
   s.settimeout(5)
   for b in packets:
    s.sendall(struct.pack('!I',len(b))+b);r=exact(s,struct.unpack('!I',exact(s,4))[0]);reply=table(r,struct.unpack_from('<I',r)[0]);field=reply(0)
    assert field is None or struct.unpack_from('<I',r,field)[0]==0,'HyperHDR returned an error'
 print('PASS C# FlatBuffers union fields, forward offsets, NV12 dimensions, strides and plane bytes'+('; live HyperHDR parser accepted both packets' if args.server else ''))

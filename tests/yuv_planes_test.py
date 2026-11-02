#!/usr/bin/env python3
"""The same two color bars in 420/422 must render identically in RGB and NV12."""
import os,pathlib,subprocess,tempfile
import sys as _sys;_sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'));from common import ROOT,LOCAL
with tempfile.TemporaryDirectory() as tmp:
 base=pathlib.Path(tmp)/'bars'
 subprocess.run([str(LOCAL/'toolchain/dotnet/dotnet'),str(LOCAL/'build/runner/HyperTizenRunner.dll'),'yuv-test',str(base)],env={**os.environ,'DOTNET_ROLL_FORWARD':'Major'},check=True,capture_output=True)
 for suffix,size in [('rgb',64*36*3),('nv12',256*72)]:
  a=pathlib.Path(str(base)+'.0.'+suffix).read_bytes();b=pathlib.Path(str(base)+'.1.'+suffix).read_bytes()
  assert len(a)==len(b)==size;assert a==b,'different source subsampling must not move color bars'
  assert a[:size//2]!=a[size//2:],'test must contain two distinct color bars'
 print('PASS equivalent 420/422 color bars preserve vertical color position in RGB and full-frame NV12')

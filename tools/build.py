#!/usr/bin/env python3
"""Builds the hack-my-tizen plugin package "ambilight" (docs/ARCHITECTURE.md of hack-my-tizen-server).

  python3 tools/build.py

Compiles the runner, assembles local/plugin-src/ambilight/ (plugin.json, bin/, res/ with the HDR tables when
local/hdr-separated-lut/ holds them) and signs local/plugins/ambilight-<version>.hmtp with sdk/tools/build_plugin.py.
"""
import json,shutil,hashlib
import sys as _sys,pathlib as _pathlib;_sys.path.insert(0,str(_pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import ROOT,dotnet,environment,run,LOCAL,NUGET_CONFIG
from build_plugin import build,verify
from hdr_manifest import validate
def compile(project,name):
 out=LOCAL/'build'/name
 run([dotnet(),'build',ROOT/project,'-c','Release','-o',out,'--disable-build-servers','-p:RestoreConfigFile='+str(NUGET_CONFIG)],environment(),'build-'+name+'.log')
 return out
def main():
 dst=LOCAL/'plugin-src/ambilight'
 if dst.exists():shutil.rmtree(dst)
 (dst/'bin').mkdir(parents=True);shutil.copy2(ROOT/'plugin.json',dst/'plugin.json')
 # The repository's license (and notice) and the SDK's license (compiled in) travel with the package.
 for n in ['LICENSE','NOTICE']:
  if (ROOT/n).exists():shutil.copy2(ROOT/n,dst/n)
 shutil.copy2(ROOT/'sdk/LICENSE',dst/'LICENSE-hmt-sdk')
 out=compile('src/runner/HyperTizenRunner.csproj','runner')
 for n in ['HyperTizenRunner.dll','HyperTizenRunner.deps.json','HyperTizenRunner.runtimeconfig.json']:shutil.copy2(out/n,dst/'bin'/n)
 manifest=LOCAL/'hdr-separated-lut/profile.json'
 if manifest.exists():
  m=json.loads(manifest.read_text());validate(m)
  if hashlib.sha256((manifest.parent/'lut_lin_tables.3d').read_bytes()).hexdigest()!=m['raw_sha256']:raise ValueError('HDR table hash differs from manifest')
  (dst/'res').mkdir();shutil.copy2(manifest,dst/'res/hdr-tables.json')
 verify(build(dst))
if __name__=='__main__':main()

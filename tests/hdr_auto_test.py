#!/usr/bin/env python3
import os,pathlib,subprocess
import sys;sys.path.insert(0,str(pathlib.Path(__file__).resolve().parents[1]/'sdk/tools'))
from common import LOCAL
r=subprocess.run([str(LOCAL/'toolchain/dotnet/dotnet'),str(LOCAL/'build/runner/HyperTizenRunner.dll'),'hdr-state-test'],env={**os.environ,'DOTNET_ROLL_FORWARD':'Major'},check=True,capture_output=True,text=True)
print(r.stdout.strip())

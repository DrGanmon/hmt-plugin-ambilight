#!/usr/bin/env python3
import os,pathlib,subprocess
root=pathlib.Path(__file__).resolve().parents[1]
r=subprocess.run([str(root/'.local/toolchain/dotnet/dotnet'),str(root/'.local/build/runner/HyperTizenRunner.dll'),'hdr-state-test'],env={**os.environ,'DOTNET_ROLL_FORWARD':'Major'},check=True,capture_output=True,text=True)
print(r.stdout.strip())

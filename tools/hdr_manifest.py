"""Validate the table layout shared by the signed helper and HyperHDR installer."""
import re

def validate(meta):
 if meta.get('version')!=3 or meta.get('sections')!={'pq':0,'hlg':1,'sdr_yuv':2}:raise ValueError('Separate PQ/HLG table set v3 required')
 if meta.get('raw_bytes')!=3*256**3*3:raise ValueError('Invalid HDR LUT size')
 for key in ('raw_sha256','compressed_sha256','measurement_sha256'):
  if not re.fullmatch('[0-9a-f]{64}',meta.get(key,'')):raise ValueError('Invalid HDR manifest hash: '+key)
 checks=meta.get('validation',{})
 if set(checks)!={'pq','hlg'}:raise ValueError('Both HDR formats must be validated')
 for result in checks.values():
  if not 0<=result.get('validation_mae',999)<=8 or not 0<=result.get('validation_p95',999)<=25:raise ValueError('HDR validation limits exceeded')
 return meta

#!/usr/bin/env python3
"""Offline ARM/Thumb ELF inspection; never executes or modifies the input binary.
Requires pyelftools and capstone. Reports belong in ignored local storage.
"""
import argparse,struct,re
from pathlib import Path
from elftools.elf.elffile import ELFFile
from capstone import Cs,CS_ARCH_ARM,CS_MODE_ARM,CS_MODE_THUMB
from capstone.arm import ARM_OP_IMM,ARM_OP_MEM,ARM_OP_REG,ARM_REG_PC

def inspect(path,include_unwind=False,function_pattern=None):
 with path.open('rb') as f:
  e=ELFFile(f)
  if e['e_machine']!='EM_ARM' or e.elfclass!=32 or not e.little_endian:raise ValueError('Expected little-endian ARM32 ELF')
  sections=list(e.iter_sections());dyn=e.get_section_by_name('.dynsym');symbols=list(dyn.iter_symbols()) if dyn else []
  labels={s['st_value']&~1:s.name for s in symbols if s['st_value']}
  plt=e.get_section_by_name('.plt');rel=e.get_section_by_name('.rel.plt')
  if plt and rel:
   relocations={r['r_offset']:dyn.get_symbol(r['r_info_sym']).name for r in rel.iter_relocations()}
   raw=plt.data()
   def immediate(word):
    value=word&255;rotation=((word>>8)&15)*2
    return ((value>>rotation)|(value<<(32-rotation)))&0xffffffff if rotation else value
   # Map through the actual GOT address: Thumb veneers can change entry size.
   for offset in range(0,len(raw)-11,4):
    a,b,c=struct.unpack_from('<3I',raw,offset)
    if a&0xfffff000==0xe28fc000 and b&0xfffff000==0xe28cc000 and c&0xfffff000==0xe5bcf000:
     at=plt['sh_addr']+offset;got=at+8+immediate(a)+immediate(b)+(c&4095)
     if got in relocations:
      labels[at]=relocations[got]+'@plt'
      if offset>=4 and raw[offset-4:offset]==bytes.fromhex('7847c046'):labels[at-4]=labels[at]

  def data(addr,n):
   for s in sections:
    if s['sh_type']!='SHT_NOBITS' and s['sh_addr']<=addr and addr+n<=s['sh_addr']+s['sh_size']:return s.data()[addr-s['sh_addr']:addr-s['sh_addr']+n]
   return b''
  def string(addr):
   raw=data(addr,1)
   if not raw:return ''
   raw=b''
   for i in range(240):
    c=data(addr+i,1)
    if c==b'\0':break
    if not c or c[0]<32 or c[0]>126:return ''
    raw+=c
   return repr(raw.decode()) if len(raw)>=3 else ''
  for s in symbols:
   if s['st_shndx']=='SHN_UNDEF':print('IMPORT',s.name)
  functions={}
  for sec in sections:
   if sec['sh_type'] in ('SHT_SYMTAB','SHT_DYNSYM'):
    for s in sec.iter_symbols():
     if s['st_info']['type']=='STT_FUNC' and s['st_value'] and s['st_size']:functions[s['st_value']&~1]=s
  if include_unwind:
   unwind=e.get_section_by_name('.ARM.exidx');text=e.get_section_by_name('.text')
   if unwind and text:
    entries=[]
    for offset in range(0,unwind['sh_size'],8):
     word=struct.unpack_from('<I',unwind.data(),offset)[0]&0x7fffffff
     if word&0x40000000:word-=0x80000000
     at=(unwind['sh_addr']+offset+word)&~1
     if text['sh_addr']<=at<text['sh_addr']+text['sh_size']:entries.append(at)
    entries=sorted(set(entries));end=text['sh_addr']+text['sh_size']
    for index,at in enumerate(entries):
     if at not in functions:
      # Current Samsung binaries are Thumb; hidden entries are explicitly
      # labelled as inferred instead of asserting an original function name.
      functions[at]={'st_value':at|1,'st_size':(entries[index+1] if index+1<len(entries) else end)-at,'name':'inferred_thumb_unwind_'+hex(at)}
  for addr,s in sorted(functions.items()):
   name=s.name if hasattr(s,'name') else s['name']
   if function_pattern and not re.search(function_pattern,name):continue
   md=Cs(CS_ARCH_ARM,CS_MODE_THUMB if s['st_value']&1 else CS_MODE_ARM);md.detail=True;md.skipdata=True;constants={}
   print('\nFUNCTION',hex(addr),(s.name if hasattr(s,'name') else s['name']),'size',s['st_size'])
   for ins in md.disasm(data(addr,s['st_size']),addr):
    notes=[]
    if ins.id:
     ops=ins.operands
     if ins.mnemonic in ('bl','blx','b','b.w') and ops and ops[0].type==ARM_OP_IMM:
      if ops[0].imm in labels:notes.append(labels[ops[0].imm])
     if ins.mnemonic.startswith('ldr') and len(ops)==2 and ops[0].type==ARM_OP_REG and ops[1].type==ARM_OP_MEM and ops[1].mem.base==ARM_REG_PC:
      at=((ins.address+(4 if s['st_value']&1 else 8))&~3)+ops[1].mem.disp;raw=data(at,4)
      if len(raw)==4:
       value=struct.unpack('<I',raw)[0];constants[ops[0].reg]=value;notes.append('literal='+hex(value)+' '+string(value))
     elif ins.mnemonic.startswith('add') and len(ops)>=2 and ops[0].type==ARM_OP_REG:
      reg=ops[0].reg;pc=ins.address+(4 if s['st_value']&1 else 8)
      def value(op):
       if op.type==ARM_OP_IMM:return op.imm
       if op.type==ARM_OP_REG:return pc if op.reg==ARM_REG_PC else constants.get(op.reg)
       return None
      terms=[constants.get(reg),value(ops[1])] if len(ops)==2 else [value(ops[1]),value(ops[2])]
      if all(v is not None for v in terms):
       result=sum(terms)&0xffffffff;constants[reg]=result;notes.append('address-candidate='+hex(result)+' '+string(result))
      else:constants.pop(reg,None)
     elif ins.mnemonic.startswith('mov') and len(ops)==2 and ops[0].type==ARM_OP_REG:
      if ops[1].type==ARM_OP_IMM:constants[ops[0].reg]=ops[1].imm
      elif ops[1].type==ARM_OP_REG and ops[1].reg in constants:constants[ops[0].reg]=constants[ops[1].reg]
      else:constants.pop(ops[0].reg,None)
    print(f'{ins.address:08x} {ins.mnemonic:9} {ins.op_str:35} '+(' ; '+' | '.join(notes) if notes else ''))
  print('\nSTRINGS')
  for s in sections:
   if s.name in ('.rodata','.data'):
    raw=s.data();at=0
    for part in raw.split(b'\0'):
     if len(part)>=4 and all(32<=c<=126 for c in part):print(hex(s['sh_addr']+at),repr(part.decode()))
     at+=len(part)+1
if __name__=='__main__':
 p=argparse.ArgumentParser(description=__doc__);p.add_argument('binary',type=Path);p.add_argument('--include-unwind',action='store_true');p.add_argument('--function-regex');a=p.parse_args();inspect(a.binary,a.include_unwind,a.function_regex)

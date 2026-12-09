"""RVA ranges for self-owned .NET public PE provenance only; does not read addresses from user reports."""
import hashlib,json,struct,sys
from pathlib import Path
data=Path(sys.argv[1]).read_bytes()
pe=struct.unpack_from("<I",data,60)[0]
machine, count=struct.unpack_from("<HH",data,pe+4)
assert machine==0x8664
opt=pe+24
assert struct.unpack_from("<H",data,opt)[0]==0x20b
ss=opt+struct.unpack_from("<H",data,pe+20)[0]
sec=[]
for n in range(count):
    p=ss+n*40
    name=data[p:p+8].split(b'\0',1)[0].decode("ascii")
    sz,vaddr,rawsize,raw=struct.unpack_from("<IIII",data,p+8)
    sec.append((name,sz,vaddr,rawsize,raw))
def select(va):
    for name,sz,base,rawsz,raw in sec:
        if base <= va < base+rawsz: return raw+(va-base)
    raise ValueError("Unmapped PE directory")
_,sz,va,rawsize,raw=next(s for s in sec if s[0]=='.text')
assert hashlib.sha256(data[raw:raw+rawsize]).hexdigest()=="dc92927486bec9f18a84c6de650845bd422ed62344b42f3fd86c6761aa626d2f", "No exact official code match"
ex,exsize=struct.unpack_from("<II",data,opt+112+8*3)
origin=select(ex)
r=[]
for i in range(origin,origin+exsize-11,12):
    begin,end,unwind=struct.unpack_from("<III",data,i)
    if va<=begin<end<=va+sz:
        r.append([begin,end])
Path(sys.argv[2]).write_text(json.dumps({"textSectionRva":va,"ranges":r},separators=(",",":")),encoding="utf-8")

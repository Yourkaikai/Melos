"""Windows PE provenance for publicly shipped files only; do not read process memory."""
import hashlib, json, struct, sys, uuid
from pathlib import Path
f=Path(sys.argv[1]).read_bytes()
u16=lambda n:struct.unpack_from("<H",f,n)[0]
u32=lambda n:struct.unpack_from("<I",f,n)[0]
ptr=u32(60)
assert f[:2]==b'MZ' and f[ptr:ptr+4]==b'PE\0\0'
machine,n=u16(ptr+4),u16(ptr+6)
stamp,opt=u32(ptr+8),ptr+24
sizopt=u16(ptr+20)
plus=u16(opt)==0x20b
assert plus or u16(opt)==0x10b
dirs=opt+(112 if plus else 96)
secs=[]
for i in range(n):
    a=opt+sizopt+i*40
    size,va,rawsize,raw=struct.unpack_from("<IIII",f,a+8)
    flags=u32(a+36)
    secs.append({"name":f[a:a+8].split(b"\0",1)[0].decode("ascii"),"rva":va,"vsize":size,"rawsize":rawsize,"raw":raw,"x":bool(flags&0x20000000),"sectionSHA256":hashlib.sha256(f[raw:raw+rawsize]).hexdigest() if flags&0x20000000 else None})
def fo(va):
    for s in secs:
        if s["rva"]<=va<s["rva"]+s["rawsize"]:
            return s["raw"]+va-s["rva"]
    raise ValueError("Unmapped raw section")
debug=[]
rva,size=struct.unpack_from("<II",f,dirs+8*6)
if rva and size:
    start=fo(rva)
    for p in range(start,start+size-27,28):
        kind,l,ram,disk=struct.unpack_from("<IIII",f,p+12)
        if kind==2 and f[disk:disk+4]==b"RSDS" and l>=25:
            v=uuid.UUID(bytes_le=f[disk+4:disk+20])
            age=u32(disk+20)
            pdb=f[disk+24:disk+l].split(b"\0",1)[0].decode("utf-8","replace")
            debug.append({"pdb":pdb.replace("\\","/").split("/")[-1],"guid":str(v),"age":age})
managed=[]
peinfo,peinfosz=struct.unpack_from("<II",f,dirs+8*14)
if peinfo and peinfosz:
    clr=fo(peinfo)
    native,nativesz=struct.unpack_from("<II",f,clr+64)
    # The PE relocated native directory distinguishes ReadyToRun on managed files (native apphosts do not have CLR headers).
    managed.append({"nativeHeaderSize":nativesz,"isReadyToRun":bool(native and f[fo(native):fo(native)+4]==b"RTR\0")})
print(json.dumps({"machine":f"0x{machine:04X}","imageSize":u32(opt+56),"timestamp":f"0x{stamp:08X}","sections":secs,"pdb":debug,"managed":managed},separators=(",",":")))

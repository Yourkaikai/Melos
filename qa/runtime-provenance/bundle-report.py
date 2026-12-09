"""Summarize .NET single-file layout of an exact public EXE. HostModel v10.0.16 format, never extract/run arbitrary files."""
import io, json, struct, sys, zlib
from pathlib import Path
f=Path(sys.argv[1]).read_bytes()
signature=bytes.fromhex('8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae')
marker=f.find(signature)
assert marker>=8 and f.find(signature,marker+1)<0,'Expected one .NET host signature.'
offset=struct.unpack_from('<Q',f,marker-8)[0]
assert marker<offset<len(f)-64
stream=io.BytesIO(f)
stream.seek(offset)
def get(fmt): return struct.unpack(fmt,stream.read(struct.calcsize(fmt)))
def pathstr():
    l=0
    for i in range(5):
       b=get('B')[0]
       l|=(b&127)<<(7*i)
       if b&128==0:
          assert l<10000
          return stream.read(l).decode('utf-8')
    raise ValueError('Invalid binary manifest string length')
major,minor,count=get('<iii')
assert major in (2,6) and 0<count<=3000
tag=pathstr()
depsloc,depssize,runtimeconfigloc,runtimeconfigsize,flags=get('<QQQQQ')
entries=[]
for i in range(count):
    start,size=get('<QQ')
    compressed=get('<Q')[0] if major>=6 else 0
    typ=get('B')[0]
    name=pathstr()
    assert 0<start<offset and start+(compressed or size)<=offset
    entries.append((name,typ,start,size,compressed))
def bytes_for(row):
    _,_,start,size,compressed=row
    data=f[start:start+(compressed or size)]
    if compressed:
       data=zlib.decompress(data,-15)
    assert len(data)==size
    return data
def ready(data):
    if data[:2]!=b'MZ': return None
    u16=lambda n:struct.unpack_from("<H",data,n)[0]
    u32=lambda n:struct.unpack_from("<I",data,n)[0]
    pe=u32(60)
    if data[pe:pe+4]!=b'PE\0\0':return None
    n=u16(pe+6)
    opt=pe+24
    directory=opt+(112 if u16(opt)==0x20b else 96)+8*14
    rva,size=struct.unpack_from("<II",data,directory)
    if not rva or size<72:return None
    def filepos(va):
        for i in range(n):
            p=opt+u16(pe+20)+40*i
            _,base,rs,raw=struct.unpack_from("<IIII",data,p+8)
            if base<=va<base+rs:return va-base+raw
        raise ValueError("Unmapped app header")
    clr=filepos(rva)
    header,sz=struct.unpack_from("<II",data,clr+64)
    return bool(header and sz and data[filepos(header):filepos(header)+4]==b'RTR\0')
targets={}
for row in entries:
    short=row[0].replace('\\','/').split('/')[-1].lower()
    if short in ('afmediabar.dll','system.private.corelib.dll','presentationframework.dll','windowsbase.dll'):
       targets[short]={"readyToRun":ready(bytes_for(row)),"fileType":row[1]}
conf=json.loads(f[runtimeconfigloc:runtimeconfigloc+runtimeconfigsize].decode("utf-8")).get("runtimeOptions",{})
result={"format":f"{major}.{minor}","count":count,"runtimeTFM":conf.get("tfm"),"includedFrameworks":conf.get("includedFrameworks"),
 "compressionUsed":any(c for _,_,_,_,c in entries),"flags":flags,"bundleNativeNames":[n for n,t,*_ in entries if t==2],
 "standaloneCoreclrBundled":any(n.lower().replace('\\','/').split('/')[-1]=='coreclr.dll' for n,*_ in entries),"representativeManagedImages":targets}
print(json.dumps(result,separators=(',',':')))

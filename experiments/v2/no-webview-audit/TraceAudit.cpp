// Read-only event observation for disposable, isolated test executables. Never modify or attach to observed processes.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <evntrace.h>
#include <evntcons.h>
#include <tdh.h>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>
#include <array>
#include <cstdint>
#include <climits>
#include <iterator>
#include <cstring>
#include <algorithm>
#include <cstdio>
#include <cwctype>
#include <cstddef>

namespace {
constexpr GUID kernelProcess={0x22fb2cd6,0x0e7b,0x422b,{0xa0,0xc7,0x2f,0xad,0x1f,0xd0,0xe7,0x16}};
constexpr ULONGLONG procAndImage=0x50;
struct Props {
    EVENT_TRACE_PROPERTIES prop{};
    wchar_t name[1024]{};
    wchar_t file[1024]{};
    Props() {
        prop.Wnode.BufferSize=sizeof(Props);
        prop.Wnode.Flags=WNODE_FLAG_TRACED_GUID;
        prop.Wnode.ClientContext=1; // QPC used for ordering when recorded; the reader obtains converted event times
        prop.LogFileMode=EVENT_TRACE_FILE_MODE_SEQUENTIAL;
        prop.BufferSize=128;
        prop.MinimumBuffers=32;
        prop.MaximumBuffers=256;
        prop.FlushTimer=1;
        prop.LoggerNameOffset=offsetof(Props,name);
        prop.LogFileNameOffset=offsetof(Props,file);
    }
};
bool safe_name(wchar_t const* n) {
    std::wstring s=n;
    return s.starts_with(L"MelosV2Spike5-") && s.size()<70 &&
        std::all_of(s.begin(),s.end(),[](wchar_t c){return std::iswalnum(c)!=0 || c==L'-';});
}
int start(wchar_t const* name,wchar_t const* file) {
    if(!safe_name(name)) return 3;
    Props p; if(wcscpy_s(p.file,file)!=0) return 3;
    TRACEHANDLE h{};
    ULONG q=StartTraceW(&h,name,&p.prop);
    if(q!=ERROR_SUCCESS) {std::printf("STARTTRACE failed=%lu\n",q);return 3;}
    q=EnableTraceEx2(h,&kernelProcess,EVENT_CONTROL_CODE_ENABLE_PROVIDER,
        TRACE_LEVEL_VERBOSE,procAndImage,0,0,nullptr);
    if(q!=ERROR_SUCCESS) {
        std::printf("ENABLETRACE failed=%lu\n",q);
        ControlTraceW(h,name,&p.prop,EVENT_TRACE_CONTROL_STOP);return 4;
    }
    std::printf("TRACE_ACTIVE private sequential Process+Image provider=0x50\n");
    return 0;
}
int stop(wchar_t const* name) {
    if(!safe_name(name)) return 3;
    Props p;
    ULONG q=ControlTraceW(0,name,&p.prop,EVENT_TRACE_CONTROL_STOP);
    if(q!=ERROR_SUCCESS) {std::printf("STOPTRACE failed=%lu\n",q);return 3;}
    std::printf("TRACE_STATS eventsLost=%lu logBuffersLost=%lu realTimeBuffersLost=%lu buffersWritten=%lu\n",
        p.prop.EventsLost,p.prop.LogBuffersLost,p.prop.RealTimeBuffersLost,p.prop.BuffersWritten);
    return p.prop.EventsLost || p.prop.LogBuffersLost || p.prop.RealTimeBuffersLost ? 5 : 0;
}
int canary(wchar_t const* exactDll) {
    HMODULE m=LoadLibraryExW(exactDll,nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
    if(!m) return 8;
    auto f=reinterpret_cast<int(*)()>(GetProcAddress(m,"AuditSpike5Sentinel"));
    const bool loaded=(f && f()==44);
    FreeLibrary(m);
    if(!loaded) return 8;
    wchar_t exe[4096]{};
    DWORD n=GetModuleFileNameW(nullptr,exe,DWORD(std::size(exe)));
    if(!n || n>=std::size(exe)) return 9;
    std::wstring command=L"\""+std::wstring(exe)+L"\" --canary-child";
    STARTUPINFOW si{};si.cb=sizeof(si); PROCESS_INFORMATION pi{};
    if(!CreateProcessW(exe,command.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW,nullptr,nullptr,&si,&pi)) return 9;
    CloseHandle(pi.hThread);
    DWORD c=99;
    const bool normal=WaitForSingleObject(pi.hProcess,4000)==WAIT_OBJECT_0 && GetExitCodeProcess(pi.hProcess,&c)!=0 && c==0;
    CloseHandle(pi.hProcess);
    if(!normal) return 9;
    std::printf("CANARY_DYNAMIC_DLL_AND_CHILD parent=%lu child=%lu\n",GetCurrentProcessId(),pi.dwProcessId);
    return 0;
}
bool bytes(EVENT_RECORD* e,wchar_t const* name,std::vector<BYTE>& output) {
    PROPERTY_DATA_DESCRIPTOR d{};
    d.PropertyName=reinterpret_cast<ULONGLONG>(name);d.ArrayIndex=ULONG_MAX;
    ULONG size{};
    if(TdhGetPropertySize(e,0,nullptr,1,&d,&size)!=ERROR_SUCCESS || !size || size>200000) return false;
    output.resize(size);
    return TdhGetProperty(e,0,nullptr,1,&d,size,output.data())==ERROR_SUCCESS;
}
bool integer(EVENT_RECORD* e,wchar_t const* key,DWORD& value) {
    PROPERTY_DATA_DESCRIPTOR d{};
    d.PropertyName=reinterpret_cast<ULONGLONG>(key);d.ArrayIndex=ULONG_MAX;
    value=0;
    return TdhGetProperty(e,0,nullptr,1,&d,sizeof(value),reinterpret_cast<BYTE*>(&value))==ERROR_SUCCESS;
}
std::wstring str(EVENT_RECORD* e,wchar_t const* key) {
    std::vector<BYTE> b;
    if(!bytes(e,key,b) || b.size()<2 || (b.size()&1u)) return {};
    std::wstring s(b.size()/sizeof(wchar_t),L'\0');
    std::memcpy(s.data(),b.data(),b.size());
    if(auto stop=s.find(L'\0');stop!=std::wstring::npos)s.resize(stop);
    return s;
}
// Private work-file only. Exported reports later admit only owned descendants. No full paths or command lines here.
std::string folded_basename(std::wstring d) {
    if(auto i=d.find_last_of(L"\\/");i!=std::wstring::npos)d=d.substr(i+1);
    std::string s;
    for(auto c:d) {
        auto lower=std::towlower(c);
        if((lower>=L'0'&&lower<=L'9')||(lower>=L'a'&&lower<=L'z')||lower==L'.'||lower==L'_'||lower==L'-') s+=char(lower);
        else s+='_';
    }
    return s;
}
struct Reader {
    std::ofstream out;
    unsigned long long starts{},stops{},images{},errors{};
};
void WINAPI record(EVENT_RECORD* e) noexcept {
    if (!IsEqualGUID(e->EventHeader.ProviderId,kernelProcess)) return;
    auto& ctx=*static_cast<Reader*>(e->UserContext);
    try {
        const auto id=e->EventHeader.EventDescriptor.Id;
        DWORD pid{},parent{};
        if(id!=1 && id!=2 && id!=5) return;
        if(!integer(e,L"ProcessID",pid) && !integer(e,L"ProcessId",pid)) {ctx.errors++;return;}
        const auto time=e->EventHeader.TimeStamp.QuadPart;
        if(id==2) {
            ctx.out<<"X\t"<<time<<'\t'<<pid<<"\t0\t-\t0\n";ctx.stops++;return;
        }
        auto f=folded_basename(str(e,L"ImageName"));
        if(f.empty()) f=folded_basename(str(e,L"ImageFileName"));
        if(f.empty()) {ctx.errors++;return;}
        bool focus=false;
        if(id==1) {
            if(!integer(e,L"ParentProcessID",parent) && !integer(e,L"ParentProcessId",parent)) {ctx.errors++;return;}
            // The packaged comparison is isolated. Store only an explicit marker bit, never the command line.
            if(f=="msedgewebview2.exe") {
                auto cmd=str(e,L"CommandLine");
                std::transform(cmd.begin(),cmd.end(),cmd.begin(),[](wchar_t c){return wchar_t(std::towlower(c));});
                focus=(cmd.find(L"focuswebview2")!=std::wstring::npos);
            }
            ctx.starts++;
        } else ctx.images++;
        ctx.out<<(id==1?'S':'I')<<'\t'<<time<<'\t'<<pid<<'\t'<<parent<<'\t'<<f<<'\t'<<(focus?1:0)<<'\n';
    } catch(...) {ctx.errors++;}
}
int read(wchar_t const* etl,wchar_t const* privateTsv) {
    Reader state;state.out.open(std::filesystem::path(privateTsv),std::ios::binary);
    if(!state.out) return 12;
    EVENT_TRACE_LOGFILEW log{};
    log.LogFileName=const_cast<LPWSTR>(etl);
    log.ProcessTraceMode=PROCESS_TRACE_MODE_EVENT_RECORD;
    log.EventRecordCallback=record;
    log.Context=&state;
    TRACEHANDLE h=OpenTraceW(&log);
    if(h==INVALID_PROCESSTRACE_HANDLE) {std::printf("OPENTRACE failed=%lu\n",GetLastError());return 13;}
    const ULONG q=ProcessTrace(&h,1,nullptr,nullptr);
    CloseTrace(h);
    const auto buffersLost=log.LogfileHeader.BuffersLost;
    std::printf("TRACE_DECODE code=%lu eventsLost=%lu buffersLost=%lu starts=%llu stops=%llu imageLoads=%llu decodeErrors=%llu\n",
        q,log.EventsLost,buffersLost,state.starts,state.stops,state.images,state.errors);
    return q || log.EventsLost || buffersLost || state.errors || !state.starts || !state.images || !state.out ? 14 : 0;
}
}
int wmain(int argc,wchar_t** argv) {
    wchar_t e[32]{},r[32]{};
    if(!GetEnvironmentVariableW(L"GITHUB_ACTIONS",e,32)||lstrcmpW(e,L"true")||
       !GetEnvironmentVariableW(L"RUNNER_ENVIRONMENT",r,32)||lstrcmpW(r,L"github-hosted")) return 99;
    if(argc==2 && !lstrcmpW(argv[1],L"--canary-child")) return 0;
    if(argc==3 && !lstrcmpW(argv[1],L"--canary")) return canary(argv[2]);
    if(argc==3 && !lstrcmpW(argv[1],L"--stop")) return stop(argv[2]);
    if(argc==4 && !lstrcmpW(argv[1],L"--start")) return start(argv[2],argv[3]);
    if(argc==4 && !lstrcmpW(argv[1],L"--read")) return read(argv[2],argv[3]);
    return 99;
}

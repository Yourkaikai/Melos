#include <windows.h>
#include <objbase.h>
#include <algorithm>
#include <cstdlib>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>
#include "recovery.hpp"

namespace {
constexpr UINT fence = WM_APP + 41;
void require(bool ok, const char* what) { if (!ok) throw std::runtime_error(what); }
void win(bool ok, const char* what) {
    if (!ok) { auto error=GetLastError(); throw std::runtime_error(std::string(what)+" Win32="+std::to_string(error)); }
}
std::wstring desktopName(HDESK h) {
    DWORD size=0;
    GetUserObjectInformationW(h,UOI_NAME,nullptr,0,&size);
    require(size>=sizeof(wchar_t),"cannot establish private desktop name");
    std::vector<wchar_t> buf((size+sizeof(wchar_t)-1)/sizeof(wchar_t));
    win(GetUserObjectInformationW(h,UOI_NAME,buf.data(),size,&size)!=FALSE,"UOI_NAME");
    return buf.data();
}
struct Desktop {
    HDESK original, owned=nullptr;
    ~Desktop() { if (owned) { SetThreadDesktop(original); CloseDesktop(owned); } }
};
struct Class {
    HINSTANCE module; const wchar_t* name; ATOM atom=0;
    ~Class() { if(atom) UnregisterClassW(name,module); }
};
struct Window { HWND h; ~Window() { if(h) DestroyWindow(h); } };
struct Counts { UINT taskbar; int received=0, fences=0; m0::Recovery gate; };
LRESULT CALLBACK listener(HWND hwnd, UINT msg, WPARAM wp, LPARAM lp) {
    auto c=reinterpret_cast<Counts*>(GetWindowLongPtrW(hwnd,GWLP_USERDATA));
    if(msg==WM_NCCREATE) {
        c=static_cast<Counts*>(reinterpret_cast<const CREATESTRUCTW*>(lp)->lpCreateParams);
        SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(c));
    }
    if(c && msg==c->taskbar) { ++c->received; c->gate.notify(GetTickCount64()); return 0; }
    if(c && msg==fence) { ++c->fences; return 0; }
    return DefWindowProcW(hwnd,msg,wp,lp);
}
struct CheckDesktop { HWND top, messageOnly; bool ownOnly=true, sawTop=false, sawMessageOnly=false; };
BOOL CALLBACK classify(HWND h, LPARAM p) {
    auto& info=*reinterpret_cast<CheckDesktop*>(p); DWORD pid=0;
    GetWindowThreadProcessId(h,&pid);
    if(pid!=GetCurrentProcessId()) info.ownOnly=false;
    if(h==info.top) info.sawTop=true;
    if(h==info.messageOnly) info.sawMessageOnly=true;
    return TRUE;
}
void pump(int count, const Counts& top, const Counts& msg) {
    const auto start=GetTickCount64();
    while(top.fences<count || msg.fences<count) {
        require(GetTickCount64()-start < 4000,"private queue fence timed out");
        MSG message{};
        while(PeekMessageW(&message,nullptr,0,0,PM_REMOVE)) {
            TranslateMessage(&message); DispatchMessageW(&message);
        }
        if(top.fences<count || msg.fences<count) {
            const DWORD wake=MsgWaitForMultipleObjectsEx(0,nullptr,50,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
            win(wake!=WAIT_FAILED,"MsgWaitForMultipleObjectsEx");
        }
    }
}
void fences(HWND top,HWND msg) {
    win(PostMessageW(top,fence,0,0)!=FALSE,"top-level fence");
    win(PostMessageW(msg,fence,0,0)!=FALSE,"message-only fence");
}
void test() {
    GUID nonce{}; require(SUCCEEDED(CoCreateGuid(&nonce)),"GUID generation failed");
    wchar_t guid[40]{}; require(StringFromGUID2(nonce,guid,40)>0,"GUID format failed");
    std::wstring name=L"MelosM0Recovery-"; name+=guid;
    Desktop desk{GetThreadDesktop(GetCurrentThreadId())}; win(desk.original!=nullptr,"GetThreadDesktop");
    require(desktopName(desk.original)!=name,"private desktop unexpectedly equals original");
    // Never request DESKTOP_SWITCHDESKTOP; the input desktop is not touched.
    desk.owned=CreateDesktopW(name.c_str(),nullptr,nullptr,0,
        DESKTOP_CREATEWINDOW|DESKTOP_READOBJECTS|DESKTOP_WRITEOBJECTS|DESKTOP_ENUMERATE,nullptr);
    win(desk.owned!=nullptr,"CreateDesktopW");
    win(SetThreadDesktop(desk.owned)!=FALSE,"SetThreadDesktop(private)");
    require(desktopName(GetThreadDesktop(GetCurrentThreadId()))==name,"failed to verify thread desktop; refuse broadcast");
    const auto taskbar=RegisterWindowMessageW(L"TaskbarCreated");
    win(taskbar!=0,"RegisterWindowMessageW(TaskbarCreated)");
    Counts top{taskbar},msg{taskbar}; Class clazz{GetModuleHandleW(nullptr),L"MelosM0PrivateRecoveryWindow"};
    WNDCLASSW wc{}; wc.lpfnWndProc=listener; wc.hInstance=clazz.module; wc.lpszClassName=clazz.name;
    clazz.atom=RegisterClassW(&wc); win(clazz.atom!=0,"RegisterClassW");
    Window t{CreateWindowExW(WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE,clazz.name,L"",WS_POPUP,0,0,1,1,
                          nullptr,nullptr,clazz.module,&top)}; win(t.h!=nullptr,"hidden top-level window");
    Window m{CreateWindowExW(0,clazz.name,L"",0,0,0,1,1,HWND_MESSAGE,nullptr,clazz.module,&msg)};
    win(m.h!=nullptr,"message-only window");
    require(!IsWindowVisible(t.h) && !IsWindowVisible(m.h),"listeners must remain invisible");
    CheckDesktop check{t.h,m.h}; win(EnumDesktopWindows(desk.owned,classify,reinterpret_cast<LPARAM>(&check))!=FALSE,"EnumDesktopWindows(private)");
    require(check.ownOnly && check.sawTop && !check.sawMessageOnly,"isolation/enumeration failed; refuse broadcast");
    // HWND_BROADCAST stays on this isolated, never-shown desktop, not the user's desktop.
    for(int i=0;i<3;++i) win(PostMessageW(HWND_BROADCAST,taskbar,0,0)!=FALSE,"post to private desktop");
    fences(t.h,m.h); pump(1,top,msg);
    std::cout<<"registered broadcast: hidden ordinary="<<top.received<<"; HWND_MESSAGE="<<msg.received<<" (expected 3/0)\n";
    require(top.received==3 && msg.received==0,"TaskbarCreated broadcast routing mismatch");
    auto pending=top.gate.begin(GetTickCount64()); require(pending.has_value(),"hidden listener did not request recovery");
    require(!msg.gate.begin(GetTickCount64()),"message-only listener unexpectedly requested recovery");
    require(top.gate.finish(*pending,true,GetTickCount64()),"coalesced recovery completion rejected");
    require(!top.gate.begin(GetTickCount64()),"three broadcasts did not coalesce");
    // Positive control: prove that the negative listener is functional and its queue is pumped.
    win(PostMessageW(m.h,taskbar,0,0)!=FALSE,"direct post to test message-only hwnd");
    fences(t.h,m.h); pump(2,top,msg);
    std::cout<<"explicit positive control: HWND_MESSAGE="<<msg.received<<" (expected 1)\n";
    require(top.received==3 && msg.received==1,"direct positive control failed");
    std::cout<<"PASS native same-process, private-desktop delivery; no Explorer process or production icon was touched.\n";
}
}
int main() {
    int result=EXIT_FAILURE;
    // Fresh non-GUI thread: SetThreadDesktop is never attempted on a thread with existing windows/hooks.
    std::thread worker([&] { try { test(); result=EXIT_SUCCESS; }
        catch(const std::exception& e) { std::cerr<<"FAIL "<<e.what()<<'\n'; } });
    worker.join(); return result;
}

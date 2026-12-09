// Region, DirectComposition, and independent UI-pump proof on TWO synthetic windows owned by this test.
// No shell HWND lookup, injection, hooks, real taskbar manipulation, click-through or force termination.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d2d1_1.h>
#include <dcomp.h>
#include <dwmapi.h>
#include <wincodec.h>
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <cstring>
#include <iterator>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <mutex>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

namespace {
using Microsoft::WRL::ComPtr;
using Clock = std::chrono::steady_clock;
using namespace std::chrono_literals;
constexpr int hostW=420, hostH=150, capW=208, capH=52, rightInset=12;
constexpr std::uint32_t navy1=0x1d304d, navy2=0x364263, jade=0x46d7a7, gold=0xfab44b, ice=0x8bd9f6;
constexpr wchar_t kWinClass[]=L"MelosV2OwnedDcompSpikeOnly";
constexpr UINT ping=WM_APP+1, startBusy=WM_APP+2, pulse=WM_APP+3, alignTo=WM_APP+4;
constexpr DWORD_PTR pong=0x52d2u;
constexpr ULONG_PTR timerId=7u;

void need(bool test, const std::string& msg) {
    if (!test) throw std::runtime_error(msg);
}
void hr(HRESULT q, const char* op) {
    if (FAILED(q)) {
        char line[164]{};
        std::snprintf(line,sizeof(line),"%s HRESULT=0x%08lx",op,static_cast<unsigned long>(q));
        throw std::runtime_error(line);
    }
}
struct ComApartment {
    ComApartment() { hr(CoInitializeEx(nullptr,COINIT_MULTITHREADED),"CoInitializeEx"); }
    ~ComApartment() { CoUninitialize(); }
};
struct Handle {
    HANDLE value{};
    ~Handle() { if(value) CloseHandle(value); }
    Handle()=default; Handle(Handle const&)=delete; Handle& operator=(Handle const&)=delete;
};
struct HostSlot {
    LONG stage; // 0 boot, 1 ready, 2 render-only (host pump unavailable), 3 done, negative failure
    LONG frames;
    UINT64 hwnd;
    DWORD pid;
    char error[164];
};
LONG get(LONG* n) { return InterlockedCompareExchange(n,0,0); }
void set(LONG* n,LONG v) { InterlockedExchange(n,v); }

class Drawing {
    ComPtr<ID3D11Device> d3d;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<ID2D1Factory1> factory;
    ComPtr<ID2D1Device> d2d;
    ComPtr<IDCompositionDesktopDevice> dcomp;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual2> visual;
    ComPtr<IDCompositionSurface> surface;
    int w=0, h=0;
public:
    void init(HWND hwnd,int width,int height) {
        w=width; h=height;
        D3D_FEATURE_LEVEL level{};
        hr(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr,0,D3D11_SDK_VERSION,d3d.GetAddressOf(),&level,nullptr),"D3D11CreateDevice WARP");
        hr(d3d.As(&dxgi),"QI IDXGIDevice");
        hr(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,__uuidof(ID2D1Factory1),nullptr,
            reinterpret_cast<void**>(factory.GetAddressOf())),"D2D1CreateFactory");
        hr(factory->CreateDevice(dxgi.Get(),d2d.GetAddressOf()),"ID2D1Factory1::CreateDevice");
        hr(DCompositionCreateDevice2(d2d.Get(),__uuidof(IDCompositionDesktopDevice),
            reinterpret_cast<void**>(dcomp.GetAddressOf())),"DCompositionCreateDevice2");
        hr(dcomp->CreateTargetForHwnd(hwnd,TRUE,target.GetAddressOf()),"CreateTargetForHwnd");
        hr(dcomp->CreateVisual(visual.GetAddressOf()),"CreateVisual");
        hr(dcomp->CreateSurface(static_cast<UINT>(w),static_cast<UINT>(h),DXGI_FORMAT_B8G8R8A8_UNORM,
            DXGI_ALPHA_MODE_PREMULTIPLIED,surface.GetAddressOf()),"CreateSurface");
        hr(visual->SetContent(surface.Get()),"SetContent");
        hr(target->SetRoot(visual.Get()),"SetRoot");
    }
    void draw(std::uint32_t body,std::uint32_t stripe=0) {
        POINT offset{};
        ComPtr<ID2D1DeviceContext> ctx;
        hr(surface->BeginDraw(nullptr,__uuidof(ID2D1DeviceContext),
            reinterpret_cast<void**>(ctx.GetAddressOf()),&offset),"IDCompositionSurface::BeginDraw");
        // The surface owns BeginDraw/EndDraw. The returned D2D context draws at the offset in the true surface.
        ctx->SetDpi(96.0f,96.0f);
        ctx->SetTransform(D2D1::Matrix3x2F::Translation(static_cast<float>(offset.x),static_cast<float>(offset.y)));
        ComPtr<ID2D1SolidColorBrush> pen;
        HRESULT brush=ctx->CreateSolidColorBrush(D2D1::ColorF(body),pen.GetAddressOf());
        if (SUCCEEDED(brush)) {
            ctx->FillRectangle(D2D1::RectF(0,0,float(w),float(h)),pen.Get());
            if (stripe) {
                pen->SetColor(D2D1::ColorF(stripe));
                ctx->FillRectangle(D2D1::RectF(0,float(h-8),float(w),float(h)),pen.Get());
            }
        }
        ctx->SetTransform(D2D1::Matrix3x2F::Identity());
        const HRESULT ended=surface->EndDraw();
        hr(brush,"CreateSolidColorBrush");
        hr(ended,"IDCompositionSurface::EndDraw");
        hr(dcomp->Commit(),"IDCompositionDevice2::Commit");
    }
};
struct WindowData {
    Drawing drawing;
    HostSlot* shared{};
    bool isOverlay{};
    std::uint32_t body=navy1;
    std::uint32_t stripe=gold;
    Clock::time_point selfExpiry=Clock::now()+35s;
    std::string error;
};
LRESULT CALLBACK wnd(HWND hwnd,UINT msg,WPARAM wp,LPARAM lp) noexcept {
    if(msg==WM_NCCREATE) {
        auto cs=reinterpret_cast<CREATESTRUCTW const*>(lp);
        SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
    }
    auto* data=reinterpret_cast<WindowData*>(GetWindowLongPtrW(hwnd,GWLP_USERDATA));
    if(msg==WM_ERASEBKGND) return 1;
    if(msg==WM_PAINT) { ValidateRect(hwnd,nullptr); return 0; } // no paint fallback: visible colors come from DWM
    if(msg==WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if(msg==WM_DESTROY) { PostQuitMessage(0); return 0; }
    if(msg==WM_CLOSE || (msg==WM_TIMER && data && Clock::now()>=data->selfExpiry)) {
        DestroyWindow(hwnd); return 0;
    }
    if(data) {
        try {
            if(msg==ping) return static_cast<LRESULT>(pong);
            if(msg==alignTo && data->isOverlay) {
                return SetWindowPos(hwnd,HWND_TOPMOST,static_cast<int>(wp),static_cast<int>(lp),0,0,
                    SWP_NOSIZE|SWP_NOACTIVATE) ? 1 : 0;
            }
            if(msg==pulse && data->isOverlay) {
                data->stripe=ice;
                data->drawing.draw(jade,ice);
                return static_cast<LRESULT>(pong);
            }
            if(msg==startBusy && data->shared && get(&data->shared->stage)==1) {
                set(&data->shared->stage,2);
                const auto stop=Clock::now()+1400ms;
                LONG count=0;
                while(Clock::now()<stop) {
                    // Real repeated DComp surface updates, intentionally no message dispatch within this WndProc call.
                    data->drawing.draw(data->body,(count&1) ? gold : ice);
                    set(&data->shared->frames,++count);
                    Sleep(8);
                }
                data->drawing.draw(data->body);
                set(&data->shared->stage,3);
                return 0;
            }
        } catch(std::exception const& e) {
            // Never unwind a C++ exception across the Win32 window-procedure boundary.
            if(data->shared) {
                strncpy_s(data->shared->error,e.what(),_TRUNCATE);
                set(&data->shared->stage,-2);
            }
            return 0;
        }
    }
    return DefWindowProcW(hwnd,msg,wp,lp);
}
void register_win() {
    WNDCLASSEXW wc{};
    wc.cbSize=sizeof(wc);wc.hInstance=GetModuleHandleW(nullptr);wc.lpfnWndProc=wnd;wc.lpszClassName=kWinClass;
    need(RegisterClassExW(&wc)!=0,"RegisterClassExW owned test class");
}
HWND create_window(WindowData& data,int x,int y,int w,int h) {
    HWND hwnd=CreateWindowExW(WS_EX_NOREDIRECTIONBITMAP|WS_EX_TOOLWINDOW|WS_EX_TOPMOST|WS_EX_NOACTIVATE,
        kWinClass,data.isOverlay ? L"Synthetic capsule" : L"Synthetic host",
        WS_POPUP,x,y,w,h,nullptr,nullptr,GetModuleHandleW(nullptr),&data);
    need(hwnd!=nullptr,"CreateWindowExW-ours");
    return hwnd;
}
void message_loop() {
    MSG m{};
    int state;
    while((state=GetMessageW(&m,nullptr,0,0))>0) {
        TranslateMessage(&m); DispatchMessageW(&m);
    }
    need(state>=0,"GetMessage in owned pump");
}

struct Mapping {
    Handle file;
    HostSlot* slot{};
    ~Mapping() { if(slot) UnmapViewOfFile(slot); }
    void create(std::wstring const& name) {
        file.value=CreateFileMappingW(INVALID_HANDLE_VALUE,nullptr,PAGE_READWRITE,0,sizeof(HostSlot),name.c_str());
        need(file.value && GetLastError()!=ERROR_ALREADY_EXISTS,"create private HostSlot mapping");
        map();
        *slot=HostSlot{};
    }
    void attach(wchar_t const* name) {
        file.value=OpenFileMappingW(FILE_MAP_WRITE,FALSE,name);
        need(file.value!=nullptr,"open only named test mapping");
        map();
    }
    void map() {
        slot=static_cast<HostSlot*>(MapViewOfFile(file.value,FILE_MAP_WRITE,0,0,sizeof(HostSlot)));
        need(slot!=nullptr,"MapViewOfFile private HostSlot");
    }
};
int child_host(wchar_t const* key,int x,int y,int generation) {
    Mapping channel; channel.attach(key);
    try {
        ComApartment com;
        register_win();
        WindowData data;data.shared=channel.slot;data.body=(generation==1 ? navy1 : navy2);
        const HWND owned=create_window(data,x,y,hostW,hostH);
        data.drawing.init(owned,hostW,hostH);
        data.drawing.draw(data.body);
        ShowWindow(owned,SW_SHOWNOACTIVATE);
        need(SetTimer(owned,timerId,150,nullptr)!=0,"host graceful expiry timer");
        channel.slot->hwnd=reinterpret_cast<UINT64>(owned);
        channel.slot->pid=GetCurrentProcessId();
        set(&channel.slot->stage,1);
        message_loop();
        return get(&channel.slot->stage)<0 ? 1 : 0;
    } catch(std::exception const& e) {
        strncpy_s(channel.slot->error,e.what(),_TRUNCATE);
        set(&channel.slot->stage,-1);
        return 1;
    }
}
bool owns(HWND win,DWORD id) {
    DWORD found=0;
    return win && IsWindow(win) && GetWindowThreadProcessId(win,&found)>0 && found==id;
}
struct Host {
    Mapping channel;
    Handle process;
    DWORD pid{};
    HWND window{};
    int x=0,y=0;
    Host()=default;Host(Host const&)=delete;Host& operator=(Host const&)=delete;
    ~Host() { stop(); }
    void launch(std::wstring exe,int whereX,int whereY,int generation) {
        x=whereX;y=whereY;
        const std::wstring key=L"Local\\MelosOwnedSpike."+std::to_wstring(GetCurrentProcessId())+L"."+
            std::to_wstring(GetTickCount64())+L"."+std::to_wstring(generation);
        channel.create(key);
        std::wstring args=L"\""+exe+L"\" --host "+key+L" "+std::to_wstring(x)+L" "+std::to_wstring(y)+L" "+std::to_wstring(generation);
        STARTUPINFOW si{};si.cb=sizeof(si); PROCESS_INFORMATION pi{};
        need(CreateProcessW(exe.c_str(),args.data(),nullptr,nullptr,FALSE,CREATE_NO_WINDOW,nullptr,nullptr,&si,&pi)!=0,
            "CreateProcessW synthetic host");
        CloseHandle(pi.hThread); process.value=pi.hProcess;pid=pi.dwProcessId;
        const auto until=Clock::now()+8s;
        do {
            const LONG state=get(&channel.slot->stage);
            if(state<0) throw std::runtime_error(std::string("synthetic host failed: ")+channel.slot->error);
            if(state==1) {
                window=reinterpret_cast<HWND>(channel.slot->hwnd);
                need(pid==channel.slot->pid && pid!=GetCurrentProcessId() && owns(window,pid),
                    "host HWND belongs to the spawned synthetic process");
                return;
            }
            if(WaitForSingleObject(process.value,0)==WAIT_OBJECT_0) throw std::runtime_error("synthetic host exited before ready");
            Sleep(15);
        } while(Clock::now()<until);
        throw std::runtime_error("owned host never posted a real DComp-ready state");
    }
    bool stop() noexcept {
        if(!process.value || WaitForSingleObject(process.value,0)==WAIT_OBJECT_0) return true;
        if(owns(window,pid)) PostMessageW(window,WM_CLOSE,0,0);
        // The host also self-expires. No TerminateProcess, taskkill, or foreign process operations.
        return WaitForSingleObject(process.value,4000)==WAIT_OBJECT_0;
    }
};

struct Overlay {
    Handle ready;
    std::thread ui;
    std::atomic<HWND> win{nullptr};
    std::string failure;
    bool nativeRegionChecked=false;
    ~Overlay() { stop(); }
    void launch(int x,int y) {
        ready.value=CreateEventW(nullptr,TRUE,FALSE,nullptr);
        need(ready.value!=nullptr,"own overlay start gate");
        ui=std::thread([this,x,y] {
            try {
                ComApartment com;
                register_win();
                WindowData data;data.isOverlay=true;data.body=jade;
                const HWND hwnd=create_window(data,x,y,capW,capH);
                win.store(hwnd);
                HRGN r=CreateRoundRectRgn(0,0,capW,capH,34,34);
                need(r!=nullptr,"create only our capsule rounded region");
                if(!SetWindowRgn(hwnd,r,FALSE)) { DeleteObject(r); throw std::runtime_error("SetWindowRgn own capsule"); }
                HRGN actual=CreateRectRgn(0,0,0,0);
                need(actual!=nullptr,"copy native window region");
                nativeRegionChecked=GetWindowRgn(hwnd,actual)!=ERROR &&
                    !PtInRegion(actual,1,1) && PtInRegion(actual,capW/2,capH-2);
                DeleteObject(actual);
                data.drawing.init(hwnd,capW,capH);
                data.drawing.draw(jade,gold);
                ShowWindow(hwnd,SW_SHOWNOACTIVATE);
                need(SetTimer(hwnd,timerId,150,nullptr)!=0,"overlay graceful expiry timer");
                SetEvent(ready.value);
                message_loop();
                win.store(nullptr);
            } catch(std::exception const& e) {
                failure=e.what();
                if(auto hwnd=win.exchange(nullptr)) DestroyWindow(hwnd);
                SetEvent(ready.value);
            }
        });
        need(WaitForSingleObject(ready.value,8000)==WAIT_OBJECT_0,"owned overlay DComp-ready timeout");
        need(failure.empty(),"owned overlay init failed: "+failure);
        need(owns(win.load(),GetCurrentProcessId()) && nativeRegionChecked,"overlay owns HWND with a clipped native round region");
    }
    void stop() noexcept {
        if(auto hwnd=win.load(); owns(hwnd,GetCurrentProcessId())) PostMessageW(hwnd,WM_CLOSE,0,0);
        if(ui.joinable()) ui.join();
    }
};
struct Reply {bool ok;DWORD_PTR result;DWORD error; double milliseconds;};
Reply ask(HWND hwnd,UINT m,WPARAM wp=0,LPARAM lp=0,UINT ms=220) {
    DWORD_PTR response=0;
    SetLastError(ERROR_SUCCESS);
    const auto begin=Clock::now();
    LRESULT ok=SendMessageTimeoutW(hwnd,m,wp,lp,SMTO_BLOCK|SMTO_ERRORONEXIT,ms,&response);
    const DWORD error=GetLastError();
    const auto elapsed=std::chrono::duration<double,std::milli>(Clock::now()-begin);
    return {ok!=0,response,error,elapsed.count()};
}
void wait_stage(Host& owner,LONG stage,std::chrono::milliseconds time) {
    const auto until=Clock::now()+time;
    do {
        const LONG current=get(&owner.channel.slot->stage);
        if(current<0) throw std::runtime_error(std::string("own host render error: ")+owner.channel.slot->error);
        if(current==stage) return;
        Sleep(8);
    } while(Clock::now()<until);
    throw std::runtime_error("did not observe expected host stage "+std::to_string(stage));
}

using Pixels=std::vector<std::uint32_t>;
Pixels grab_only_host(int x,int y) {
    HDC screen=GetDC(nullptr);
    if(!screen) throw std::runtime_error("visible display unavailable: GetDC screen");
    HDC mem=CreateCompatibleDC(screen);
    if(!mem) {ReleaseDC(nullptr,screen);throw std::runtime_error("CreateCompatibleDC");}
    BITMAPINFO bi{};
    bi.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);bi.bmiHeader.biWidth=hostW;bi.bmiHeader.biHeight=-hostH;
    bi.bmiHeader.biPlanes=1;bi.bmiHeader.biBitCount=32;bi.bmiHeader.biCompression=BI_RGB;
    void* bits{};
    HBITMAP bmp=CreateDIBSection(mem,&bi,DIB_RGB_COLORS,&bits,nullptr,0);
    if(!bmp || !bits) {DeleteDC(mem);ReleaseDC(nullptr,screen);throw std::runtime_error("CreateDIBSection for bounded readback");}
    HGDIOBJ old=SelectObject(mem,bmp);
    const BOOL ok=BitBlt(mem,0,0,hostW,hostH,screen,x,y,SRCCOPY|CAPTUREBLT);
    GdiFlush();
    Pixels result;
    if(ok) {
        const auto* first=static_cast<std::uint32_t const*>(bits);
        result.assign(first,first+hostW*hostH);
    }
    if(old && old!=HGDI_ERROR) SelectObject(mem,old);
    DeleteObject(bmp);DeleteDC(mem);ReleaseDC(nullptr,screen);
    need(ok!=0,"actual screen BitBlt of only the owned host rectangle");
    return result;
}
bool rgbClose(std::uint32_t p,std::uint32_t q,int slack=9) {
    for(unsigned shift:{0u,8u,16u}) if(std::abs(int((p>>shift)&255u)-int((q>>shift)&255u))>slack) return false;
    return true;
}
std::uint32_t blend(std::uint32_t low,std::uint32_t high,int fraction) {
    std::uint32_t out=0;
    for(unsigned shift:{0u,8u,16u}) {
        const auto l=(low>>shift)&255u; const auto h=(high>>shift)&255u;
        out|=((l*(16-fraction)+h*fraction+8u)/16u)<<shift;
    }
    return out;
}
bool palette_only(Pixels const& screen,std::uint32_t body,std::uint32_t stripe) {
    // Fail closed: never save any pixels if there is an unexpected color in the owned rectangle.
    // Accepted shades include blending at the hard-clipped capsule edges, not another window.
    for(const auto p:screen) {
        if(rgbClose(p,body) || rgbClose(p,jade) || rgbClose(p,stripe)) continue;
        bool blended=false;
        for(int i=1;i<16 && !blended;i++)
            blended=rgbClose(p,blend(body,jade,i))||rgbClose(p,blend(body,stripe,i))||rgbClose(p,blend(jade,stripe,i));
        if(!blended) return false;
    }
    return true;
}
void save_png(Pixels const& src,std::wstring const& file) {
    ComPtr<IWICImagingFactory> factory;
    hr(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,__uuidof(IWICImagingFactory),
        reinterpret_cast<void**>(factory.GetAddressOf())),"WIC encoder factory");
    ComPtr<IWICStream> stream;
    hr(factory->CreateStream(stream.GetAddressOf()),"WIC stream");
    hr(stream->InitializeFromFilename(file.c_str(),GENERIC_WRITE),"WIC evidence file");
    ComPtr<IWICBitmapEncoder> encoder;
    hr(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,encoder.GetAddressOf()),"WIC PNG encoder");
    hr(encoder->Initialize(stream.Get(),WICBitmapEncoderNoCache),"initialize PNG");
    ComPtr<IWICBitmapFrameEncode> frame;
    hr(encoder->CreateNewFrame(frame.GetAddressOf(),nullptr),"create PNG frame");
    hr(frame->Initialize(nullptr),"initialize PNG frame");
    hr(frame->SetSize(hostW,hostH),"set owned crop dimensions");
    WICPixelFormatGUID fmt=GUID_WICPixelFormat24bppBGR;
    hr(frame->SetPixelFormat(&fmt),"set PNG color format");
    need(IsEqualGUID(fmt,GUID_WICPixelFormat24bppBGR)!=0,"PNG exact format BGR");
    std::vector<BYTE> packed;packed.reserve(src.size()*3);
    for(auto p:src) {packed.push_back(BYTE(p&255u));packed.push_back(BYTE((p>>8)&255u));packed.push_back(BYTE((p>>16)&255u));}
    hr(frame->WritePixels(hostH,hostW*3,static_cast<UINT>(packed.size()),packed.data()),"write only confirmed synthetic PNG");
    hr(frame->Commit(),"commit PNG frame");hr(encoder->Commit(),"commit PNG evidence");
}
RECT rect(HWND w) {
    RECT r{};need(GetWindowRect(w,&r)!=0,"GetWindowRect own window");return r;
}
void own_capture(Host const& owner,HWND overlay,std::uint32_t hostColor,std::uint32_t stripe,
                 std::wstring const& path,const char* label) {
    need(owns(owner.window,owner.pid) && owns(overlay,GetCurrentProcessId()),"capture scope: two exact own HWNDs");
    need(IsWindowVisible(owner.window)&&IsWindowVisible(overlay),"capture scopes are both visible");
    const RECT host=rect(owner.window), cap=rect(overlay);
    const int cx=hostW-rightInset-capW,cy=hostH-capH;
    need(host.right-host.left==hostW && host.bottom-host.top==hostH &&
        cap.left==host.left+cx && cap.top==host.top+cy && cap.right==host.right-rightInset &&
        cap.bottom==host.bottom,"own capsule right inset and exact flush bottom edge");
    Pixels px;
    std::array<std::uint32_t,5> sample{};
    const auto deadline=Clock::now()+4500ms;
    do {
        hr(DwmFlush(),"DwmFlush actual compositor");
        px=grab_only_host(host.left,host.top);
        auto at=[&](int x,int y){return px.at(y*hostW+x)&0xffffffu;};
        sample={at(15,25),at(cx+1,cy+1),at(cx+capW/2,cy+18),at(cx+capW/2,hostH-2),at(cx+capW+2,cy+22)};
        if(rgbClose(sample[0],hostColor) && rgbClose(sample[1],hostColor) && rgbClose(sample[2],jade) &&
           rgbClose(sample[3],stripe) && rgbClose(sample[4],hostColor) && palette_only(px,hostColor,stripe)) {
            save_png(px,path);
            std::printf("PASS %s actual composed crop (no fallback/pixel simulation): host=#%06X clippedCorner=#%06X capsule=#%06X flushBottom=#%06X adjacentOutside=#%06X geometry=(rightInset=%d, bottomInset=0)\n",
                label,sample[0],sample[1],sample[2],sample[3],sample[4],rightInset);
            return;
        }
        Sleep(65);
    } while(Clock::now()<deadline);
    std::printf("Observed %s unaccepted pixels: host=#%06X corner=#%06X capsule=#%06X edge=#%06X outside=#%06X. No crop saved.\n",
        label,sample[0],sample[1],sample[2],sample[3],sample[4]);
    throw std::runtime_error("DComp pixels or capture isolation not established");
}

int run(std::wstring const& evidence) {
    ComApartment com;
    USEROBJECTFLAGS station{};
    need(GetUserObjectInformationW(GetProcessWindowStation(),UOI_FLAGS,&station,sizeof(station),nullptr)!=0 &&
         (station.dwFlags&WSF_VISIBLE)!=0,"no visible interactive window station (pixels not tested)");
    BOOL composition=FALSE;
    hr(DwmIsCompositionEnabled(&composition),"DwmIsCompositionEnabled");
    need(composition!=FALSE,"DWM unavailable (pixels not tested)");
    MONITORINFO monitor{};monitor.cbSize=sizeof(monitor);
    need(GetMonitorInfoW(MonitorFromPoint(POINT{0,0},MONITOR_DEFAULTTOPRIMARY),&monitor)!=0,"test display geometry");
    const auto m=monitor.rcMonitor;
    need(m.right-m.left>=hostW+135 && m.bottom-m.top>=hostH+90,"test display too small for privacy-contained crop");
    const int left=m.left+32, secondLeft=m.left+105, top=m.bottom-hostH-48;
    wchar_t executable[32768]{};
    DWORD n=GetModuleFileNameW(nullptr,executable,static_cast<DWORD>(std::size(executable)));
    need(n>0 && n<std::size(executable),"resolve test binary");
    Host first;
    first.launch(executable,left,top,1);
    Overlay child;
    child.launch(left+hostW-rightInset-capW,top+hostH-capH);
    const HWND cap=child.win.load();
    const DWORD capThread=GetWindowThreadProcessId(cap,nullptr);
    const DWORD hostThread=GetWindowThreadProcessId(first.window,nullptr);
    need(capThread && hostThread && capThread!=hostThread,"independent real native message threads");
    auto initial=ask(first.window,ping);
    need(initial.ok && initial.result==pong,"idle synthetic host answers verified message");
    std::printf("Independent scopes: host PID=%lu TID=%lu; capsule PID=%lu TID=%lu; WARP/D2D/DirectComposition target on each own HWND.\n",
        first.pid,hostThread,GetCurrentProcessId(),capThread);
    own_capture(first,cap,navy1,gold,evidence+L"\\before.png","before stress");

    need(PostMessageW(first.window,startBusy,0,0)!=0,"request only our host's render-only period");
    wait_stage(first,2,4s);
    const auto blocked=ask(first.window,ping,0,0,90);
    need(!blocked.ok && blocked.milliseconds>=65.0 && get(&first.channel.slot->stage)==2,
        "host pump should time out while the owned host is rendering");
    const auto mutation=ask(cap,pulse,0,0,380);
    need(mutation.ok && mutation.result==pong && get(&first.channel.slot->stage)==2,
        "separate overlay pump must commit its own pulse while the host is render-busy");
    double worst=0;
    for(int i=0;i<6;++i) {
        const auto heartbeat=ask(cap,ping,0,0,175);
        need(heartbeat.ok && heartbeat.result==pong && get(&first.channel.slot->stage)==2,
            "overlay heartbeat must respond while host is still render-busy");
        worst=(std::max)(worst,heartbeat.milliseconds);
        Sleep(65);
    }
    wait_stage(first,3,5s);
    LONG frames=get(&first.channel.slot->frames);
    need(frames>=3,"host must have made actual repeated composition commits");
    auto unblocked=ask(first.window,ping);
    need(unblocked.ok && unblocked.result==pong,"host pump resumed after its own stress loop");
    std::printf("PASS stress: %ld host surface commits, host response timed out after %.2f ms (Win32=%lu). While busy, overlay pulse Commit round-trip %.2f ms and 6/6 independent heartbeats (max %.2f ms). Host recovered.\n",
        frames,blocked.milliseconds,blocked.error,mutation.milliseconds,worst);

    const HWND originalHost=first.window;
    const DWORD initialProcess=first.pid;
    need(first.stop(),"graceful WM_CLOSE must end only our original host process");
    need(!owns(originalHost,initialProcess),"original host window is gone");
    Host replacement;
    replacement.launch(executable,secondLeft,top,2);
    need(replacement.pid!=initialProcess,"replacement is a new owned host process");
    const auto moved=ask(cap,alignTo,static_cast<WPARAM>(secondLeft+hostW-rightInset-capW),static_cast<LPARAM>(top+hostH-capH));
    need(moved.ok && moved.result==1 && child.win.load()==cap && owns(cap,GetCurrentProcessId()),"same overlay HWND survives and repositions");
    own_capture(replacement,cap,navy2,ice,evidence+L"\\rebuilt.png","rebuilt host");
    const auto hp=ask(cap,ping);
    need(hp.ok && hp.result==pong && replacement.stop(),"owned replacement closes without force and capsule ping still works");
    child.stop();
    std::printf("PASS graceful rebuild: old PID=%lu, new PID=%lu, same capsule HWND until normal close; no process kill.\n",initialProcess,replacement.pid);
    std::printf("Scope: synthetic own windows only; no evidence of Explorer interaction, real taskbar/rounded click-through, physical GPU or anti-cheat compatibility.\n");
    return 0;
}
}
int wmain(int argc,wchar_t** argv) {
    wchar_t actions[24]{},runner[32]{};
    if(!GetEnvironmentVariableW(L"GITHUB_ACTIONS",actions,24)||lstrcmpW(actions,L"true")||
       !GetEnvironmentVariableW(L"RUNNER_ENVIRONMENT",runner,32)||lstrcmpW(runner,L"github-hosted")) {
        std::fprintf(stderr,"only a disposable hosted Windows runner is supported\n");return 2;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    try {
        if(argc==6 && std::wstring(argv[1])==L"--host") return child_host(argv[2],_wtoi(argv[3]),_wtoi(argv[4]),_wtoi(argv[5]));
        if(argc!=2) return 2;
        return run(argv[1]);
    } catch(std::exception const& e) {
        std::fprintf(stderr,"FAIL %s\n",e.what());return 1;
    }
}

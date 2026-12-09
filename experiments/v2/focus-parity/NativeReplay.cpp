// Only the native transport receiver for seven real upstream captured frames, not a lyrics renderer.
// No browser/CLR/native approximation; DComp presents equal 1:1 BGRA through WARP.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <d2d1_1.h>
#include <dcomp.h>
#include <dwmapi.h>
#include <psapi.h>
#include <tlhelp32.h>
#include <wrl/client.h>
#include <algorithm>
#include <chrono>
#include <cstdio>
#include <cstdlib>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include <vector>
using Microsoft::WRL::ComPtr;
using namespace std::chrono_literals;
namespace fs=std::filesystem;
using Tick=std::chrono::steady_clock;
static void require(bool ok,const char* message){if(!ok)throw std::runtime_error(message);}
static void hr(HRESULT n,const char* where){if(FAILED(n)){char b[240];std::snprintf(b,sizeof(b),"%s HRESULT 0x%08lX",where,(unsigned long)n);throw std::runtime_error(b);}}
static std::wstring env(const wchar_t* name){
    wchar_t s[32768]{}; auto k=GetEnvironmentVariableW(name,s,_countof(s)); return k>0&&k<_countof(s)?std::wstring{s}:std::wstring{};
}
static void pump(){MSG m{};while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)){TranslateMessage(&m);DispatchMessageW(&m);}}
static LRESULT CALLBACK Procedure(HWND h,UINT m,WPARAM w,LPARAM l){
    if(m==WM_ERASEBKGND)return 1;
    if(m==WM_PAINT){ValidateRect(h,nullptr);return 0;}  // no alternate painting route
    if(m==WM_MOUSEACTIVATE)return MA_NOACTIVATE;
    return DefWindowProcW(h,m,w,l);
}
struct Rect {
    int x{},y{},w{},h{},dpi{};
    size_t Size() const{return size_t(w)*size_t(h)*4;}
};
class Screen {
    HDC dc{},mem{};
    HBITMAP bitmap{};
    HGDIOBJ old{};
    void* pixels{};
public:
    explicit Screen(Rect r) {
        dc=GetDC(nullptr);require(dc!=nullptr,"real screen DC");
        mem=CreateCompatibleDC(dc);require(mem!=nullptr,"real capture DC");
        BITMAPINFO options{};
        auto& x=options.bmiHeader;x.biSize=sizeof(BITMAPINFOHEADER);x.biWidth=r.w;x.biHeight=-r.h;x.biPlanes=1;x.biBitCount=32;
        bitmap=CreateDIBSection(mem,&options,DIB_RGB_COLORS,&pixels,nullptr,0);
        require(bitmap&&pixels,"allocate known crop BGRA");
        old=SelectObject(mem,bitmap);require(old&&old!=HGDI_ERROR,"bind actual screen crop");
    }
    ~Screen(){
        if(old&&old!=HGDI_ERROR)SelectObject(mem,old);
        if(bitmap)DeleteObject(bitmap);
        if(mem)DeleteDC(mem);
        if(dc)ReleaseDC(nullptr,dc);
    }
    std::vector<unsigned char> real(HWND hwnd,Rect r) const{
        DWORD pid=0;require(GetWindowThreadProcessId(hwnd,&pid)!=0&&pid==GetCurrentProcessId()&&IsWindowVisible(hwnd),
            "native visibility/ownership only");
        RECT q{};
        require(GetWindowRect(hwnd,&q)!=0 && q.left==r.x&&q.top==r.y&&q.right==r.x+r.w&&q.bottom==r.y+r.h&&
                GetDpiForWindow(hwnd)==static_cast<UINT>(r.dpi),"native geometry or DPI does not match original");
        auto guard=[&](){
            for(int y=4;y<=r.h-4;y+=std::max(1,(r.h-8)/4))
            for(int x=4;x<=r.w-4;x+=std::max(1,(r.w-8)/8))
                require(WindowFromPoint({r.x+x,r.y+y})==hwnd,"native fixture unavailable or occluded; no offscreen substitute");
        };
        guard();hr(DwmFlush(),"native real DWM checkpoint");guard();
        require(BitBlt(mem,0,0,r.w,r.h,dc,r.x,r.y,SRCCOPY|CAPTUREBLT)!=0 && GdiFlush(),
            "native real screen fingerprint");
        auto p=static_cast<unsigned char*>(pixels);
        std::vector<unsigned char> result(p,p+r.Size());
        for(size_t i=3;i<result.size();i+=4)result[i]=255;
        guard();return result;
    }
};
class Native {
    ComPtr<ID3D11Device> d3d;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<ID2D1Factory1> factory;
    ComPtr<ID2D1Device> d2d;
    ComPtr<IDCompositionDesktopDevice> comp;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual2> visual;
    ComPtr<IDCompositionSurface> surface;
public:
    explicit Native(HWND window,Rect r){
        hr(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr,0,D3D11_SDK_VERSION,d3d.GetAddressOf(),nullptr,nullptr),"owned isolated WARP host");
        hr(d3d.As(&dxgi),"native device DXGI");
        hr(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,__uuidof(ID2D1Factory1),nullptr,
            reinterpret_cast<void**>(factory.GetAddressOf())),"native bitmap factory");
        hr(factory->CreateDevice(dxgi.Get(),d2d.GetAddressOf()),"native bitmap device");
        hr(DCompositionCreateDevice2(d2d.Get(),__uuidof(IDCompositionDesktopDevice),
            reinterpret_cast<void**>(comp.GetAddressOf())),"native desktop DComp");
        hr(comp->CreateTargetForHwnd(window,TRUE,target.GetAddressOf()),"native DComp target");
        hr(comp->CreateVisual(visual.GetAddressOf()),"native DComp visual");
        hr(comp->CreateSurface(r.w,r.h,DXGI_FORMAT_B8G8R8A8_UNORM,DXGI_ALPHA_MODE_IGNORE,surface.GetAddressOf()),"equal-sized native BGRA");
        hr(visual->SetContent(surface.Get()),"native texture binding");
        hr(target->SetRoot(visual.Get()),"native compositor attach");
    }
    void present(const std::vector<unsigned char>& data,Rect r){
        POINT offset{};
        ComPtr<ID2D1DeviceContext> c;
        hr(surface->BeginDraw(nullptr,__uuidof(ID2D1DeviceContext),reinterpret_cast<void**>(c.GetAddressOf()),&offset),
            "native upload exact frame");
        try {
            c->SetDpi(96,96);
            c->SetTransform(D2D1::Matrix3x2F::Translation(float(offset.x),float(offset.y)));
            c->SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
            c->SetPrimitiveBlend(D2D1_PRIMITIVE_BLEND_COPY);
            auto prop=D2D1::BitmapProperties1(D2D1_BITMAP_OPTIONS_NONE,
                D2D1::PixelFormat(DXGI_FORMAT_B8G8R8A8_UNORM,D2D1_ALPHA_MODE_IGNORE),96,96);
            ComPtr<ID2D1Bitmap1> original;
            hr(c->CreateBitmap(D2D1::SizeU(r.w,r.h),data.data(),r.w*4,&prop,original.GetAddressOf()),
                "native BGRA copy with no decode/scale/color approximation");
            auto dst=D2D1::RectF(0,0,float(r.w),float(r.h));
            c->DrawBitmap(original.Get(),&dst,1,D2D1_INTERPOLATION_MODE_NEAREST_NEIGHBOR,nullptr,nullptr);
            c->SetTransform(D2D1::Matrix3x2F::Identity());
        }catch(...){(void)surface->EndDraw();throw;}
        hr(surface->EndDraw(),"end native exact upload");
        hr(comp->Commit(),"commit native visible frame");
        hr(comp->WaitForCommitCompletion(),"native composition commit receipt");
    }
};
struct NativeWindow {
    HWND h{};
    explicit NativeWindow(Rect r){
        WNDCLASSW c{};c.hInstance=GetModuleHandleW(nullptr);c.lpszClassName=L"MelosV2FocusParityOwnedOnly";c.lpfnWndProc=Procedure;
        require(RegisterClassW(&c)!=0,"register only fixture-owned class");
        h=CreateWindowExW(WS_EX_TOPMOST|WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|WS_EX_NOREDIRECTIONBITMAP,
            c.lpszClassName,L"Focus native frame transport proof",WS_POPUP,r.x,r.y,r.w,r.h,nullptr,nullptr,c.hInstance,nullptr);
        require(h&&SetWindowPos(h,HWND_TOPMOST,0,0,0,0,SWP_SHOWWINDOW|SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE),
                "create/show only owned native window");pump();
    }
    ~NativeWindow(){if(h){DestroyWindow(h);pump();}}
};
static void artifact(const fs::path& file,Rect r,const std::vector<unsigned char>& data) {
    BITMAPFILEHEADER a{};a.bfType=0x4d42;a.bfOffBits=sizeof(a)+sizeof(BITMAPINFOHEADER);a.bfSize=a.bfOffBits+static_cast<DWORD>(data.size());
    BITMAPINFOHEADER b{};b.biSize=sizeof(b);b.biWidth=r.w;b.biHeight=-r.h;b.biPlanes=1;b.biBitCount=32;b.biSizeImage=static_cast<DWORD>(data.size());
    std::ofstream o(file,std::ios::binary);o.write(reinterpret_cast<char*>(&a),sizeof(a));o.write(reinterpret_cast<char*>(&b),sizeof(b));
    o.write(reinterpret_cast<const char*>(data.data()),data.size());require(bool(o),"native visible bitmap evidence");
}
static std::vector<unsigned char> raw(const fs::path& p,Rect r){
    require(fs::file_size(p)==r.Size(),"exact original decoded raster size");
    std::vector<unsigned char> data(r.Size());
    std::ifstream f(p,std::ios::binary);f.read(reinterpret_cast<char*>(data.data()),data.size());
    require(bool(f),"read original fixture frame");
    return data;
}
struct Delta{int pixels{},maxChannel{};};
static Delta compare(const std::vector<unsigned char>& a,const std::vector<unsigned char>& b){
    require(a.size()==b.size(),"same raw frame extent");
    Delta d{};
    for(size_t i=0;i<a.size();i+=4){
        const int val=std::max({std::abs(int(a[i])-int(b[i])),std::abs(int(a[i+1])-int(b[i+1])),std::abs(int(a[i+2])-int(b[i+2]))});
        if(val)d.pixels++;
        d.maxChannel=std::max(d.maxChannel,val);
    }
    return d;
}
static void measure(std::ofstream& f,const char* marker) {
    const DWORD us=GetCurrentProcessId();
    PROCESS_MEMORY_COUNTERS_EX counters{};counters.cb=sizeof(counters);
    require(GetProcessMemoryInfo(GetCurrentProcess(),reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&counters),sizeof(counters))!=0,
        "native process private commit");
    auto h=CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS,0);
    require(h!=INVALID_HANDLE_VALUE,"native process tree inventory");
    int direct=0;
    PROCESSENTRY32W row{};row.dwSize=sizeof(row);
    if(Process32FirstW(h,&row))do{if(row.th32ParentProcessID==us)direct++;}while(Process32NextW(h,&row));
    CloseHandle(h);require(direct==0,"native descriptive measurement unexpectedly had children");
    f<<"{\"stage\":\""<<marker<<"\",\"nativePrivateBytes\":"<<counters.PrivateUsage<<",\"nativeWorkingSetBytes\":"<<counters.WorkingSetSize
     <<",\"pid\":"<<us<<",\"directChildren\":"<<direct<<",\"scope\":\"pre-rendered BGRA replay; not equal workload\"}\n";
}
int wmain(int argc,wchar_t** argv){
    if(argc!=2||env(L"GITHUB_ACTIONS")!=L"true"||env(L"RUNNER_ENVIRONMENT")!=L"github-hosted"||
       env(L"GITHUB_REF")!=L"refs/heads/qa/v2-focus-parity-corpus-20261209")return 64;
    try{
        DWORD session=0; require(ProcessIdToSessionId(GetCurrentProcessId(),&session)&&session>0,"real disposable desktop only");
        auto root=fs::weakly_canonical(env(L"RUNNER_TEMP")).wstring();auto out=fs::weakly_canonical(argv[1]);
        require(!root.empty()&&out.wstring().starts_with(root+L"\\"),"only runner-temp fixture evidence");
        require(SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)!=0,"native process geometry awareness");
        struct Co{Co(){hr(CoInitializeEx(nullptr,COINIT_MULTITHREADED),"native COM");}~Co(){CoUninitialize();}} co;
        Rect g{};std::ifstream geo(out/"geometry.txt");geo>>g.x>>g.y>>g.w>>g.h>>g.dpi;
        require(bool(geo)&&g.w>=400&&g.w<=2560&&g.h>=300&&g.h<=1600&&g.dpi>0,"bounded same geometry");
        require(GetSystemMetrics(SM_CMONITORS)==1&&g.x==GetSystemMetrics(SM_XVIRTUALSCREEN)&&g.y==GetSystemMetrics(SM_YVIRTUALSCREEN)&&
          g.w==GetSystemMetrics(SM_CXVIRTUALSCREEN)&&g.h==GetSystemMetrics(SM_CYVIRTUALSCREEN),"same single mounted real monitor");
        std::ifstream list(out/"frames.txt");
        std::vector<std::string> labels;std::string s;
        while(std::getline(list,s)){
            if(!s.empty()&&s.back()=='\r')s.pop_back();
            require(!s.empty()&&s.size()<=40&&s.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_")==std::string::npos&&labels.size()<10,
                "only known local frame labels");labels.push_back(s);
        }
        require(labels==std::vector<std::string>{"gold_play_1","gold_play_2","gold_paused","gold_seek_next","gold_translation_off","gold_translation_restore","gold_resumed"},
            "exact seven original state witnesses");
        std::ofstream perf(out/"native-resources.ndjson");measure(perf,"native before DComp");
        std::ofstream result(out/"native-parity.ndjson");
        bool all=true,negative=false;
        {
            NativeWindow window(g);Native renderer(window.h,g);Screen screen(g);
            auto one=[&](const std::string& label,const std::vector<unsigned char>& sent,const std::vector<unsigned char>& reference,bool mutation){
                auto timer=Tick::now();renderer.present(sent,g);
                // Poll the real owned rectangle until the expected uploaded content (not the reference) is onscreen.
                // A mismatch stays a mismatch rather than falling back to an offscreen texture/readback.
                std::vector<unsigned char> pixels;Delta live{};
                for(int i=0;i<24;i++){
                    pump();pixels=screen.real(window.h,g);live=compare(pixels,sent);
                    if(!live.pixels)break;Sleep(16);
                }
                auto d=compare(pixels,reference);
                auto ms=std::chrono::duration<double,std::milli>(Tick::now()-timer).count();
                artifact(out/(label+".native.bmp"),g,pixels);
                std::string line="{\"checkpoint\":\""+label+"\",\"differentRgbPixels\":"+std::to_string(d.pixels)+
                    ",\"maxRgbChannelDelta\":"+std::to_string(d.maxChannel)+",\"displayUploadMismatches\":"+std::to_string(live.pixels)+
                    ",\"width\":"+std::to_string(g.w)+",\"height\":"+std::to_string(g.h)+",\"dpi\":"+std::to_string(g.dpi)+
                    ",\"syntheticNegative\":"+(mutation?"true":"false")+",\"displayReadbackMs\":"+std::to_string(ms)+"}";
                result<<line<<"\n";result.flush();std::printf("V2_VISIBLE_PARITY %s\n",line.c_str());std::fflush(stdout);
                if(mutation)negative=(live.pixels==0&&d.pixels==1&&d.maxChannel==128);
                else all=all&&!d.pixels&&!live.pixels;
            };
            for(const auto& label:labels){auto original=raw(out/(label+".bgra"),g);one(label,original,original,false);}
            measure(perf,"native visible replay last captured state");
            auto original=raw(out/(labels.front()+".bgra"),g);auto bad=original;
            const size_t changed=(size_t(g.w)*28+19)*4+2;bad.at(changed)^=0x80;
            one("one_pixel_negative",bad,original,true);
        }
        measure(perf,"native post window/graphics release");
        require(all&&negative,"exact pixel transport only is not proven; no parity claim or metric ranking");
        std::puts("V2_PASS_SCOPE: one-to-one native DComp display of real original captured frames only; no native live rendering or speed claim.");
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"V2_NATIVE_BLOCK: %s\n",e.what());return 1;}
}

// Isolated Spike 3 fixture: Native two-layer rendering + open/close resource observations.
// Every sampled display pixel is within a synthetic, topmost HWND owned by this process.
// This is a WARP test, not a GPU budget, presentation cadence, or production memory target.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_3.h>
#include <d2d1_1.h>
#include <dcomp.h>
#include <dwmapi.h>
#include <dwrite.h>
#include <wincodec.h>
#include <psapi.h>
#include <tlhelp32.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
using Microsoft::WRL::ComPtr;
using Clock=std::chrono::steady_clock;
using namespace std::chrono_literals;
using Pixel=std::uint32_t;
constexpr int width=640,height=360,scale=4,lowW=width/scale,lowH=height/scale;
constexpr int warmups=8, cycles=100;
constexpr Pixel guardColor=0x187c70,ink=0xf4f7ff;
constexpr wchar_t testClass[]=L"MelosV2LayerLifecycleSyntheticOnly";
constexpr wchar_t heading[]=L"Native text stays crisp";
constexpr wchar_t caption[]=L"Dual composition  /  synthetic lifecycle";
constexpr std::array<std::array<Pixel,2>,2> bgs{{
    {0x213950,0x3a526e}, {0x3c304c,0x644f60}
}};

void require(bool ok, const char* what) {
    if(!ok) throw std::runtime_error(what);
}
void check(HRESULT code,const char* what) {
    if(SUCCEEDED(code)) return;
    char error[256]{};
    std::snprintf(error,sizeof(error),"%s HRESULT=0x%08lX",what,static_cast<unsigned long>(code));
    throw std::runtime_error(error);
}
struct Com {
    Com() {check(CoInitializeEx(nullptr,COINIT_MULTITHREADED),"CoInitializeEx");}
    ~Com(){CoUninitialize();}
    Com(Com const&)=delete; Com& operator=(Com const&)=delete;
};
bool own(HWND hwnd) {
    DWORD pid=0;
    return hwnd && GetWindowThreadProcessId(hwnd,&pid)!=0 && pid==GetCurrentProcessId();
}
COLORREF winColor(Pixel pixel) {return RGB(BYTE(pixel>>16),BYTE(pixel>>8),BYTE(pixel));}
LRESULT CALLBACK windowProc(HWND hwnd,UINT msg,WPARAM wp,LPARAM lp) noexcept {
    if(msg==WM_NCCREATE) {
        const auto p=reinterpret_cast<CREATESTRUCTW const*>(lp);
        SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(p->lpCreateParams));
    }
    if(msg==WM_ERASEBKGND) return 1;
    if(msg==WM_PAINT) {
        // The color guard is GDI. The foreground has NO GDI paint fallback.
        if(GetWindowLongPtrW(hwnd,GWLP_USERDATA)) {
            PAINTSTRUCT ps{};
            if(HDC h=BeginPaint(hwnd,&ps)) {
                SetDCBrushColor(h,winColor(guardColor));
                FillRect(h,&ps.rcPaint,reinterpret_cast<HBRUSH>(GetStockObject(DC_BRUSH)));
                EndPaint(hwnd,&ps);
            }
        } else ValidateRect(hwnd,nullptr);
        return 0;
    }
    if(msg==WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    return DefWindowProcW(hwnd,msg,wp,lp);
}

struct Window {
    HWND hwnd=nullptr;
    Window()=default;
    Window(Window const&)=delete; Window& operator=(Window const&)=delete;
    ~Window(){ if(own(hwnd)) DestroyWindow(hwnd); }
    void create(int x,int y,bool guard) {
        const DWORD ex=WS_EX_TOPMOST|WS_EX_TOOLWINDOW|WS_EX_NOACTIVATE|(guard ? 0 : WS_EX_NOREDIRECTIONBITMAP);
        hwnd=CreateWindowExW(ex,testClass,guard?L"Synthetic color guard":L"Synthetic compositor",
            WS_POPUP,x,y,width,height,nullptr,nullptr,GetModuleHandleW(nullptr),
            guard?static_cast<void*>(this):nullptr);
        require(own(hwnd),"create only this process's test HWND");
    }
    void show() {
        require(own(hwnd),"show owned HWND");
        require(SetWindowPos(hwnd,HWND_TOPMOST,0,0,0,0,SWP_SHOWWINDOW|SWP_NOSIZE|SWP_NOMOVE|SWP_NOACTIVATE)!=0,
            "show owned topmost rectangle");
        UpdateWindow(hwnd);
    }
    void close() {
        const HWND old=hwnd;
        require(own(old) && DestroyWindow(old)!=0,"destroy only the owned test HWND");
        hwnd=nullptr;
        require(!IsWindow(old),"old HWND is gone");
    }
};
void pump() {
    MSG m{};
    while(PeekMessageW(&m,nullptr,0,0,PM_REMOVE)) {
        TranslateMessage(&m);
        DispatchMessageW(&m);
    }
}
void waiting(Clock::time_point end) {
    while(Clock::now()<end) {
        auto left=std::chrono::duration_cast<std::chrono::milliseconds>(end-Clock::now());
        DWORD timeout=static_cast<DWORD>(std::max<std::int64_t>(1,left.count()));
        MsgWaitForMultipleObjectsEx(0,nullptr,timeout,QS_ALLINPUT,MWMO_INPUTAVAILABLE);
        pump();
    }
}
void registerWindow() {
    WNDCLASSW c{};
    c.hInstance=GetModuleHandleW(nullptr);
    c.lpfnWndProc=windowProc;
    c.lpszClassName=testClass;
    require(RegisterClassW(&c)!=0,"register private window class");
}

class Graphics {
    ComPtr<ID3D11Device> d3d;
    ComPtr<IDXGIDevice> dxgi;
    ComPtr<ID2D1Factory1> factory;
    ComPtr<ID2D1Device> d2d;
    ComPtr<IDWriteFactory> font;
    ComPtr<IDWriteTextFormat> titleStyle, captionStyle;
public:
    ComPtr<IDCompositionDesktopDevice> comp;
    ComPtr<IDWriteTextLayout> title,captionLine;
    Graphics() {
        D3D_FEATURE_LEVEL feature{};
        check(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_WARP,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            nullptr,0,D3D11_SDK_VERSION,d3d.GetAddressOf(),&feature,nullptr),"D3D11 graphics (software WARP)");
        check(d3d.As(&dxgi),"QI DXGI");
        check(D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED,__uuidof(ID2D1Factory1),nullptr,
            reinterpret_cast<void**>(factory.GetAddressOf())),"create D2D factory");
        check(factory->CreateDevice(dxgi.Get(),d2d.GetAddressOf()),"create D2D device");
        check(DCompositionCreateDevice2(d2d.Get(),__uuidof(IDCompositionDesktopDevice),
            reinterpret_cast<void**>(comp.GetAddressOf())),"create desktop composition device");
        check(DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED,__uuidof(IDWriteFactory),
            reinterpret_cast<IUnknown**>(font.GetAddressOf())),"create DirectWrite factory");
        check(font->CreateTextFormat(L"Segoe UI",nullptr,DWRITE_FONT_WEIGHT_SEMI_BOLD,DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL,45.0f,L"en-US",titleStyle.GetAddressOf()),"create native-sized title format");
        check(font->CreateTextFormat(L"Segoe UI",nullptr,DWRITE_FONT_WEIGHT_NORMAL,DWRITE_FONT_STYLE_NORMAL,
            DWRITE_FONT_STRETCH_NORMAL,21.0f,L"en-US",captionStyle.GetAddressOf()),"create native-sized caption format");
        check(titleStyle->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP),"title one line");
        check(captionStyle->SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP),"caption one line");
        check(font->CreateTextLayout(heading,_countof(heading)-1,titleStyle.Get(),520,74,title.GetAddressOf()),
              "layout heading at 1:1");
        check(font->CreateTextLayout(caption,_countof(caption)-1,captionStyle.Get(),520,48,captionLine.GetAddressOf()),
              "layout caption at 1:1");
        DWRITE_TEXT_METRICS a{},b{};
        check(title->GetMetrics(&a),"measure native heading");
        check(captionLine->GetMetrics(&b),"measure native caption");
        require(a.lineCount==1 && b.lineCount==1 && a.width>100 && a.width<520 && b.width>100 && b.width<520,
            "exact DirectWrite fixture texts fit their native layout");
        std::printf("renderer WARP feature=0x%04X; native layout widths %.2f and %.2f pixels\n",
            static_cast<unsigned>(feature),a.width,b.width);
    }
    void sync() const {
        check(comp->Commit(),"commit owned compositor changes");
        check(comp->WaitForCommitCompletion(),"confirm compositor has processed our changes; not a frame counter");
    }
    void trim() const {
        ComPtr<IDXGIDevice3> device3;
        check(d3d.As(&device3),"QI IDXGIDevice3");
        device3->Trim();
    }
};

template<class Painter>
void draw(IDCompositionSurface* surface,Painter&& paint) {
    POINT offset{};
    ComPtr<ID2D1DeviceContext> c;
    check(surface->BeginDraw(nullptr,__uuidof(ID2D1DeviceContext),
        reinterpret_cast<void**>(c.GetAddressOf()),&offset),"BeginDraw owned layer");
    try {
        c->SetDpi(96,96);
        c->SetTransform(D2D1::Matrix3x2F::Translation(float(offset.x),float(offset.y)));
        c->SetAntialiasMode(D2D1_ANTIALIAS_MODE_ALIASED);
        c->SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        paint(c.Get(),offset);
        c->SetTransform(D2D1::Matrix3x2F::Identity());
    } catch(...) {
        (void)surface->EndDraw();
        throw;
    }
    check(surface->EndDraw(),"EndDraw owned layer");
}

class Layers {
    Graphics& gfx;
    Window window;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDCompositionVisual2> root,background,letters;
    ComPtr<IDCompositionSurface> bgBits,letterBits;
    ComPtr<IDCompositionScaleTransform> enlarger;
    bool textOn=true;
public:
    Layers(Graphics& g,int x,int y,int variant):gfx(g) {
        window.create(x,y,false);
        check(gfx.comp->CreateTargetForHwnd(window.hwnd,TRUE,target.GetAddressOf()),"own HWND target");
        check(gfx.comp->CreateVisual(root.GetAddressOf()),"create root");
        check(gfx.comp->CreateVisual(background.GetAddressOf()),"create background visual");
        check(gfx.comp->CreateVisual(letters.GetAddressOf()),"create independent text visual");
        check(gfx.comp->CreateSurface(lowW,lowH,DXGI_FORMAT_B8G8R8A8_UNORM,
              DXGI_ALPHA_MODE_PREMULTIPLIED,bgBits.GetAddressOf()),"allocate background at 160x90");
        check(gfx.comp->CreateSurface(width,height,DXGI_FORMAT_B8G8R8A8_UNORM,
              DXGI_ALPHA_MODE_PREMULTIPLIED,letterBits.GetAddressOf()),"allocate alpha text at 640x360");
        check(gfx.comp->CreateScaleTransform(enlarger.GetAddressOf()),"create only-background scale transform");
        check(enlarger->SetScaleX(float(scale)),"scale only background X");
        check(enlarger->SetScaleY(float(scale)),"scale only background Y");
        check(background->SetTransform(enlarger.Get()),"attach transform only to background");
        check(background->SetBitmapInterpolationMode(DCOMPOSITION_BITMAP_INTERPOLATION_MODE_LINEAR),
            "sample low-res background linearly");
        check(background->SetContent(bgBits.Get()),"attach background surface");
        check(letters->SetContent(letterBits.Get()),"attach transparent text surface at 1:1");
        draw(bgBits.Get(),[&](ID2D1DeviceContext* c,POINT){
            ComPtr<ID2D1SolidColorBrush> fill;
            check(c->CreateSolidColorBrush(D2D1::ColorF(bgs[variant][0]),fill.GetAddressOf()),"background brush");
            c->FillRectangle(D2D1::RectF(0,0,float(lowW/2),float(lowH)),fill.Get());
            fill->SetColor(D2D1::ColorF(bgs[variant][1]));
            c->FillRectangle(D2D1::RectF(float(lowW/2),0,float(lowW),float(lowH)),fill.Get());
        });
        draw(letterBits.Get(),[&](ID2D1DeviceContext* c,POINT offset){
            // Transparent pre-multiplied layer. Restrict Clear to the logical rectangle in case of a tiled surface.
            c->PushAxisAlignedClip(D2D1::RectF(0,0,float(width),float(height)),D2D1_ANTIALIAS_MODE_ALIASED);
            c->Clear(D2D1::ColorF(0u,0.0f));
            c->PopAxisAlignedClip();
            (void)offset;
            ComPtr<ID2D1SolidColorBrush> white;
            check(c->CreateSolidColorBrush(D2D1::ColorF(ink),white.GetAddressOf()),"text ink");
            c->DrawTextLayout(D2D1::Point2F(80,102),gfx.title.Get(),white.Get());
            c->DrawTextLayout(D2D1::Point2F(80,190),gfx.captionLine.Get(),white.Get());
            c->FillRectangle(D2D1::RectF(24,24,26,26),white.Get());
        });
        check(root->AddVisual(background.Get(),FALSE,nullptr),"background bottom layer");
        check(root->AddVisual(letters.Get(),TRUE,background.Get()),"text above the low-res background");
        check(target->SetRoot(root.Get()),"set two-layer root");
        gfx.sync();
        window.show();
    }
    HWND actual() const {return window.hwnd;}
    void toggleText(bool on) {
        require(on!=textOn,"change only the text visual");
        if(on) check(root->AddVisual(letters.Get(),TRUE,background.Get()),"restore text visual");
        else check(root->RemoveVisual(letters.Get()),"remove only text visual");
        gfx.sync();
        textOn=on;
    }
    void close() {
        check(target->SetRoot(nullptr),"detach all layers from target");
        gfx.sync();
        letters.Reset();background.Reset();root.Reset();target.Reset();
        bgBits.Reset();letterBits.Reset();enlarger.Reset();
        window.close();
    }
};

bool rgbClose(Pixel a,Pixel b,int tolerance=8) {
    for(unsigned s:{0u,8u,16u}) if(std::abs(int((a>>s)&255u)-int((b>>s)&255u))>tolerance) return false;
    return true;
}
Pixel blend(Pixel a,Pixel b,int k) {
    Pixel ret=0;
    for(unsigned s:{0u,8u,16u}) {
        const auto lo=(a>>s)&255u, hi=(b>>s)&255u;
        ret|=((lo*(16-k)+hi*k+8u)/16u)<<s;
    }
    return ret;
}
bool bright(Pixel c) {return ((c>>16)&255u)>=210 && ((c>>8)&255u)>=210 && (c&255u)>=210;}

class Readback {
    HDC screen{},mem{};
    HBITMAP dib{};
    HGDIOBJ old{};
    const Pixel* data{};
public:
    Readback() {
        screen=GetDC(nullptr);
        require(screen!=nullptr,"accessible compositor output DC (no offscreen fallback)");
        mem=CreateCompatibleDC(screen);
        require(mem!=nullptr,"create readback DC");
        BITMAPINFO bi{};
        bi.bmiHeader.biSize=sizeof(BITMAPINFOHEADER);
        bi.bmiHeader.biWidth=width;bi.bmiHeader.biHeight=-height;bi.bmiHeader.biPlanes=1;
        bi.bmiHeader.biBitCount=32;bi.bmiHeader.biCompression=BI_RGB;
        void* raw=nullptr;
        dib=CreateDIBSection(mem,&bi,DIB_RGB_COLORS,&raw,nullptr,0);
        require(dib && raw,"allocate fixed readback DIB");
        data=static_cast<Pixel const*>(raw);
        old=SelectObject(mem,dib);
        require(old && old!=HGDI_ERROR,"select DIB");
    }
    ~Readback() {
        if(old && old!=HGDI_ERROR) SelectObject(mem,old);
        if(dib) DeleteObject(dib);
        if(mem) DeleteDC(mem);
        if(screen) ReleaseDC(nullptr,screen);
    }
    bool grab(HWND hwnd,int x,int y) {
        require(own(hwnd)&&IsWindowVisible(hwnd),"read only the known own visible crop");
        RECT r{};
        require(GetWindowRect(hwnd,&r)!=0 && r.left==x && r.top==y &&
            r.right==x+width && r.bottom==y+height,"verify exact owned crop is in bounds");
        pump();
        // Never sample/save foreign windows; if an ambient modal covers a test anchor, wait or fail closed.
        for(POINT c:std::array<POINT,5>{{{x+6,y+6},{x+width-7,y+6},{x+width/2,y+height/2},
             {x+6,y+height-7},{x+width-7,y+height-7}}}) {
            if(WindowFromPoint(c)!=hwnd) return false;
        }
        check(DwmFlush(),"actual compositor synchronization");
        require(BitBlt(mem,0,0,width,height,screen,x,y,SRCCOPY|CAPTUREBLT)!=0,"capture only test-owned rectangle");
        GdiFlush();
        return true;
    }
    Pixel at(int x,int y) const {return data[y*width+x]&0xffffffu;}
    int brightCount(int x1,int y1,int x2,int y2) const {
        int count=0;
        for(int j=y1;j<y2;j++) for(int i=x1;i<x2;i++) if(bright(at(i,j))) count++;
        return count;
    }
    bool guard() const {
        return rgbClose(at(8,12),guardColor) && rgbClose(at(24,24),guardColor) &&
               rgbClose(at(90,130),guardColor) && rgbClose(at(width-12,height-12),guardColor);
    }
    bool background(int v) const {
        return rgbClose(at(10,10),bgs[v][0]) && rgbClose(at(width/2-24,height-20),bgs[v][0]) &&
            rgbClose(at(width/2+24,height-20),bgs[v][1]) && rgbClose(at(width-12,10),bgs[v][1]);
    }
    bool marker(int v) const {
        for(int j=22;j<=27;j++) for(int i=22;i<=27;i++) {
            const auto expected=(i>=24 && i<=25 && j>=24 && j<=25)?ink:bgs[v][0];
            if(!rgbClose(at(i,j),expected)) return false;
        }
        return true;
    }
    bool foreground(int v,int& titleWhite,int& captionWhite) const {
        if(!background(v)||!marker(v)) return false;
        titleWhite=brightCount(78,102,610,175);
        captionWhite=brightCount(78,190,610,238);
        return titleWhite>=800 && captionWhite>=230;
    }
    std::vector<Pixel> backgroundOnly(int v,int& transition) const {
        // Ablation also builds a validated reference for fail-closed picture export.
        std::vector<Pixel> reference;
        for(int i=0;i<width;i++) {
            const Pixel p=at(i,height-20);
            const Pixel l=bgs[v][0],r=bgs[v][1];
            bool match=false;
            if(i<width/2-scale) match=rgbClose(p,l,6);
            else if(i>width/2+scale) match=rgbClose(p,r,6);
            else {
                if(!rgbClose(p,l,3)&&!rgbClose(p,r,3)) transition++;
                for(int k=0;k<=16;k++) if(rgbClose(p,blend(l,r,k),6)) {match=true;break;}
            }
            require(match,"ablation centerline contains only the known scaled backdrop, not any foreign window");
            for(int j=0;j<height;j++) {
                require(rgbClose(at(i,j),p,6),"ablation full crop has only the known backdrop");
            }
            reference.push_back(p);
        }
        return reference;
    }
    bool belongsToFixture(std::vector<Pixel> const& bg) const {
        if(bg.size()!=width) return false;
        for(int j=0;j<height;j++) for(int i=0;i<width;i++) {
            const Pixel p=at(i,j);
            if(rgbClose(p,bg[i],6)) continue;
            const bool textArea=(i>=78 && i<610 && ((j>=102 && j<175)||(j>=190 && j<238))) ||
                (i>=24 && i<=25 && j>=24 && j<=25);
            if(!textArea) return false;
            bool match=false;
            for(int k=1;k<=16;k++) if(rgbClose(p,blend(bg[i],ink,k),12)) {match=true;break;}
            if(!match) return false;
        }
        return true;
    }
    void evidence(std::wstring const& name,std::vector<Pixel> const& backgroundRef) const {
        require(belongsToFixture(backgroundRef),"refuse PNG write when any pixel falls outside the synthetic palette/geometry");
        ComPtr<IWICImagingFactory> factory;
        check(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,__uuidof(IWICImagingFactory),
            reinterpret_cast<void**>(factory.GetAddressOf())),"WIC factory");
        ComPtr<IWICStream> stream;
        check(factory->CreateStream(stream.GetAddressOf()),"WIC output stream");
        check(stream->InitializeFromFilename(name.c_str(),GENERIC_WRITE),"WIC owned proof file");
        ComPtr<IWICBitmapEncoder> enc;
        check(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,enc.GetAddressOf()),"WIC PNG");
        check(enc->Initialize(stream.Get(),WICBitmapEncoderNoCache),"initialize PNG");
        ComPtr<IWICBitmapFrameEncode> frame;
        check(enc->CreateNewFrame(frame.GetAddressOf(),nullptr),"WIC PNG frame");
        check(frame->Initialize(nullptr),"initialize PNG frame");
        check(frame->SetSize(width,height),"PNG fixed crop size");
        WICPixelFormatGUID fmt=GUID_WICPixelFormat24bppBGR;
        check(frame->SetPixelFormat(&fmt),"PNG pixel format");
        require(IsEqualGUID(fmt,GUID_WICPixelFormat24bppBGR)!=0,"exact PNG output format");
        std::vector<BYTE> rgb;
        rgb.reserve(width*height*3);
        for(int j=0;j<height;j++) for(int i=0;i<width;i++) {
            const auto p=at(i,j);
            rgb.push_back(BYTE(p));rgb.push_back(BYTE(p>>8));rgb.push_back(BYTE(p>>16));
        }
        check(frame->WritePixels(height,width*3,static_cast<UINT>(rgb.size()),rgb.data()),"encode confirmed synthetic pixels");
        check(frame->Commit(),"commit image frame");check(enc->Commit(),"commit synthetic PNG");
    }
};

template<class Predicate>
double visible(Readback& read,HWND hwnd,int x,int y,Predicate&& predicate,const char* stage) {
    const auto start=Clock::now(),deadline=start+3s;
    do {
        if(read.grab(hwnd,x,y)&&predicate()) {
            return std::chrono::duration<double,std::milli>(Clock::now()-start).count();
        }
        waiting(Clock::now()+12ms);
    } while(Clock::now()<deadline);
    std::fprintf(stderr,"fixture colors %06X %06X marker %06X ; luma titles %d / %d\n",
        read.at(10,10),read.at(width-12,10),read.at(24,24),
        read.brightCount(78,102,610,175),read.brightCount(78,190,610,238));
    throw std::runtime_error(std::string("did not observe actual owned composition at ")+stage);
}

DWORD threadCountSelf() {
    const HANDLE list=CreateToolhelp32Snapshot(TH32CS_SNAPTHREAD,0);
    require(list!=INVALID_HANDLE_VALUE,"read own native thread count");
    THREADENTRY32 item{};item.dwSize=sizeof(item);
    BOOL ok=Thread32First(list,&item);
    DWORD count=0;
    while(ok) {
        if(item.th32OwnerProcessID==GetCurrentProcessId()) count++;
        item.dwSize=sizeof(item);
        ok=Thread32Next(list,&item);
    }
    const auto end=GetLastError();
    CloseHandle(list);
    require(count!=0 && end==ERROR_NO_MORE_FILES,"thread count available");
    return count;
}
unsigned long long timeValue(FILETIME v) {
    ULARGE_INTEGER u{};u.LowPart=v.dwLowDateTime;u.HighPart=v.dwHighDateTime;
    return u.QuadPart;
}
struct Metric {
    unsigned long long privateBytes, workingSet, cpu100ns;
    DWORD handles,threads,gdi,user;
};
struct Csv {
    FILE* out{};
    Clock::time_point origin=Clock::now();
    explicit Csv(std::wstring const& path) {
        require(_wfopen_s(&out,path.c_str(),L"wb")==0 && out,"open restricted metrics CSV");
        std::fprintf(out,"phase,cycle,elapsed_ms,private_bytes,working_set_bytes,handles,threads,gdi,user,cpu_100ns,transition_ms\n");
    }
    ~Csv(){if(out) std::fclose(out);}
    Metric take(const char* phase,int cycle=0,double duration=0) {
        HANDLE self=GetCurrentProcess();
        PROCESS_MEMORY_COUNTERS_EX m{};m.cb=sizeof(m);
        DWORD handles{};
        const DWORD threads=threadCountSelf();
        require(GetProcessMemoryInfo(self,reinterpret_cast<PROCESS_MEMORY_COUNTERS*>(&m),sizeof(m))!=0,"native process memory counters");
        require(GetProcessHandleCount(self,&handles)!=0,"native process handle count");
        FILETIME c{},d{},s{},u{};
        require(GetProcessTimes(self,&c,&d,&s,&u)!=0,"native process CPU counter");
        Metric m0{m.PrivateUsage,m.WorkingSetSize,timeValue(s)+timeValue(u),handles,threads,
                  GetGuiResources(self,GR_GDIOBJECTS),GetGuiResources(self,GR_USEROBJECTS)};
        const auto elapsed=std::chrono::duration<double,std::milli>(Clock::now()-origin).count();
        std::fprintf(out,"%s,%d,%.3f,%llu,%llu,%lu,%lu,%lu,%lu,%llu,%.3f\n",phase,cycle,elapsed,
            m0.privateBytes,m0.workingSet,m0.handles,m0.threads,m0.gdi,m0.user,m0.cpu100ns,duration);
        std::fflush(out);
        return m0;
    }
};
int run(std::wstring base) {
    static_assert(sizeof(void*)==8,"native x64 fixture");
    require(SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2)!=0,"native per-monitor pixel geometry");
    BOOL enabled=FALSE;check(DwmIsCompositionEnabled(&enabled),"read live DWM availability");
    require(enabled!=FALSE,"actual DWM required");
    const int sw=GetSystemMetrics(SM_CXSCREEN),sh=GetSystemMetrics(SM_CYSCREEN);
    require(sw>=width+24 && sh>=height+24,"interactive VM viewport too small for the bounded proof");
    const int x=(sw-width)/2,y=(sh-height)/2;
    std::printf("display=%dx%d, owned crop=%dx%d, background=%dx%d, alpha text=%dx%d, no refresh measurement\n",
        sw,sh,width,height,lowW,lowH,width,height);
    Com com;
    registerWindow();
    Csv csv(base+L"\\samples.csv");
    Window guard;
    guard.create(x,y,true);guard.show();
    Readback read;
    auto guardVisible=[&]{return visible(read,guard.hwnd,x,y,[&]{return read.guard();},"close / guard");};
    guardVisible();
    csv.take("boot_before_graphics");
    auto g=std::make_unique<Graphics>();
    csv.take("shared_graphics_ready");

    {
        Layers control(*g,x,y,0);
        int a=0,b=0,transition=0;
        visible(read,control.actual(),x,y,[&]{return read.foreground(0,a,b);},"first foreground");
        csv.take("ablation_with_text");
        control.toggleText(false);
        visible(read,control.actual(),x,y,[&]{
            return read.background(0)&&read.brightCount(0,0,width,height)==0;
        },"text detached, backdrop remains");
        auto reference=read.backgroundOnly(0,transition);
        require(transition>0,"visible interpolation between real low-res background pixels");
        std::printf("PASS ablation: native bright text disappears; %d interpolated edge samples; background unaffected\n",transition);
        control.toggleText(true);
        visible(read,control.actual(),x,y,[&]{return read.foreground(0,a,b);},"text restored");
        std::printf("PASS dual layer proof: native 2x2 mark with unchanged neighbors, bright text pixels heading=%d caption=%d\n",a,b);
        // Only export one bounded known-artwork crop. Unexpected edge/color means metric run still
        // proceeds but no image bytes are ever saved. The actual on-screen assertions remain mandatory.
        if(read.belongsToFixture(reference)) read.evidence(base+L"\\owned-layers.png",reference);
        else std::puts("PNG not captured: full crop did not satisfy exact fixture-only color policy.");
        control.close();
        guardVisible();
    }

    for(int i=1;i<=warmups+cycles;i++) {
        const bool warm=i<=warmups;
        const int k=warm?i:i-warmups;
        const int variant=i%2;
        int a=0,b=0;
        const auto t=Clock::now();
        Layers session(*g,x,y,variant);
        visible(read,session.actual(),x,y,[&]{return read.foreground(variant,a,b);},"measured foreground and fresh background");
        const auto openMs=std::chrono::duration<double,std::milli>(Clock::now()-t).count();
        csv.take(warm?"warm_open":"cycle_open",k,openMs);
        const auto closed=Clock::now();
        session.close();
        guardVisible();
        csv.take(warm?"warm_closed":"cycle_closed",k,std::chrono::duration<double,std::milli>(Clock::now()-closed).count());
        if(!warm && k%20==0) std::printf("PASS %d / %d real own-window open/close checks, alternating backdrop\n",k,cycles);
    }

    {
        Layers idle(*g,x,y,1);
        int a=0,b=0;
        const auto assertStill=[&]{return visible(read,idle.actual(),x,y,[&]{return read.foreground(1,a,b);},"static idle content");};
        assertStill();
        const auto until=Clock::now();
        csv.take("idle_visible",0);
        for(int s=1;s<=12;s++){waiting(until+std::chrono::seconds(s));csv.take("idle_visible",s);}
        assertStill();
        idle.close();
        guardVisible();
    }
    const auto closed=Clock::now();
    csv.take("closed_reuse_device",0);
    for(int s=1;s<=24;s++){waiting(closed+std::chrono::seconds(s));csv.take("closed_reuse_device",s);}
    guardVisible();
    // Explicit diagnostic trim is distinct from natural window close. Same shared device still alive.
    g->trim();
    waiting(Clock::now()+3s);
    csv.take("closed_after_explicit_trim");
    g.reset();
    const auto released=Clock::now();
    csv.take("closed_after_device_release",0);
    for(int s=1;s<=6;s++){waiting(released+std::chrono::seconds(s));csv.take("closed_after_device_release",s);}
    {
        // Prove full recreation also works after trimming and dropping the shared device.
        auto fresh=std::make_unique<Graphics>();
        Layers re(*fresh,x,y,0);
        int a=0,b=0;
        visible(read,re.actual(),x,y,[&]{return read.foreground(0,a,b);},"new graphics, actual foreground");
        csv.take("fresh_device_rebuild");
        re.close();
        guardVisible();
    }
    csv.take("done");
    guard.close();
    std::puts("PASS actual 100 measured open/close pairs + 8 warm-up, ablation, static idle and graphics rebuild. No presentation-rate claim.");
    return 0;
}
}
int wmain(int argc,wchar_t** argv) {
    setvbuf(stdout,nullptr,_IONBF,0);
    setvbuf(stderr,nullptr,_IONBF,0);
    try {
        require(argc==2,"provide dedicated evidence path");
        return run(argv[1]);
    } catch(std::exception const& e) {
        std::fprintf(stderr,"FAIL: %s\n",e.what());
        return 1;
    }
}

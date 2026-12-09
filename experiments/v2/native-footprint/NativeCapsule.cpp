// Isolated Win32/C++/WinRT proof. No external-process hooks, private media structures, or media controls.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <cstdint>
#include <chrono>
#include <string_view>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.Control.h>

namespace {
constexpr std::uint32_t kAbi = 2;
constexpr int kWidth = 336;
constexpr int kHeight = 54;
constexpr COLORREF kBackdrop = RGB(22, 27, 34);
constexpr COLORREF kAccent = RGB(94, 218, 186);
constexpr wchar_t kClass[] = L"MelosV2Spike2.CloudCapsule";

struct MediaObservation {
    std::uint32_t abi;
    std::int32_t status;
    std::uint32_t sessionCount;
    std::uint32_t hasCurrent;
    std::int32_t playbackStatus;
    std::uint32_t metadataRead;
    std::uint32_t titlePresent, fixtureMatched, fixturePlaying, fixturePosition5s, fixtureDuration75s;
};
struct CapsuleObservation {
    std::uint32_t abi;
    std::uint32_t ownsHwnd;
    std::uint32_t shownWithoutActivation;
    std::uint32_t roundedRegion;
    std::uint32_t painted;
    std::uint32_t accentPixel;
    std::uint32_t dpi;
    std::uint32_t clickCount;
    std::uint32_t destroyed;
};
static_assert(sizeof(MediaObservation) == 44);
static_assert(sizeof(CapsuleObservation) == 36);
using Sink = std::int32_t (__cdecl*)(void*, std::uint32_t, std::uint32_t, std::uint32_t);

struct WindowState {
    bool hasMedia;
    std::uint32_t paints;
    std::uint32_t clicks;
};
void render(HDC dc, WindowState const& s) noexcept {
    RECT frame{0, 0, kWidth, kHeight};
    HBRUSH backdrop = CreateSolidBrush(kBackdrop);
    if (backdrop) {
        FillRect(dc, &frame, backdrop);
        DeleteObject(backdrop);
    }
    RECT swatch{17, 16, 29, 38};
    HBRUSH accent = CreateSolidBrush(kAccent);
    if (accent) {
        FillRect(dc, &swatch, accent);
        DeleteObject(accent);
    }
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(234, 240, 242));
    HGDIOBJ oldFont = SelectObject(dc, GetStockObject(DEFAULT_GUI_FONT));
    RECT text{42, 0, kWidth - 12, kHeight};
    DrawTextW(dc, s.hasMedia ? L"Melos V2  |  Media session available" : L"Melos V2  |  Ready, no media session",
        -1, &text, DT_SINGLELINE | DT_VCENTER | DT_NOPREFIX | DT_END_ELLIPSIS);
    if (oldFont && oldFont != HGDI_ERROR) SelectObject(dc, oldFont);
}
LRESULT CALLBACK window_proc(HWND hwnd, UINT message, WPARAM wp, LPARAM lp) noexcept {
    if (message == WM_NCCREATE) {
        auto const *cs = reinterpret_cast<CREATESTRUCTW const*>(lp);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(cs->lpCreateParams));
    }
    auto *state = reinterpret_cast<WindowState*>(GetWindowLongPtrW(hwnd, GWLP_USERDATA));
    if (state) {
        if (message == WM_PAINT) {
            PAINTSTRUCT ps{};
            HDC dc = BeginPaint(hwnd, &ps);
            if (dc) { render(dc, *state); ++state->paints; }
            EndPaint(hwnd, &ps);
            return 0;
        }
        if (message == WM_PRINTCLIENT) {
            render(reinterpret_cast<HDC>(wp), *state);
            return 0;
        }
        if (message == WM_LBUTTONUP) {
            ++state->clicks;
            return 0;
        }
    }
    return DefWindowProcW(hwnd, message, wp, lp);
}

bool verify_own_accent(HWND hwnd) noexcept {
    HDC dc = CreateCompatibleDC(nullptr);
    if (!dc) return false;
    BITMAPINFO bi{};
    bi.bmiHeader.biSize = sizeof(BITMAPINFOHEADER);
    bi.bmiHeader.biWidth = kWidth;
    bi.bmiHeader.biHeight = -kHeight;
    bi.bmiHeader.biPlanes = 1;
    bi.bmiHeader.biBitCount = 32;
    bi.bmiHeader.biCompression = BI_RGB;
    void* pixels = nullptr;
    HBITMAP bmp = CreateDIBSection(dc, &bi, DIB_RGB_COLORS, &pixels, nullptr, 0);
    if (!bmp) { DeleteDC(dc); return false; }
    HGDIOBJ saved = SelectObject(dc, bmp);
    SendMessageW(hwnd, WM_PRINTCLIENT, reinterpret_cast<WPARAM>(dc), PRF_CLIENT);
    const bool ok = GetPixel(dc, 22, 22) == kAccent && GetPixel(dc, 50, 6) == kBackdrop;
    if (saved && saved != HGDI_ERROR) SelectObject(dc, saved);
    DeleteObject(bmp);
    DeleteDC(dc);
    return ok;
}
} // namespace

extern "C" __declspec(dllexport) std::uint32_t __cdecl melos_spike2_abi() noexcept { return kAbi; }

extern "C" __declspec(dllexport) std::int32_t __cdecl melos_spike2_read_media(
    MediaObservation* out, std::uint32_t bytes, wchar_t const* ownFixtureTitle) noexcept {
    constexpr std::int32_t invalid = static_cast<std::int32_t>(E_INVALIDARG);
    if (!out || bytes != sizeof(*out)) return invalid;
    *out = MediaObservation{kAbi, 0, 0, 0, -1, 0, 0, 0, 0, 0, 0};
    // The host invokes this synchronously from its console main thread before creating a window. No callbacks are
    // subscribed on this apartment. Only counts, status and a Boolean are sent to the host, not any metadata text.
    bool initialized = false;
    try {
        winrt::init_apartment(winrt::apartment_type::multi_threaded);
        initialized = true;
        using winrt::Windows::Media::Control::GlobalSystemMediaTransportControlsSessionManager;
        auto mgr = GlobalSystemMediaTransportControlsSessionManager::RequestAsync().get();
        if (!mgr) winrt::throw_hresult(E_UNEXPECTED);
        for (unsigned attempt = 0; attempt < (ownFixtureTitle ? 24u : 1u); ++attempt) {
            auto sessions = mgr.GetSessions();
            out->sessionCount = sessions.Size();
            auto current = mgr.GetCurrentSession();
            out->hasCurrent = current ? 1u : 0u;
            if (!ownFixtureTitle) {
                if (current) {
                    out->playbackStatus = static_cast<std::int32_t>(current.GetPlaybackInfo().PlaybackStatus());
                    auto properties = current.TryGetMediaPropertiesAsync().get();
                    if (properties) {
                        out->metadataRead = 1;
                        out->titlePresent = properties.Title().empty() ? 0u : 1u;
                    }
                }
                break;
            }
            // Only an exact unique synthetic title satisfies this positive check; no metadata is printed.
            for (auto const& session : sessions) {
                try {
                    auto properties = session.TryGetMediaPropertiesAsync().get();
                    if (!properties) continue;
                    const auto title = properties.Title();
                    if (std::wstring_view{title.c_str(),title.size()} != std::wstring_view{ownFixtureTitle}) continue;
                    auto const playback = session.GetPlaybackInfo().PlaybackStatus();
                    auto const timeline = session.GetTimelineProperties();
                    out->playbackStatus = static_cast<std::int32_t>(playback);
                    out->metadataRead = 1;
                    out->titlePresent = 1;
                    out->fixtureMatched = 1;
                    out->fixturePlaying = (playback == winrt::Windows::Media::Control::GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing) ? 1u : 0u;
                    out->fixturePosition5s = timeline.Position() == std::chrono::seconds(5) ? 1u : 0u;
                    out->fixtureDuration75s = (timeline.EndTime() - timeline.StartTime()) == std::chrono::seconds(75) ? 1u : 0u;
                    break;
                } catch (winrt::hresult_error const&) {
                    // Ephemeral sessions may vanish during enumeration; exact fixture nonvisibility still fails.
                }
            }
            if (out->fixtureMatched && out->fixturePlaying && out->fixturePosition5s && out->fixtureDuration75s) break;
            Sleep(250);
        }
        if (ownFixtureTitle && !(out->fixtureMatched && out->fixturePlaying && out->fixturePosition5s && out->fixtureDuration75s))
            out->status = static_cast<std::int32_t>(HRESULT_FROM_WIN32(ERROR_NOT_FOUND));
    } catch (winrt::hresult_error const& error) {
        out->status = static_cast<std::int32_t>(error.code().value);
    } catch (...) {
        out->status = static_cast<std::int32_t>(E_FAIL);
    }
    if (initialized) winrt::uninit_apartment();
    return out->status;
}
extern "C" __declspec(dllexport) std::int32_t __cdecl melos_spike2_capsule(
    CapsuleObservation* out, std::uint32_t bytes, std::uint32_t hasMedia, Sink callback, void* context) noexcept {
    if (!out || bytes != sizeof(*out) || !callback || !context) return static_cast<std::int32_t>(E_INVALIDARG);
    *out = CapsuleObservation{kAbi, 0, 0, 0, 0, 0, 0, 0, 0};
    const HINSTANCE instance = GetModuleHandleW(nullptr);
    WNDCLASSEXW cls{};
    cls.cbSize = sizeof(cls);
    cls.hInstance = instance;
    cls.lpfnWndProc = window_proc;
    cls.lpszClassName = kClass;
    if (!RegisterClassExW(&cls)) return -100;
    WindowState state{hasMedia != 0, 0, 0};
    const HWND previousForeground = GetForegroundWindow();
    const HWND window = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_TOPMOST | WS_EX_NOACTIVATE, kClass,
        L"Melos V2 isolated native spike", WS_POPUP, 32, 32, kWidth, kHeight,
        nullptr, nullptr, instance, &state);
    if (!window) {
        UnregisterClassW(kClass, instance);
        return -101;
    }
    DWORD pid{};
    const DWORD tid = GetWindowThreadProcessId(window, &pid);
    out->ownsHwnd = (pid == GetCurrentProcessId() && tid == GetCurrentThreadId()) ? 1u : 0u;
    HRGN region = CreateRoundRectRgn(0, 0, kWidth + 1, kHeight + 1, 28, 28);
    if (region && SetWindowRgn(window, region, FALSE)) { out->roundedRegion = 1; }
    else if (region) { DeleteObject(region); }
    ShowWindow(window, SW_SHOWNOACTIVATE);
    out->shownWithoutActivation = IsWindowVisible(window) && GetForegroundWindow() != window
        && (!previousForeground || GetForegroundWindow() == previousForeground) ? 1u : 0u;
    UpdateWindow(window);
    out->painted = state.paints;
    out->accentPixel = verify_own_accent(window) ? 1u : 0u;
    out->dpi = GetDpiForWindow(window);
    // Synthetic local message to our own HWND, not OS-wide input. The function never stores callback/context;
    // all callbacks happen on this thread during this call, and no callback follows a reported rejection.
    std::int32_t sinkStatus = callback(context, 1, pid, tid);
    if (sinkStatus == 0) {
        SendMessageW(window, WM_LBUTTONUP, 0, MAKELPARAM(20, 22));
        out->clickCount = state.clicks;
        sinkStatus = callback(context, 2, pid, tid);
    }
    out->destroyed = DestroyWindow(window) && !IsWindow(window) ? 1u : 0u;
    UnregisterClassW(kClass, instance);
    if (sinkStatus == 0) sinkStatus = callback(context, 3, pid, tid);
    return sinkStatus == 0 ? 0 : static_cast<std::int32_t>(E_ABORT);
}

#include "wire.hpp"
#include "resource.h"
#include "memo-provider.hpp"
#include <ole2.h>
#include <shellapi.h>
#include <cerrno>
#include <cstdio>
#include <cstdlib>
#include <cwchar>
#include <limits>
#include <mutex>
#include <thread>

using namespace spike4;

namespace {
constexpr UINT kReceiveResult = WM_APP + 1;

struct StartArgs {
    std::wstring path;
    DWORD hostPid{};
    LONGLONG launchTicks{};
};

struct Apartment {
    HRESULT status = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    ~Apartment() { if (SUCCEEDED(status)) CoUninitialize(); }
};

struct Ui {
    StartArgs args;
    Handle stop{CreateEventW(nullptr, TRUE, FALSE, nullptr)};
    std::thread worker;
    std::mutex gate;
    std::wstring result;
    bool responseOk = false;
    bool isLoaded = false;
    bool pending = false;
    bool accessibleEdit = false;
};

bool Parse(std::wstring_view hostArg, std::wstring_view startArg, StartArgs& args) {
    if (hostArg.empty() || startArg.empty()) return false;
    const auto numeric = [](wchar_t c) { return c >= L'0' && c <= L'9'; };
    if (!std::all_of(hostArg.begin(), hostArg.end(), numeric) || !std::all_of(startArg.begin(), startArg.end(), numeric))
        return false;
    errno = 0;
    const auto pid = std::wcstoull(hostArg.data(), nullptr, 10);
    const auto ticks = std::wcstoll(startArg.data(), nullptr, 10);
    if (errno || pid == 0 || pid > MAXDWORD || ticks < 0) return false;
    args.hostPid = static_cast<DWORD>(pid);
    args.launchTicks = ticks;
    return true;
}

void Trace(const char* stage, DWORD code = 0) {
    char line[160]{};
    const auto count = std::snprintf(line, sizeof(line), "UI_TRACE %s code=%lu\n", stage, code);
    if (count <= 0 || count >= static_cast<int>(sizeof(line))) return;
    const auto out = GetStdHandle(STD_OUTPUT_HANDLE);
    DWORD written;
    if (out && out != INVALID_HANDLE_VALUE) WriteFile(out, line, static_cast<DWORD>(count), &written, nullptr);
}

void ReportReady(HWND dialog, const StartArgs& args) {
    LARGE_INTEGER now{}, frequency{};
    if (!QueryPerformanceCounter(&now) || !QueryPerformanceFrequency(&frequency) || frequency.QuadPart <= 0)
        return;
    const auto edit = GetDlgItem(dialog, IDC_MEMO);
    const bool enabled = IsWindowEnabled(edit) != FALSE;
    const bool visible = IsWindowVisible(edit) != FALSE;
    const double elapsed = args.launchTicks > 0 && now.QuadPart >= args.launchTicks
        ? 1000.0 * static_cast<double>(now.QuadPart - args.launchTicks) / static_cast<double>(frequency.QuadPart)
        : -1.0;
    char line[180]{};
    const auto count = std::snprintf(line, sizeof(line),
        "UI_READY startToUsableMs=%.3f enabled=%d visible=%d\n", elapsed, enabled, visible);
    if (count > 0 && count < static_cast<int>(sizeof(line))) {
        const auto out = GetStdHandle(STD_OUTPUT_HANDLE);
        DWORD wrote;
        if (out && out != INVALID_HANDLE_VALUE) WriteFile(out, line, static_cast<DWORD>(count), &wrote, nullptr);
    }
}

bool QueryOrUpdate(Ui& ui, Frame& request, std::wstring& payload) {
    const auto deadline = GetTickCount64() + kExchangeMs;
    while (Remaining(deadline) && WaitForSingleObject(ui.stop.value, 0) == WAIT_TIMEOUT) {
        Handle client(CreateFileW(ui.args.path.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
            OPEN_EXISTING, FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr));
        if (client) {
            ULONG pid{};
            if (!GetNamedPipeServerProcessId(client.value, &pid) || pid != ui.args.hostPid) {
                Trace("wrong-or-unverified-host", pid);
                return false;
            }
            Frame reply{};
            if (!Send(client.value, ui.stop.value, request, deadline)) {
                Trace("request-not-sent", GetLastError());
                return false;
            }
            if (Receive(client.value, ui.stop.value, reply, deadline) != ReadResult::Ok) {
                Trace("response-not-read", GetLastError());
                return false;
            }
            if (reply.bytes[0] != kOk || !DecodeMemo(reply, payload)) {
                Trace("invalid-response", reply.bytes[0]);
                return false;
            }
            return true;
        }
        const auto err = GetLastError();
        if (err != ERROR_PIPE_BUSY && err != ERROR_FILE_NOT_FOUND) {
            Trace("pipe-open-failed", err);
            return false;
        }
        WaitForSingleObject(ui.stop.value, 15);
    }
    Trace("pipe-wait-expired");
    return false;
}

void Status(HWND wnd, const wchar_t* text) {
    SetDlgItemTextW(wnd, IDC_STATUS, text);
}

void StartRequest(HWND wnd, Ui& ui, Frame request) {
    if (ui.pending) return;
    if (ui.worker.joinable()) ui.worker.join();
    ui.pending = true;
    EnableWindow(GetDlgItem(wnd, IDOK), FALSE);
    Status(wnd, ui.isLoaded ? L"Saving..." : L"Loading...");
    try {
        ui.worker = std::thread([wnd, &ui, request]() mutable {
            bool ok{};
            std::wstring value;
            try { ok = QueryOrUpdate(ui, request, value); }
            catch (...) { ok = false; }
            {
                std::lock_guard lock(ui.gate);
                ui.responseOk = ok;
                ui.result = std::move(value);
            }
            if (WaitForSingleObject(ui.stop.value, 0) == WAIT_TIMEOUT)
                PostMessageW(wnd, kReceiveResult, 0, 0);
        });
    } catch (...) {
        ui.pending = false;
        EnableWindow(GetDlgItem(wnd, IDOK), ui.isLoaded);
        Status(wnd, L"Could not start the request.");
    }
}

INT_PTR CALLBACK Dialog(HWND wnd, UINT message, WPARAM w, LPARAM l) {
    if (message == WM_INITDIALOG) {
        SetWindowLongPtrW(wnd, DWLP_USER, l);
        auto ui = reinterpret_cast<Ui*>(l);
        ui->accessibleEdit = InstallMemoProvider(GetDlgItem(wnd, IDC_MEMO));
        SendDlgItemMessageW(wnd, IDC_MEMO, EM_SETLIMITTEXT, kMaxMemoUnits, 0);
        EnableWindow(GetDlgItem(wnd, IDC_MEMO), FALSE);
        EnableWindow(GetDlgItem(wnd, IDOK), FALSE);
        return TRUE;
    }

    auto ui = reinterpret_cast<Ui*>(GetWindowLongPtrW(wnd, DWLP_USER));
    if (!ui) return FALSE;
    switch (message) {
    case kReceiveResult: {
        if (ui->worker.joinable()) ui->worker.join(); // PostMessage is the worker's final operation
        ui->pending = false;
        std::wstring result;
        bool ok;
        {
            std::lock_guard lock(ui->gate);
            ok = ui->responseOk;
            result.swap(ui->result);
        }
        if (!ok) {
            Status(wnd, L"Host unavailable or result rejected.");
            EnableWindow(GetDlgItem(wnd, IDOK), ui->isLoaded);
            return TRUE;
        }
        const bool initial = !ui->isLoaded;
        ui->isLoaded = true;
        if (initial) SetDlgItemTextW(wnd, IDC_MEMO, result.c_str());
        EnableWindow(GetDlgItem(wnd, IDC_MEMO), TRUE);
        EnableWindow(GetDlgItem(wnd, IDOK), TRUE);
        Status(wnd, initial ? L"Ready" : L"Saved");
        if (initial) {
            SetFocus(GetDlgItem(wnd, IDC_MEMO));
            UpdateWindow(wnd);
            ReportReady(wnd, ui->args);
        }
        return TRUE;
    }
    case WM_COMMAND:
        if (LOWORD(w) == IDCANCEL) {
            DestroyWindow(wnd);
            return TRUE;
        }
        if (LOWORD(w) == IDOK && ui->isLoaded && !ui->pending) {
            const auto edit = GetDlgItem(wnd, IDC_MEMO);
            const auto length = GetWindowTextLengthW(edit);
            wchar_t text[kMaxMemoUnits + 1]{};
            if (length > kMaxMemoUnits) {
                Status(wnd, L"Memo is too long.");
                return TRUE;
            }
            GetWindowTextW(edit, text, kMaxMemoUnits + 1);
            Frame request{};
            if (BuildMemoFrame(kSet, text, request)) StartRequest(wnd, *ui, request);
            else Status(wnd, L"Enter a non-empty memo of up to 64 characters.");
            return TRUE;
        }
        break;
    case WM_CLOSE:
        DestroyWindow(wnd);
        return TRUE;
    case WM_DESTROY:
        Trace("window-destroy");
        SetEvent(ui->stop.value);
        PostQuitMessage(0);
        return TRUE;
    }
    return FALSE;
}
} // namespace

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    int argc{};
    auto argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return 64;
    Apartment com;
    Ui ui;
    bool good = false;
    if (argc == 4) {
        ui.args.path = PipePath(argv[1]);
        good = !ui.args.path.empty() && Parse(argv[2], argv[3], ui.args);
    }
    LocalFree(argv);
    if (!good || !ui.stop || FAILED(com.status)) {
        Trace("bad-launch-arguments", static_cast<DWORD>(argc));
        return 64;
    }
    SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    const auto wnd = CreateDialogParamW(instance, MAKEINTRESOURCEW(IDD_SETTINGS), nullptr,
        Dialog, reinterpret_cast<LPARAM>(&ui));
    if (!wnd) {
        Trace("could-not-create-dialog", GetLastError());
        return 2;
    }
    if (!ui.accessibleEdit) {
        Trace("could-not-install-edit-provider");
        DestroyWindow(wnd);
        return 2;
    }
    ShowWindow(wnd, SW_SHOWNORMAL);
    Trace("dialog-created");
    Frame read{};
    read.size = 1;
    read.bytes[0] = kGet;
    StartRequest(wnd, ui, read);
    MSG msg{};
    BOOL get;
    while ((get = GetMessageW(&msg, nullptr, 0, 0)) > 0) {
        if (!IsDialogMessageW(wnd, &msg)) {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }
    }
    SetEvent(ui.stop.value);
    if (ui.worker.joinable()) ui.worker.join();
    const auto code = get < 0 ? 2 : static_cast<int>(msg.wParam);
    Trace("dialog-loop-exit", static_cast<DWORD>(code));
    return code;
}

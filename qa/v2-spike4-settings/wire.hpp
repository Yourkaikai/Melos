#pragma once
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <string>
#include <string_view>

namespace spike4 {
static_assert(sizeof(void*) == 8 && sizeof(DWORD) == 4, "Windows x64 fixture only");

constexpr DWORD kMaxFrame = 256; // 1 opcode/status byte + at most 255 UTF-8 bytes
constexpr int kMaxMemoUnits = 64;
constexpr BYTE kGet = 1, kSet = 2, kOk = 0, kInvalid = 1;
constexpr ULONGLONG kExchangeMs = 1200;
constexpr ULONGLONG kIndefinite = ~0ull;

struct Handle {
    HANDLE value = nullptr;
    explicit Handle(HANDLE h = nullptr) : value(h) {}
    ~Handle() { if (*this) CloseHandle(value); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
    explicit operator bool() const { return value && value != INVALID_HANDLE_VALUE; }
};

struct Frame {
    DWORD size = 0;
    std::array<BYTE, kMaxFrame> bytes{};
};

inline std::wstring PipePath(std::wstring_view nonce) {
    if (nonce.size() != 32 || !std::all_of(nonce.begin(), nonce.end(), [](wchar_t c) {
            return (c >= L'0' && c <= L'9') || (c >= L'a' && c <= L'f');
        })) return {};
    return LR"(\\.\pipe\MelosSpike4-)" + std::wstring(nonce);
}

inline DWORD Remaining(ULONGLONG deadline) {
    if (deadline == kIndefinite) return INFINITE;
    const auto now = GetTickCount64();
    return deadline > now ? static_cast<DWORD>(deadline - now) : 0;
}

inline bool Await(HANDLE file, OVERLAPPED& ov, HANDLE stop, ULONGLONG deadline, DWORD& n) {
    const HANDLE both[]{stop, ov.hEvent};
    if (WaitForMultipleObjects(2, both, FALSE, Remaining(deadline)) == WAIT_OBJECT_0 + 1)
        return GetOverlappedResult(file, &ov, &n, FALSE) != FALSE;
    // Do not destroy a stack OVERLAPPED while Windows still owns it.
    CancelIoEx(file, &ov);
    GetOverlappedResult(file, &ov, &n, TRUE);
    return false;
}

inline bool Exact(HANDLE file, HANDLE stop, void* data, DWORD size, bool write, ULONGLONG deadline) {
    auto cursor = static_cast<BYTE*>(data);
    Handle done(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!done) return false;
    while (size != 0 && Remaining(deadline) != 0 && WaitForSingleObject(stop, 0) == WAIT_TIMEOUT) {
        ResetEvent(done.value);
        OVERLAPPED ov{};
        ov.hEvent = done.value;
        DWORD n = 0;
        const auto completed = write
            ? WriteFile(file, cursor, size, &n, &ov)
            : ReadFile(file, cursor, size, &n, &ov);
        if (completed) {
            if (!GetOverlappedResult(file, &ov, &n, FALSE)) return false;
        } else if (GetLastError() != ERROR_IO_PENDING || !Await(file, ov, stop, deadline, n)) {
            return false;
        }
        if (!n || n > size) return false;
        cursor += n;
        size -= n;
    }
    return size == 0;
}

enum class ReadResult { Ok, WireFailed, BadLength };

inline ReadResult Receive(HANDLE file, HANDLE stop, Frame& frame, ULONGLONG deadline) {
    if (!Exact(file, stop, &frame.size, sizeof(frame.size), false, deadline)) return ReadResult::WireFailed;
    if (!frame.size || frame.size > kMaxFrame) return ReadResult::BadLength;
    if (!Exact(file, stop, frame.bytes.data(), frame.size, false, deadline)) return ReadResult::WireFailed;
    return ReadResult::Ok;
}

inline bool Send(HANDLE file, HANDLE stop, Frame& frame, ULONGLONG deadline) {
    return frame.size && frame.size <= kMaxFrame &&
        Exact(file, stop, &frame.size, sizeof(frame.size), true, deadline) &&
        Exact(file, stop, frame.bytes.data(), frame.size, true, deadline);
}

inline bool ValidMemo(std::wstring_view text) {
    return !text.empty() && text.size() <= kMaxMemoUnits &&
        text.find_first_not_of(L' ') != std::wstring_view::npos &&
        std::none_of(text.begin(), text.end(), [](wchar_t c) { return c < 0x20 || c == 0x7f; });
}

inline bool BuildMemoFrame(BYTE command, std::wstring_view text, Frame& result) {
    if (!ValidMemo(text)) return false;
    auto bytes = WideCharToMultiByte(CP_UTF8, WC_ERR_INVALID_CHARS, text.data(), static_cast<int>(text.size()),
        reinterpret_cast<char*>(result.bytes.data() + 1), kMaxFrame - 1, nullptr, nullptr);
    if (!bytes) return false;
    result.bytes[0] = command;
    result.size = 1 + static_cast<DWORD>(bytes);
    return true;
}

inline bool DecodeMemo(const Frame& input, std::wstring& result) {
    if (input.size < 2 || input.size > kMaxFrame) return false;
    wchar_t unicode[kMaxMemoUnits]{};
    const auto n = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS,
        reinterpret_cast<const char*>(input.bytes.data() + 1), static_cast<int>(input.size - 1),
        unicode, kMaxMemoUnits);
    std::wstring_view candidate(unicode, static_cast<size_t>(n));
    if (!n || !ValidMemo(candidate)) return false;
    result.assign(candidate);
    return true;
}
} // namespace spike4

#include "wire.hpp"
#include <Aclapi.h>
#include <sddl.h>
#include <cstdio>
#include <cwchar>
#include <vector>

using namespace spike4;

namespace {
HANDLE gStop = nullptr;
BOOL WINAPI OnConsoleControl(DWORD event) {
    if (event == CTRL_C_EVENT || event == CTRL_BREAK_EVENT) {
        if (gStop) SetEvent(gStop);
        return TRUE;
    }
    return FALSE;
}

struct LocalMemory {
    HLOCAL value = nullptr;
    ~LocalMemory() { if (value) LocalFree(value); }
};

bool Connect(HANDLE pipe, HANDLE stop) {
    Handle done(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!done) return false;
    OVERLAPPED ov{};
    ov.hEvent = done.value;
    if (ConnectNamedPipe(pipe, &ov)) return true;
    const auto err = GetLastError();
    if (err == ERROR_PIPE_CONNECTED) return true; // the client won the initial connect race
    if (err != ERROR_IO_PENDING) return false;
    DWORD unused{};
    return Await(pipe, ov, stop, kIndefinite, unused);
}

bool InspectOwnDacl(HANDLE pipe, PSID user) {
    PACL acl = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    const auto err = GetSecurityInfo(pipe, SE_KERNEL_OBJECT, DACL_SECURITY_INFORMATION,
        nullptr, nullptr, &acl, nullptr, &sd);
    LocalMemory release{sd};
    if (err != ERROR_SUCCESS || !acl || !IsValidAcl(acl) || acl->AceCount != 1) return false;
    void* first = nullptr;
    if (!GetAce(acl, 0, &first) || !first) return false;
    const auto rule = static_cast<ACCESS_ALLOWED_ACE*>(first);
    PSID sid = &rule->SidStart;
    return rule->Header.AceType == ACCESS_ALLOWED_ACE_TYPE && IsValidSid(sid) && EqualSid(sid, user);
}

void Exchange(HANDLE pipe, HANDLE stop, std::wstring& memo, bool& holdFirstGet) {
    const auto deadline = GetTickCount64() + kExchangeMs;
    Frame sent{}, received{};
    const auto read = Receive(pipe, stop, received, deadline);
    if (read == ReadResult::WireFailed) return;
    sent.size = 1;
    sent.bytes[0] = kInvalid;
    if (read == ReadResult::Ok) {
        if (received.bytes[0] == kGet && received.size == 1) {
            if (holdFirstGet) {
                holdFirstGet = false;
                // Only the disposable host's fault-injection mode; no change to the normal boundary.
                std::fputs("HOST_TEST_RECEIVED_GET_NO_REPLY\n", stdout);
                std::fflush(stdout);
                WaitForSingleObject(stop, 5000);
                return;
            }
            BuildMemoFrame(kOk, memo, sent);
        }
        else if (received.bytes[0] == kSet) {
            std::wstring candidate;
            if (DecodeMemo(received, candidate) && BuildMemoFrame(kOk, candidate, sent))
                memo = std::move(candidate); // no setting path, no persistence, one synthetic field
        }
    }
    if (!Send(pipe, stop, sent, deadline)) return;
    // Give the client time to consume its reply without FlushFileBuffers (which can wait indefinitely).
    BYTE unused{};
    Exact(pipe, stop, &unused, 1, false, GetTickCount64() + 250);
}
} // namespace

int wmain(int argc, wchar_t** argv) {
    if (argc != 2 && argc != 3) return 64;
    bool holdFirstGet = argc == 3 && std::wcscmp(argv[2], L"--hold-first-get") == 0;
    if (argc == 3 && !holdFirstGet) return 64;
    const auto path = PipePath(argv[1]);
    if (path.empty()) return 64;
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return 2;
    Handle query(token);
    DWORD bufferSize{};
    GetTokenInformation(query.value, TokenUser, nullptr, 0, &bufferSize);
    if (!bufferSize) return 2;
    std::vector<BYTE> tokenData(bufferSize);
    if (!GetTokenInformation(query.value, TokenUser, tokenData.data(), bufferSize, &bufferSize)) return 2;
    const auto user = reinterpret_cast<TOKEN_USER*>(tokenData.data())->User.Sid;
    LPWSTR userString = nullptr;
    if (!ConvertSidToStringSidW(user, &userString)) return 2;
    LocalMemory text{userString};
    const auto sddl = std::wstring(L"D:P(A;;GA;;;") + userString + L")";
    PSECURITY_DESCRIPTOR descriptor{};
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl.c_str(), SDDL_REVISION_1, &descriptor, nullptr))
        return 2;
    LocalMemory security{descriptor};
    SECURITY_ATTRIBUTES attributes{sizeof(SECURITY_ATTRIBUTES), descriptor, FALSE};
    Handle pipe(CreateNamedPipeW(path.c_str(),
        PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
        1, 512, 512, 50, &attributes));
    if (!pipe) {
        std::fprintf(stderr, "CreateNamedPipeW failed: %lu\n", GetLastError());
        return 2;
    }
    if (!InspectOwnDacl(pipe.value, user)) {
        std::fputs("Kernel DACL is not the expected sole current-user ACE.\n", stderr);
        return 3;
    }

    Handle stop(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!stop) return 2;
    gStop = stop.value;
    SetConsoleCtrlHandler(OnConsoleControl, TRUE);
    std::string note = "HOST_READY sidOnlyAcl=1 remoteClientsFlag=reject maxInstances=1 frameLimit=256\n";
    std::fputs(note.c_str(), stdout);
    std::fflush(stdout);
    std::wstring memo = L"Seed memo";
    while (Connect(pipe.value, stop.value)) {
        Exchange(pipe.value, stop.value, memo, holdFirstGet);
        DisconnectNamedPipe(pipe.value);
    }
    SetConsoleCtrlHandler(OnConsoleControl, FALSE);
    gStop = nullptr;
    return WaitForSingleObject(stop.value, 0) == WAIT_OBJECT_0 ? 0 : 2;
}

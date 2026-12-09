#define NOMINMAX
#include <windows.h>
#include <ole2.h>
#include <UIAutomation.h>
#include <cwchar>

namespace {
template<class T>
struct Ref {
    T* value{};
    ~Ref() { if (value) value->Release(); }
};

struct Apartment {
    HRESULT status = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    ~Apartment() { if (SUCCEEDED(status)) CoUninitialize(); }
};

struct String {
    BSTR value{};
    ~String() { SysFreeString(value); }
};
} // namespace

// Runner helper only. This asks the OS's normal UI Automation providers, not the app via a private test hook.
extern "C" __declspec(dllexport) int WINAPI ProbeEdit(
    HWND hwnd, wchar_t* buffer, DWORD capacity, const wchar_t* optionalValue, int setValue, int* controlType, int* namedMemo) {
    if (!IsWindow(hwnd) || !buffer || capacity < 2 || !controlType || !namedMemo) return 0;
    buffer[0] = L'\0';
    *controlType = 0;
    *namedMemo = 0;
    Apartment com;
    if (FAILED(com.status) && com.status != RPC_E_CHANGED_MODE) return 0;
    Ref<IUIAutomation> automation;
    if (FAILED(CoCreateInstance(__uuidof(CUIAutomation), nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(&automation.value)))) return 0;
    Ref<IUIAutomationElement> edit;
    if (FAILED(automation.value->ElementFromHandle(hwnd, &edit.value))) return 0;
    CONTROLTYPEID type{};
    if (SUCCEEDED(edit.value->get_CurrentControlType(&type))) *controlType = type;
    String name;
    if (SUCCEEDED(edit.value->get_CurrentName(&name.value)) && name.value && std::wcscmp(name.value, L"Memo") == 0)
        *namedMemo = 1;
    const auto copy = [&](const String& result) {
        return result.value && SysStringLen(result.value) < capacity &&
            wcscpy_s(buffer, capacity, result.value) == 0;
    };

    String replacement;
    if (setValue && (!optionalValue || !(replacement.value = SysAllocString(optionalValue)))) return 0;

    Ref<IUIAutomationValuePattern> value;
    if (SUCCEEDED(edit.value->GetCurrentPatternAs(UIA_ValuePatternId, IID_PPV_ARGS(&value.value))) && value.value &&
        (!setValue || SUCCEEDED(value.value->SetValue(replacement.value)))) {
        String current;
        if (SUCCEEDED(value.value->get_CurrentValue(&current.value)) && copy(current)) return 1;
    }

    Ref<IUIAutomationLegacyIAccessiblePattern> msaa;
    if (SUCCEEDED(edit.value->GetCurrentPatternAs(UIA_LegacyIAccessiblePatternId, IID_PPV_ARGS(&msaa.value))) && msaa.value &&
        (!setValue || SUCCEEDED(msaa.value->SetValue(replacement.value)))) {
        String current;
        if (SUCCEEDED(msaa.value->get_CurrentValue(&current.value)) && copy(current)) return 2;
    }

    Ref<IUIAutomationTextPattern> text;
    Ref<IUIAutomationTextRange> document;
    if (!setValue && SUCCEEDED(edit.value->GetCurrentPatternAs(UIA_TextPatternId, IID_PPV_ARGS(&text.value))) && text.value &&
        SUCCEEDED(text.value->get_DocumentRange(&document.value)) && document.value) {
        String current;
        if (SUCCEEDED(document.value->GetText(static_cast<int>(capacity - 1), &current.value)) && copy(current)) return 3;
    }
    return 0;
}

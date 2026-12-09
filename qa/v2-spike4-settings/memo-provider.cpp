#include "memo-provider.hpp"
#include <ole2.h>
#include <UIAutomation.h>
#include <commctrl.h>
#include <atomic>
#include <cwchar>
#include <new>

namespace {
constexpr UINT_PTR kSubclass = 1;

class MemoProvider final : public IRawElementProviderSimple, public IValueProvider {
public:
    explicit MemoProvider(HWND edit) : edit_(edit) {}
    void Disconnect() { edit_.store(nullptr, std::memory_order_release); }
    ULONG STDMETHODCALLTYPE AddRef() override { return ++refs_; }
    ULONG STDMETHODCALLTYPE Release() override {
        const auto n = --refs_;
        if (!n) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == __uuidof(IUnknown) || id == __uuidof(IRawElementProviderSimple))
            *out = static_cast<IRawElementProviderSimple*>(this);
        else if (id == __uuidof(IValueProvider))
            *out = static_cast<IValueProvider*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE get_ProviderOptions(ProviderOptions* options) override {
        if (!options) return E_POINTER;
        *options = static_cast<ProviderOptions>(ProviderOptions_ServerSideProvider | ProviderOptions_UseComThreading);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPatternProvider(PATTERNID id, IUnknown** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (!edit_) return UIA_E_ELEMENTNOTAVAILABLE;
        if (id == UIA_ValuePatternId) {
            *out = static_cast<IValueProvider*>(this);
            AddRef();
        }
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetPropertyValue(PROPERTYID id, VARIANT* out) override {
        if (!out) return E_POINTER;
        VariantInit(out);
        const auto edit = edit_.load(std::memory_order_acquire);
        if (!edit) return UIA_E_ELEMENTNOTAVAILABLE;
        switch (id) {
        case UIA_ControlTypePropertyId:
            out->vt = VT_I4;
            out->lVal = UIA_EditControlTypeId;
            return S_OK;
        case UIA_NamePropertyId:
        case UIA_AutomationIdPropertyId:
            out->bstrVal = SysAllocString(id == UIA_NamePropertyId ? L"Memo" : L"1001");
            if (!out->bstrVal) return E_OUTOFMEMORY;
            out->vt = VT_BSTR;
            return S_OK;
        case UIA_IsEnabledPropertyId:
        case UIA_IsKeyboardFocusablePropertyId:
            out->vt = VT_BOOL;
            out->boolVal = IsWindowVisible(edit) && IsWindowEnabled(edit) ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        case UIA_HasKeyboardFocusPropertyId: {
            GUITHREADINFO info{};
            info.cbSize = sizeof(info);
            const auto tid = GetWindowThreadProcessId(edit, nullptr);
            out->vt = VT_BOOL;
            out->boolVal = tid && GetGUIThreadInfo(tid, &info) && info.hwndFocus == edit ? VARIANT_TRUE : VARIANT_FALSE;
            return S_OK;
        }
        case UIA_IsControlElementPropertyId:
        case UIA_IsContentElementPropertyId:
            out->vt = VT_BOOL;
            out->boolVal = VARIANT_TRUE;
            return S_OK;
        default:
            return S_OK; // Native host still owns geometry and window navigation.
        }
    }
    HRESULT STDMETHODCALLTYPE get_HostRawElementProvider(IRawElementProviderSimple** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        const auto edit = edit_.load(std::memory_order_acquire);
        return edit ? UiaHostProviderFromHwnd(edit, out) : UIA_E_ELEMENTNOTAVAILABLE;
    }
    HRESULT STDMETHODCALLTYPE get_IsReadOnly(BOOL* out) override {
        if (!out) return E_POINTER;
        const auto edit = edit_.load(std::memory_order_acquire);
        if (!edit) return UIA_E_ELEMENTNOTAVAILABLE;
        *out = !IsWindowEnabled(edit) || (GetWindowLongPtrW(edit, GWL_STYLE) & ES_READONLY) != 0;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE get_Value(BSTR* out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        const auto edit = edit_.load(std::memory_order_acquire);
        if (!edit) return UIA_E_ELEMENTNOTAVAILABLE;
        wchar_t buffer[spike4::kMaxMemoUnits + 1]{};
        DWORD_PTR n{};
        if (!SendMessageTimeoutW(edit, WM_GETTEXT, ARRAYSIZE(buffer), reinterpret_cast<LPARAM>(buffer),
            SMTO_BLOCK | SMTO_ABORTIFHUNG, 400, &n)) return E_FAIL;
        if (n >= ARRAYSIZE(buffer)) return E_FAIL;
        *out = SysAllocStringLen(buffer, static_cast<UINT>(n));
        return *out ? S_OK : E_OUTOFMEMORY;
    }
    HRESULT STDMETHODCALLTYPE SetValue(LPCWSTR next) override {
        const auto edit = edit_.load(std::memory_order_acquire);
        if (!edit) return UIA_E_ELEMENTNOTAVAILABLE;
        if (!IsWindowEnabled(edit)) return UIA_E_ELEMENTNOTENABLED;
        const auto n = next ? wcsnlen_s(next, spike4::kMaxMemoUnits + 1) : 0;
        if (!next || n > spike4::kMaxMemoUnits) return E_INVALIDARG;
        DWORD_PTR accepted{};
        return SendMessageTimeoutW(edit, WM_SETTEXT, 0, reinterpret_cast<LPARAM>(next),
            SMTO_BLOCK | SMTO_ABORTIFHUNG, 400, &accepted) && accepted ? S_OK : E_FAIL;
    }

private:
    std::atomic<ULONG> refs_{1};
    std::atomic<HWND> edit_;
};

LRESULT CALLBACK MemoSubclass(HWND edit, UINT message, WPARAM w, LPARAM l, UINT_PTR id, DWORD_PTR data) {
    auto provider = reinterpret_cast<MemoProvider*>(data);
    switch (message) {
    case WM_GETOBJECT:
        if (static_cast<LONG>(l) == UiaRootObjectId)
            return UiaReturnRawElementProvider(edit, w, l, provider);
        break;
    case WM_DESTROY:
        provider->Disconnect();
        UiaDisconnectProvider(static_cast<IRawElementProviderSimple*>(provider));
        UiaReturnRawElementProvider(edit, 0, 0, nullptr);
        break;
    case WM_NCDESTROY:
        RemoveWindowSubclass(edit, MemoSubclass, id);
        provider->Release();
        break;
    }
    return DefSubclassProc(edit, message, w, l);
}
} // namespace

bool InstallMemoProvider(HWND edit) {
    auto provider = new (std::nothrow) MemoProvider(edit);
    if (!provider) return false;
    if (!edit || !SetWindowSubclass(edit, MemoSubclass, kSubclass, reinterpret_cast<DWORD_PTR>(provider))) {
        provider->Release();
        return false;
    }
    return true;
}

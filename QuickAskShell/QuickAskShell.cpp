#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <wrl.h>
#include <wrl/module.h>
#include <appmodel.h>
#include <strsafe.h>

using namespace Microsoft::WRL;

#ifndef QUICK_ASK_CLASS_ID
#define QUICK_ASK_CLASS_ID "D4537B5C-4DF8-4B3F-96E6-3B450B013A82"
#endif
class __declspec(uuid(QUICK_ASK_CLASS_ID)) QuickAskCommand final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand, IObjectWithSite>
{
    ComPtr<IUnknown> site;
    bool IsHidden() const
    {
        wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH + 1], marker[MAX_PATH];
        UINT32 size = ARRAYSIZE(family);
        if (GetCurrentPackageFamilyName(&size, family) != ERROR_SUCCESS) return false;
        PWSTR local = nullptr;
        if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData, KF_FLAG_NO_PACKAGE_REDIRECTION, nullptr, &local))) return false;
        HRESULT result = StringCchPrintfW(marker, ARRAYSIZE(marker), L"%s\\Packages\\%s\\LocalCache\\quick-ask-off-explorer", local, family);
        CoTaskMemFree(local);
        return SUCCEEDED(result) && GetFileAttributesW(marker) != INVALID_FILE_ATTRIBUTES;
    }
public:
    IFACEMETHODIMP SetSite(IUnknown* value) override { site = value; return S_OK; }
    IFACEMETHODIMP GetSite(REFIID iid, void** value) override { if (!site) { *value = nullptr; return E_FAIL; } return site.CopyTo(iid, value); }
    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* title) override { return SHStrDupW(L"\u95ee\u95eeRAI\uff1f", title); }
    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override
    {
        if (!icon) return E_POINTER;
        *icon = nullptr;
        const wchar_t suffix[] = L"\\CXRAIHelper.exe,0";
        UINT32 length = 0;
        LONG status = GetCurrentPackagePath(&length, nullptr);
        if (status != ERROR_INSUFFICIENT_BUFFER) return HRESULT_FROM_WIN32(status);
        PWSTR path = static_cast<PWSTR>(CoTaskMemAlloc((length + ARRAYSIZE(suffix)) * sizeof(wchar_t)));
        if (!path) return E_OUTOFMEMORY;
        status = GetCurrentPackagePath(&length, path);
        if (status != ERROR_SUCCESS) { CoTaskMemFree(path); return HRESULT_FROM_WIN32(status); }
        CopyMemory(path + length - 1, suffix, sizeof(suffix));
        *icon = path;
        return S_OK;
    }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tip) override { *tip = nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* name) override { *name = __uuidof(QuickAskCommand); return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override
    {
        DWORD count = 0;
        if (IsHidden()) { *state = ECS_HIDDEN; return S_OK; }
        if (items && FAILED(items->GetCount(&count))) return E_FAIL;
        *state = (count > 0 && count <= 9) || (!count && site) ? ECS_ENABLED : ECS_DISABLED;
        return S_OK;
    }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override
    {
        EXPCMDSTATE state;
        if (FAILED(GetState(items, FALSE, &state)) || state != ECS_ENABLED) return E_INVALIDARG;
        DWORD count = 0;
        ComPtr<IShellItemArray> background;
        if (!items || (SUCCEEDED(items->GetCount(&count)) && !count))
        {
            ComPtr<IFolderView> view;
            ComPtr<IShellFolder> folder;
            ComPtr<IShellItem> item;
            HRESULT result = IUnknown_QueryService(site.Get(), SID_SFolderView, IID_PPV_ARGS(&view));
            if (SUCCEEDED(result)) result = view->GetFolder(IID_PPV_ARGS(&folder));
            if (SUCCEEDED(result)) result = SHGetItemFromObject(folder.Get(), IID_PPV_ARGS(&item));
            if (SUCCEEDED(result)) result = SHCreateShellItemArrayFromShellItem(item.Get(), IID_PPV_ARGS(&background));
            if (FAILED(result)) return result;
            items = background.Get();
        }
        wchar_t appId[APPLICATION_USER_MODEL_ID_MAX_LENGTH + 1] = {};
        UINT32 length = ARRAYSIZE(appId);
        LONG status = GetCurrentPackageFamilyName(&length, appId);
        if (status != ERROR_SUCCESS) return HRESULT_FROM_WIN32(status);
        HRESULT result = StringCchCatW(appId, ARRAYSIZE(appId), L"!App");
        if (FAILED(result)) return result;
        ComPtr<IApplicationActivationManager> activation;
        result = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&activation));
        if (FAILED(result)) return result;
        CoAllowSetForegroundWindow(activation.Get(), nullptr);
        DWORD pid = 0;
        return activation->ActivateForFile(appId, items, background ? L"rai.ask.here" : L"rai.ask", &pid);
    }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags = ECF_DEFAULT; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override { *commands = nullptr; return E_NOTIMPL; }
};

CoCreatableClass(QuickAskCommand);
STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** object) { return Module<InProc>::GetModule().GetClassObject(clsid, iid, object); }
STDAPI DllCanUnloadNow() { return Module<InProc>::GetModule().GetObjectCount() == 0 ? S_OK : S_FALSE; }

#include <windows.h>
#include <shlobj.h>
#include <wrl.h>
#include <stdio.h>

using namespace Microsoft::WRL;

class FolderSite final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IServiceProvider>
{
public:
    ComPtr<IShellView> view;
    IFACEMETHODIMP QueryService(REFGUID service, REFIID iid, void** result) override
    {
        *result = nullptr;
        return service == SID_SFolderView && view ? view.CopyTo(iid, result) : E_NOINTERFACE;
    }
};

int wmain(int count, wchar_t** paths)
{
    if (count < 2 || count > 10) return 1;
    HRESULT result = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (FAILED(result)) return 1;
    bool background = wcscmp(paths[1], L"--background") == 0;
    bool hidden = wcscmp(paths[1], L"--hidden") == 0;
    int first = background || hidden ? 2 : 1;
    if (first == count) return 1;
    PIDLIST_ABSOLUTE entries[9] = {};
    for (int index = first; index < count && SUCCEEDED(result); ++index)
        result = SHParseDisplayName(paths[index], nullptr, &entries[index - first], 0, nullptr);
    Microsoft::WRL::ComPtr<IShellItemArray> items;
    if (SUCCEEDED(result)) result = SHCreateShellItemArrayFromIDLists(count - first, const_cast<PCIDLIST_ABSOLUTE*>(entries), &items);
    Microsoft::WRL::ComPtr<IExplorerCommand> command;
    CLSID id;
    CLSIDFromString(L"{B24628B5-68E9-4665-B08B-9A34D671F94C}", &id);
    if (SUCCEEDED(result)) result = CoCreateInstance(id, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&command));
    PWSTR title = nullptr, icon = nullptr;
    if (SUCCEEDED(result)) result = command->GetTitle(items.Get(), &title);
    if (SUCCEEDED(result) && (!title || wcscmp(title, L"\u95ee\u95eeRAI\uff1f"))) result = E_FAIL;
    if (SUCCEEDED(result)) result = command->GetIcon(items.Get(), &icon);
    if (SUCCEEDED(result))
    {
        PWSTR index = icon ? wcsrchr(icon, L',') : nullptr;
        HICON smallIcon = nullptr;
        if (!index || wcscmp(index, L",0")) result = E_FAIL;
        else
        {
            *index = L'\0';
            if (ExtractIconExW(icon, 0, nullptr, &smallIcon, 1) != 1 || !smallIcon) result = E_FAIL;
            else { DestroyIcon(smallIcon); puts("PASS: Explorer command title and extractable small icon"); }
        }
    }
    CoTaskMemFree(title);
    CoTaskMemFree(icon);
    if (SUCCEEDED(result) && hidden)
    {
        EXPCMDSTATE state;
        result = command->GetState(items.Get(), FALSE, &state);
        if (SUCCEEDED(result) && (state != ECS_HIDDEN || SUCCEEDED(command->Invoke(items.Get(), nullptr)))) result = E_FAIL;
    }
    else if (SUCCEEDED(result) && background)
    {
        auto site = Make<FolderSite>();
        ComPtr<IShellFolder> folder;
        ComPtr<IObjectWithSite> object;
        result = SHBindToObject(nullptr, entries[0], nullptr, IID_PPV_ARGS(&folder));
        if (SUCCEEDED(result)) result = folder->CreateViewObject(nullptr, IID_PPV_ARGS(&site->view));
        if (SUCCEEDED(result)) result = command.As(&object);
        if (SUCCEEDED(result)) result = object->SetSite(site.Get());
        if (SUCCEEDED(result)) result = command->Invoke(nullptr, nullptr);
        if (object) object->SetSite(nullptr);
    }
    else if (SUCCEEDED(result)) result = command->Invoke(items.Get(), nullptr);
    printf("Shell invocation: 0x%08lX\n", result);
    for (auto entry : entries) CoTaskMemFree(entry);
    return FAILED(result) ? 1 : 0;
}

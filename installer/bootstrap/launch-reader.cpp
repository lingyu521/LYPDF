#include <windows.h>
#include <ole2.h>
#include <exdisp.h>
#include <shellapi.h>
#include <shldisp.h>
#include <shlguid.h>
#include <shobjidl.h>
#include <wrl/client.h>

#include <string>

using Microsoft::WRL::ComPtr;

namespace
{
// Use the interactive desktop's shell when setup itself is already elevated.
// The desktop can belong to a different user from the setup process.
HRESULT LaunchFromDesktop(const std::wstring& reader, const std::wstring& directory)
{
    ComPtr<IShellWindows> windows;
    HRESULT result = CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(windows.GetAddressOf()));
    if (FAILED(result)) return result;

    VARIANT empty{};
    long window = 0;
    ComPtr<IDispatch> desktop;
    result = windows->FindWindowSW(&empty, &empty, SWC_DESKTOP, &window, SWFO_NEEDDISPATCH, desktop.GetAddressOf());
    if (result != S_OK || !desktop) return FAILED(result) ? result : E_FAIL;
    ComPtr<IServiceProvider> services;
    if (FAILED(result = desktop.As(&services))) return result;
    ComPtr<IShellBrowser> browser;
    if (FAILED(result = services->QueryService(SID_STopLevelBrowser, IID_PPV_ARGS(browser.GetAddressOf())))) return result;
    ComPtr<IShellView> view;
    if (FAILED(result = browser->QueryActiveShellView(view.GetAddressOf()))) return result;
    ComPtr<IDispatch> background;
    if (FAILED(result = view->GetItemObject(SVGIO_BACKGROUND, IID_PPV_ARGS(background.GetAddressOf())))) return result;
    ComPtr<IShellFolderViewDual> folderView;
    if (FAILED(result = background.As(&folderView))) return result;
    ComPtr<IDispatch> application;
    if (FAILED(result = folderView->get_Application(application.GetAddressOf()))) return result;
    ComPtr<IShellDispatch2> shell;
    if (FAILED(result = application.As(&shell))) return result;

    auto file = SysAllocString(reader.c_str());
    VARIANT workingDirectory{};
    workingDirectory.vt = VT_BSTR;
    workingDirectory.bstrVal = SysAllocString(directory.c_str());
    VARIANT show{};
    show.vt = VT_I4;
    show.lVal = SW_SHOWNORMAL;
    result = file && workingDirectory.bstrVal ? shell->ShellExecute(file, empty, workingDirectory, empty, show) : E_OUTOFMEMORY;
    VariantClear(&workingDirectory);
    SysFreeString(file);
    return result;
}

bool ReadElevation(bool& elevated)
{
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) return false;
    TOKEN_ELEVATION info{};
    DWORD length = 0;
    const bool ok = GetTokenInformation(token, TokenElevation, &info, sizeof(info), &length);
    CloseHandle(token);
    elevated = info.TokenIsElevated != 0;
    return ok;
}
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    int count = 0;
    auto args = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!args) return 1;
    const std::wstring reader = count == 2 ? args[1] : L"";
    LocalFree(args);

    const auto separator = reader.find_last_of(L'\\');
    if (separator == std::wstring::npos || _wcsicmp(reader.c_str() + separator + 1, L"LYPDF.WinUI.exe") != 0)
        return 1;
    const auto directory = reader.substr(0, separator);
    bool elevated = false;
    if (!ReadElevation(elevated)) return 1;
    if (!elevated)
        return reinterpret_cast<INT_PTR>(ShellExecuteW(nullptr, L"open", reader.c_str(), nullptr, directory.c_str(), SW_SHOWNORMAL)) > 32 ? 0 : 1;

    const auto initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED | COINIT_DISABLE_OLE1DDE);
    if (FAILED(initialized)) return 1;
    const auto launched = LaunchFromDesktop(reader, directory);
    CoUninitialize();
    return SUCCEEDED(launched) ? 0 : 1;
}

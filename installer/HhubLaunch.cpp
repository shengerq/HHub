#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <objbase.h>
#include <shellapi.h>
#include <shobjidl.h>

int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    int count = 0;
    auto arguments = CommandLineToArgvW(GetCommandLineW(), &count);
    if (!arguments) return 1;
    HRESULT result = E_INVALIDARG;
    if ((count == 2 || count == 3) && SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED))) {
        IApplicationActivationManager* manager = nullptr;
        result = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_LOCAL_SERVER,
                                  IID_PPV_ARGS(&manager));
        if (SUCCEEDED(result)) {
            DWORD process = 0;
            result = manager->ActivateApplication(arguments[1], count == 3 ? arguments[2] : nullptr, AO_NONE, &process);
            manager->Release();
        }
        CoUninitialize();
    }
    LocalFree(arguments);
    if (SUCCEEDED(result)) return 0;
    MessageBoxW(nullptr, L"无法启动 HHub。请确认应用包已为当前用户安装。", L"HHub", MB_OK | MB_ICONERROR);
    return 1;
}

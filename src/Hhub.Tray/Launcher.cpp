#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shobjidl.h>
#include <cstring>
#include <cwchar>
#include <string>
#include <vector>

int RunUnifiedTray(HINSTANCE instance);

namespace {
#define HHUB_WIDE_LITERAL(text) L##text
#define HHUB_WIDE(text) HHUB_WIDE_LITERAL(text)
#define HHUB_STRING_LITERAL(value) #value
#define HHUB_STRING(value) HHUB_STRING_LITERAL(value)

std::wstring ExecutablePath()
{
    std::wstring path(32768, L'\0');
    const auto length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    if (!length || length >= path.size()) return {};
    path.resize(length);
    return path;
}

bool AbsolutePath(const std::wstring& path)
{
    return path.size() > 2 && ((path[1] == L':' && (path[2] == L'\\' || path[2] == L'/'))
        || (path[0] == L'\\' && path[1] == L'\\'));
}

int RunManaged(int argc, wchar_t** argv)
{
    const auto executable = ExecutablePath();
    if (executable.empty()) return 1;
    const auto folder = executable.substr(0, executable.find_last_of(L'\\') + 1);
    const auto runtime = folder + L"dotnet";
    const auto program = folder + L"Hhub.Desktop.dll";
    const auto fxr = runtime + L"\\host\\fxr\\" HHUB_WIDE(HHUB_STRING(HHUB_HOSTFXR_VERSION)) L"\\hostfxr.dll";
    const auto module = LoadLibraryExW(fxr.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return 1;
    using Entry = int (__cdecl *)(int, const wchar_t**, const wchar_t*, const wchar_t*, const wchar_t*);
    const auto symbol = GetProcAddress(module, "hostfxr_main_startupinfo");
    if (!symbol) return 1;
    Entry entry{};
    static_assert(sizeof(entry) == sizeof(symbol));
    memcpy(&entry, &symbol, sizeof(entry));
    std::vector<const wchar_t*> arguments(argv, argv + argc);
    return entry(argc, arguments.data(), executable.c_str(), runtime.c_str(), program.c_str());
}

bool IsTrayPipe(HANDLE pipe, DWORD ownerPid)
{
    ULONG serverPid = 0;
    if (!pipe || GetFileType(pipe) != FILE_TYPE_PIPE || !GetNamedPipeServerProcessId(pipe, &serverPid)
        || serverPid != ownerPid) return false;
    const auto parent = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, ownerPid);
    if (!parent) return false;
    std::wstring parentPath(32768, L'\0');
    auto length = static_cast<DWORD>(parentPath.size());
    const bool found = QueryFullProcessImageNameW(parent, 0, parentPath.data(), &length);
    CloseHandle(parent);
    if (!found) return false;
    parentPath.resize(length);
    const auto executable = ExecutablePath();
    return !executable.empty() && _wcsicmp(executable.c_str(), parentPath.c_str()) == 0;
}

int RunBattery(int argc, const wchar_t* const* argv)
{
    if (argc != 4 && argc != 5) return 1;
    const std::wstring path = argv[2];
    const auto separator = path.find_last_of(L"\\/");
    if (!AbsolutePath(path) || separator == std::wstring::npos
        || _wcsicmp(path.c_str() + separator + 1, L"tray-battery.dll") != 0) return 1;
    wchar_t* end = nullptr;
    const auto ownerPid = wcstoul(argv[3], &end, 10);
    const auto output = GetStdHandle(STD_OUTPUT_HANDLE);
    if (!ownerPid || *end || !IsTrayPipe(output, ownerPid)) return 1;

    SetCurrentProcessExplicitAppUserModelID(L"Hhub");
    const auto module = LoadLibraryExW(path.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module) return 1;
    auto symbol = GetProcAddress(module, "HhubRunTrayBatteryV2");
    if (!symbol) symbol = GetProcAddress(module, "HhubRunTrayBattery");
    using Entry = int (WINAPI *)(DWORD, HANDLE, PCWSTR);
    Entry entry{};
    static_assert(sizeof(entry) == sizeof(symbol));
    memcpy(&entry, &symbol, sizeof(entry));
    const int result = entry ? entry(ownerPid, output, argc == 5 ? argv[4] : L"") : 1;
    FreeLibrary(module);
    return result;
}
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int)
{
    int argc = 0;
    const auto argv = CommandLineToArgvW(GetCommandLineW(), &argc);
    if (!argv) return 1;
    int result;
    const std::wstring first = argc > 1 ? argv[1] : L"";
    if (first == L"--tray-battery")
        result = RunBattery(argc, argv);
    else if (first == L"--from-tray" || first == L"--tray-services" || first == L"--install-starter-plugins"
        || (first.size() > 4 && AbsolutePath(first) && _wcsicmp(first.c_str() + first.size() - 4, L".dll") == 0))
        result = RunManaged(argc, argv);
    else
        result = RunUnifiedTray(instance);
    LocalFree(argv);
    return result;
}

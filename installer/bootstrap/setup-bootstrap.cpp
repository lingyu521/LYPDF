#include <windows.h>
#include <aclapi.h>
#include <bcrypt.h>
#include <sddl.h>
#include <shellapi.h>
#include <shlobj.h>
#include <intrin.h>

// The outer installer starts before any VC++ runtime is available.
#pragma function(memset)
extern "C" void* __cdecl memset(void* destination, int value, size_t length)
{
    __stosb(static_cast<unsigned char*>(destination), static_cast<unsigned char>(value), length);
    return destination;
}

namespace
{
constexpr int InstallerResource = 201;
constexpr DWORD BootstrapError = 1;

class Handle
{
public:
    explicit Handle(HANDLE value = nullptr) : value_(value) {}
    ~Handle() { reset(); }
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;

    HANDLE get() const { return value_; }
    explicit operator bool() const { return value_ && value_ != INVALID_HANDLE_VALUE; }
    void reset(HANDLE value = nullptr)
    {
        if (*this) CloseHandle(value_);
        value_ = value;
    }

private:
    HANDLE value_;
};

struct LocalMemory
{
    HLOCAL value;
    ~LocalMemory() { if (value) LocalFree(value); }
};

struct Options
{
    bool currentUser = false;
    bool help = false;
    bool quiet = false;
    bool chinese = PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_CHINESE;
};

struct Package
{
    const BYTE* bytes;
    DWORD size;
};

bool Append(PWSTR destination, int capacity, PCWSTR value)
{
    const int used = lstrlenW(destination);
    if (lstrlenW(value) >= capacity - used) return false;
    lstrcpyW(destination + used, value);
    return true;
}

bool Same(PCWSTR left, PCWSTR right)
{
    return CompareStringOrdinal(left, -1, right, -1, TRUE) == CSTR_EQUAL;
}

Options ReadOptions()
{
    Options options;
    int count = 0;
    auto argv = CommandLineToArgvW(GetCommandLineW(), &count);
    LocalMemory owned{argv};
    if (!argv) return options;
    for (int index = 1; index < count; ++index)
    {
        if (Same(argv[index], L"/CURRENTUSER")) options.currentUser = true;
        if (Same(argv[index], L"/ALLUSERS")) options.currentUser = false;
        if (Same(argv[index], L"/HELP") || Same(argv[index], L"/?")) options.help = true;
        if (Same(argv[index], L"/SUPPRESSMSGBOXES")) options.quiet = true;
        if (Same(argv[index], L"/LANG=chinese")) options.chinese = true;
        if (Same(argv[index], L"/LANG=english")) options.chinese = false;
    }
    return options;
}

PCWSTR Arguments()
{
    PCWSTR text = GetCommandLineW();
    while (*text == L' ' || *text == L'\t') ++text;
    if (*text == L'"')
    {
        ++text;
        while (*text && *text != L'"') ++text;
        if (*text) ++text;
    }
    else
    {
        while (*text && *text != L' ' && *text != L'\t') ++text;
    }
    while (*text == L' ' || *text == L'\t') ++text;
    return text;
}

int Fail(const Options& options, PCWSTR message, DWORD error = ERROR_SUCCESS)
{
    wchar_t display[1024]{};
    Append(display, ARRAYSIZE(display), message);
    if (error)
    {
        Append(display, ARRAYSIZE(display), L"\n");
        const int used = lstrlenW(display);
        FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, nullptr,
            error, 0, display + used, ARRAYSIZE(display) - used, nullptr);
    }
    OutputDebugStringW(display);
    if (!options.quiet)
        MessageBoxW(nullptr, display, options.chinese ? L"LYPDF 安装" : L"LYPDF Setup", MB_OK | MB_ICONERROR);
    return BootstrapError;
}

int WaitForInstaller(const Handle& process, const Options& options)
{
    DWORD exitCode = 0;
    if (WaitForSingleObject(process.get(), INFINITE) == WAIT_OBJECT_0 && GetExitCodeProcess(process.get(), &exitCode))
        return static_cast<int>(exitCode);
    return Fail(options, options.chinese ? L"无法取得安装结果。" : L"Unable to read the setup result.", GetLastError());
}

int RelaunchElevated(PCWSTR arguments, const Options& options)
{
    constexpr DWORD Capacity = 32768;
    LocalMemory memory{LocalAlloc(LPTR, Capacity * sizeof(wchar_t))};
    auto executable = static_cast<PWSTR>(memory.value);
    if (!executable) return Fail(options, L"LYPDF Setup", ERROR_OUTOFMEMORY);
    const DWORD length = GetModuleFileNameW(nullptr, executable, Capacity);
    if (length == 0 || length >= Capacity)
        return Fail(options, options.chinese ? L"无法定位安装包。" : L"Unable to locate this setup package.");

    SHELLEXECUTEINFOW launch{};
    launch.cbSize = sizeof(launch);
    launch.fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_NOASYNC | SEE_MASK_FLAG_NO_UI;
    launch.lpVerb = L"runas";
    launch.lpFile = executable;
    launch.lpParameters = arguments;
    launch.nShow = SW_SHOWNORMAL;
    if (!ShellExecuteExW(&launch))
    {
        const auto error = GetLastError();
        if (error == ERROR_CANCELLED) return ERROR_CANCELLED;
        return Fail(options, options.chinese ? L"无法以管理员身份启动安装。" : L"Unable to start setup as administrator.", error);
    }
    return WaitForInstaller(Handle(launch.hProcess), options);
}

void ReadDefaultTemp(wchar_t (&path)[MAX_PATH])
{
    using GetTempPathFunction = DWORD(WINAPI*)(DWORD, LPWSTR);
    const auto kernel = GetModuleHandleW(L"kernel32.dll");
#pragma warning(suppress:4191)
    const auto getTempPath2 = reinterpret_cast<GetTempPathFunction>(GetProcAddress(kernel, "GetTempPath2W"));
    const DWORD length = getTempPath2 ? getTempPath2(ARRAYSIZE(path), path) : GetTempPathW(ARRAYSIZE(path), path);
    if (length == 0 || length >= ARRAYSIZE(path)) path[0] = L'\0';
}

bool IsLocalDrivePath(PCWSTR path)
{
    if (lstrlenW(path) < 3 || path[1] != L':' || path[2] != L'\\') return false;
    const wchar_t root[]{path[0], L':', L'\\', L'\0'};
    return GetDriveTypeW(root) == DRIVE_FIXED;
}

DWORD OpenDirectory(PCWSTR path, Handle& handle, wchar_t (&canonical)[MAX_PATH])
{
    wchar_t supplied[MAX_PATH]{};
    if (!Append(supplied, ARRAYSIZE(supplied), path) || !IsLocalDrivePath(supplied)) return ERROR_BAD_PATHNAME;
    int length = lstrlenW(supplied);
    while (length > 3 && supplied[length - 1] == L'\\') supplied[--length] = L'\0';

    // Keep the directory open without share-delete while using its canonical path.
    handle.reset(CreateFileW(supplied, FILE_READ_ATTRIBUTES | READ_CONTROL, FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
    if (!handle) return GetLastError();

    FILE_ATTRIBUTE_TAG_INFO info{};
    if (!GetFileInformationByHandleEx(handle.get(), FileAttributeTagInfo, &info, sizeof(info))) return GetLastError();
    if (!(info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) || (info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT))
        return ERROR_DIRECTORY;

    wchar_t finalPath[MAX_PATH + 5]{};
    const DWORD written = GetFinalPathNameByHandleW(handle.get(), finalPath, ARRAYSIZE(finalPath),
        FILE_NAME_NORMALIZED | VOLUME_NAME_DOS);
    if (written == 0) return GetLastError();
    if (written >= ARRAYSIZE(finalPath)) return ERROR_FILENAME_EXCED_RANGE;
    PCWSTR local = finalPath;
    if (written >= 4 && CompareStringOrdinal(finalPath, 4, L"\\\\?\\", 4, FALSE) == CSTR_EQUAL) local += 4;
    return Append(canonical, ARRAYSIZE(canonical), local) && IsLocalDrivePath(canonical) ? ERROR_SUCCESS : ERROR_BAD_PATHNAME;
}

bool Join(wchar_t (&destination)[MAX_PATH], PCWSTR directory, PCWSTR name)
{
    const int length = lstrlenW(directory);
    return length != 0 && Append(destination, ARRAYSIZE(destination), directory) &&
        (directory[length - 1] == L'\\' || Append(destination, ARRAYSIZE(destination), L"\\")) &&
        Append(destination, ARRAYSIZE(destination), name);
}

bool CreateStageName(wchar_t (&name)[37])
{
    BYTE random[12];
    if (BCryptGenRandom(nullptr, random, ARRAYSIZE(random), BCRYPT_USE_SYSTEM_PREFERRED_RNG) < 0) return false;
    constexpr wchar_t hex[] = L"0123456789abcdef";
    lstrcpyW(name, L"LYPDF-Setup-");
    auto suffix = name + lstrlenW(name);
    for (const BYTE value : random)
    {
        *suffix++ = hex[value >> 4];
        *suffix++ = hex[value & 15];
    }
    *suffix = L'\0';
    return true;
}

// When elevated, only Administrators and SYSTEM may change executable files in the stage.
PSECURITY_DESCRIPTOR StagingSecurity(HANDLE token, bool elevated)
{
    wchar_t acl[256]{};
    Append(acl, ARRAYSIZE(acl), elevated ? L"O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)" : L"D:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)");
    if (!elevated)
    {
        alignas(TOKEN_USER) BYTE tokenInfo[sizeof(TOKEN_USER) + SECURITY_MAX_SID_SIZE]{};
        DWORD length = 0;
        if (!GetTokenInformation(token, TokenUser, tokenInfo, sizeof(tokenInfo), &length)) return nullptr;
        PWSTR userSid = nullptr;
        if (!ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(tokenInfo)->User.Sid, &userSid)) return nullptr;
        LocalMemory owner{userSid};
        if (!Append(acl, ARRAYSIZE(acl), L"(A;OICI;FA;;;") || !Append(acl, ARRAYSIZE(acl), userSid) ||
            !Append(acl, ARRAYSIZE(acl), L")")) return nullptr;
    }
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl, SDDL_REVISION_1, &descriptor, nullptr)) return nullptr;
    return descriptor;
}

bool HasAdminOwner(HANDLE directory)
{
    PSID owner = nullptr;
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    const DWORD error = GetSecurityInfo(directory, SE_FILE_OBJECT, OWNER_SECURITY_INFORMATION,
        &owner, nullptr, nullptr, nullptr, &descriptor);
    LocalMemory memory{descriptor};
    return error == ERROR_SUCCESS && owner && IsWellKnownSid(owner, WinBuiltinAdministratorsSid);
}

struct Stage
{
    Handle handle;
    Handle verifiedImage;
    wchar_t directory[MAX_PATH]{};
    wchar_t executable[MAX_PATH]{};

    ~Stage()
    {
        verifiedImage.reset();
        if (executable[0]) DeleteFileW(executable);
        handle.reset();
        if (directory[0]) RemoveDirectoryW(directory);
    }
};

bool SameBytes(const BYTE* left, const BYTE* right, DWORD length)
{
    for (DWORD i = 0; i < length; ++i)
        if (left[i] != right[i]) return false;
    return true;
}

DWORD ExtractInstaller(const Package& package, PCWSTR folder, Stage& stage)
{
    wchar_t path[MAX_PATH]{};
    if (!Join(path, folder, L"LYPDF.Setup.exe")) return ERROR_FILENAME_EXCED_RANGE;
    {
        Handle output(CreateFileW(path, GENERIC_WRITE, 0, nullptr, CREATE_NEW,
            FILE_ATTRIBUTE_NORMAL | FILE_FLAG_SEQUENTIAL_SCAN, nullptr));
        if (!output) return GetLastError();
        lstrcpyW(stage.executable, path);
        constexpr DWORD BlockSize = 1024 * 1024;
        for (DWORD offset = 0; offset < package.size;)
        {
            const DWORD remaining = package.size - offset;
            const DWORD length = remaining < BlockSize ? remaining : BlockSize;
            DWORD written = 0;
            if (!WriteFile(output.get(), package.bytes + offset, length, &written, nullptr)) return GetLastError();
            if (written != length) return ERROR_WRITE_FAULT;
            offset += length;
        }
    }
    stage.verifiedImage.reset(CreateFileW(path, GENERIC_READ, FILE_SHARE_READ,
        nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_SEQUENTIAL_SCAN, nullptr));
    if (!stage.verifiedImage) return GetLastError();
    FILE_ATTRIBUTE_TAG_INFO attributes{};
    LARGE_INTEGER size{};
    if (!GetFileInformationByHandleEx(stage.verifiedImage.get(), FileAttributeTagInfo, &attributes, sizeof(attributes)) ||
        !GetFileSizeEx(stage.verifiedImage.get(), &size)) return GetLastError();
    if (attributes.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT || size.QuadPart != package.size) return ERROR_BAD_FORMAT;

    constexpr DWORD BlockSize = 64 * 1024;
    LocalMemory memory{LocalAlloc(LMEM_FIXED, BlockSize)};
    auto buffer = static_cast<BYTE*>(memory.value);
    if (!buffer) return ERROR_OUTOFMEMORY;
    for (DWORD offset = 0; offset < package.size;)
    {
        const DWORD remaining = package.size - offset;
        const DWORD length = remaining < BlockSize ? remaining : BlockSize;
        DWORD read = 0;
        if (!ReadFile(stage.verifiedImage.get(), buffer, length, &read, nullptr)) return GetLastError();
        if (read != length || !SameBytes(buffer, package.bytes + offset, length)) return ERROR_CRC;
        offset += length;
    }
    return ERROR_SUCCESS;
}

DWORD PrepareStage(PCWSTR root, SECURITY_ATTRIBUTES& security, bool elevated, const Package& package, Stage& stage)
{
    wchar_t name[37]{};
    if (!CreateStageName(name)) return ERROR_GEN_FAILURE;
    wchar_t proposed[MAX_PATH]{};
    if (!Join(proposed, root, name) || lstrlenW(proposed) + 64 >= MAX_PATH) return ERROR_FILENAME_EXCED_RANGE;
    if (!CreateDirectoryW(proposed, &security)) return GetLastError();
    lstrcpyW(stage.directory, proposed);
    wchar_t canonical[MAX_PATH]{};
    const DWORD error = OpenDirectory(proposed, stage.handle, canonical);
    if (error != ERROR_SUCCESS) return error;
    if (!Same(canonical, proposed)) return ERROR_DIRECTORY;
    if (elevated && !HasAdminOwner(stage.handle.get())) return ERROR_ACCESS_DENIED;
    return ExtractInstaller(package, canonical, stage);
}

int RunInstaller(const Stage& stage, PCWSTR arguments, const Options& options)
{
    if (!SetEnvironmentVariableW(L"TMP", stage.directory) || !SetEnvironmentVariableW(L"TEMP", stage.directory))
        return Fail(options, options.chinese ? L"无法设置本次安装的临时目录。" : L"Unable to set the setup temporary directory.", GetLastError());

    const int capacity = lstrlenW(stage.executable) + lstrlenW(arguments) + 4;
    if (capacity > 32767) return Fail(options, L"LYPDF Setup", ERROR_INVALID_PARAMETER);
    LocalMemory memory{LocalAlloc(LPTR, static_cast<SIZE_T>(capacity) * sizeof(wchar_t))};
    auto command = static_cast<PWSTR>(memory.value);
    if (!command) return Fail(options, L"LYPDF Setup", ERROR_OUTOFMEMORY);
    Append(command, capacity, L"\"");
    Append(command, capacity, stage.executable);
    Append(command, capacity, L"\" ");
    Append(command, capacity, arguments);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION created{};
    if (!CreateProcessW(stage.executable, command, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &startup, &created))
        return Fail(options, options.chinese ? L"无法启动安装向导。" : L"Unable to start the setup wizard.", GetLastError());
    CloseHandle(created.hThread);
    return WaitForInstaller(Handle(created.hProcess), options);
}

int Start(PCWSTR arguments, HINSTANCE module)
{
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    const auto options = ReadOptions();
    HANDLE rawToken = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &rawToken)) return Fail(options, L"LYPDF Setup", GetLastError());
    const Handle token(rawToken);
    TOKEN_ELEVATION elevation{};
    DWORD length = 0;
    if (!GetTokenInformation(token.get(), TokenElevation, &elevation, sizeof(elevation), &length))
        return Fail(options, L"LYPDF Setup", GetLastError());
    const bool elevated = elevation.TokenIsElevated != 0;
    if (!elevated && !options.currentUser && !options.help) return RelaunchElevated(arguments, options);

    const auto resource = FindResourceW(module, MAKEINTRESOURCEW(InstallerResource), RT_RCDATA);
    const auto data = resource ? LoadResource(module, resource) : nullptr;
    const Package package{data ? static_cast<const BYTE*>(LockResource(data)) : nullptr,
        resource ? SizeofResource(module, resource) : 0};
    if (!package.bytes || !package.size)
        return Fail(options, options.chinese ? L"安装包缺少安装载荷。" : L"The installer payload is missing.");

    LocalMemory descriptor{StagingSecurity(token.get(), elevated)};
    if (!descriptor.value) return Fail(options, L"LYPDF Setup", GetLastError());
    SECURITY_ATTRIBUTES security{sizeof(security), descriptor.value, FALSE};

    wchar_t temporary[MAX_PATH]{};
    ReadDefaultTemp(temporary);
    PWSTR localData = nullptr;
    PWSTR profile = nullptr;
    SHGetKnownFolderPath(FOLDERID_LocalAppData, KF_FLAG_DEFAULT, nullptr, &localData);
    SHGetKnownFolderPath(FOLDERID_Profile, KF_FLAG_DEFAULT, nullptr, &profile);
    const PCWSTR roots[]{temporary, localData, profile};
    DWORD error = ERROR_PATH_NOT_FOUND;
    for (PCWSTR candidate : roots)
    {
        if (!candidate || !*candidate) continue;
        Handle root;
        wchar_t canonical[MAX_PATH]{};
        error = OpenDirectory(candidate, root, canonical);
        if (error != ERROR_SUCCESS) continue;
        Stage stage;
        error = PrepareStage(canonical, security, elevated, package, stage);
        if (error == ERROR_SUCCESS)
        {
            const int result = RunInstaller(stage, arguments, options);
            CoTaskMemFree(localData);
            CoTaskMemFree(profile);
            return result;
        }
    }
    CoTaskMemFree(localData);
    CoTaskMemFree(profile);
    return Fail(options, options.chinese ? L"无法创建安装临时目录。请检查系统临时目录、LocalAppData 或用户目录的权限。"
        : L"Setup could not create a writable temporary directory. Check permissions for TEMP, LocalAppData, or the user directory.", error);
}
}

extern "C" void WINAPI SetupEntry()
{
    ExitProcess(static_cast<UINT>(Start(Arguments(), GetModuleHandleW(nullptr))));
}

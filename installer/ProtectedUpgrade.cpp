// Read-only preflight for Inno Setup 6 (32-bit, installing into the 64-bit view).
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <aclapi.h>
#include <bcrypt.h>
#include <sddl.h>
#include <tlhelp32.h>
#include <algorithm>
#include <memory>
#include <string>
#include <vector>

#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "bcrypt.lib")
#pragma comment(lib, "user32.lib")

namespace {
using std::wstring;
enum Result { Fresh, Upgrade, WrongPath, Registration, Permissions, Contents, Busy, Unverified };
constexpr auto CurrentVersion = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion";
constexpr auto UninstallKey = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{EBCE0479-6557-4200-B7A9-896378FE24C5}_is1";
constexpr auto Folder = L"\\Amon View Protected";

// Each registration must match its own complete inventory and Inno records. See BUILDING.txt.
struct Baseline { const wchar_t *version, *payload, *uninstaller, *log; };
constexpr Baseline Baselines[] = {
    {L"1.2.2", L"8864EB9583931A921CC4887CD6EF50060CA4D8F9A2B08F046920110AEB80E7B6",
        L"328FFDDA26F7776D1F32BA925B9C5B3D83F864DEAB3216973EA6DBBED1C7DE1B",
        L"D155822095BC76EEA68FD4271BA2793603BD70A2765CCD51694E53E4E5BECA6E"},
    {L"1.2.14", L"F6F2CE7B919B68C66B3D4A42BC2033AB4BE23D75D1A72B2069F7EC5013FB8CB2",
        L"09194BE74CA4440648B44EB463F38EF966F79DA616C7B1C2C8B1F3DA30565202",
        L"983BE67AD529E42D1670BFA258429B6BE4F86033BF78B24B644F836286238E0F"},
    {L"1.2.17", L"942E624B066B0E4C8E9FC5C3B950606D2BBEF387880A81EF8A03287E8A88C147",
        L"065972D009F604251897ED37BED0DCED11E1A9EDE27FD1C76C4C46D85AF3DA85",
        L"AB792C577D4DA2A6103E2E6F86A3EE2240934A516FE6B55E74D7F6A6886B2BD4"},
    {L"1.2.18", L"74D67C9F3CF076520667F571939BCEE5A453B6A0BCB1AB5C92DF06B35DEBF568",
        L"DDF4983AC3E483127FD3D5F8AE50F4B4148E1CEFB0EF2347981D887F03DED44C",
        L"2881A8E21BF00C250F51CE23CF05775BC34D09B42EBDFC0D1D45E15314EA63BF"}
};

const Baseline* baseline(const wstring& version)
{
    for (const auto& entry : Baselines)
        if (version == entry.version) return &entry;
    return nullptr;
}

using Handle = std::unique_ptr<void, decltype(&CloseHandle)>;
using Search = std::unique_ptr<void, decltype(&FindClose)>;
using Local = std::unique_ptr<void, decltype(&LocalFree)>;

bool trusted(PSID sid)
{
    if (!sid || !IsValidSid(sid)) return false;
    if (IsWellKnownSid(sid, WinLocalSystemSid) || IsWellKnownSid(sid, WinBuiltinAdministratorsSid)) return true;
    PSID installer = nullptr;
    if (!ConvertStringSidToSidW(L"S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464", &installer))
        throw Unverified;
    Local release(installer, LocalFree);
    return EqualSid(sid, installer);
}

bool safeAcl(PSID owner, PACL acl, bool registry)
{
    if (!trusted(owner) || !acl || !IsValidAcl(acl)) return false;
    const DWORD writes = GENERIC_WRITE | GENERIC_ALL | DELETE | WRITE_DAC | WRITE_OWNER |
        (registry ? KEY_SET_VALUE | KEY_CREATE_SUB_KEY | KEY_CREATE_LINK :
         FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES | FILE_DELETE_CHILD);
    for (DWORD i = 0; i < acl->AceCount; ++i) {
        void* raw = nullptr;
        if (!GetAce(acl, i, &raw)) return false;
        auto ace = static_cast<ACCESS_ALLOWED_ACE*>(raw);
        if (ace->Header.AceType == ACCESS_DENIED_ACE_TYPE) continue;
        if (ace->Header.AceType != ACCESS_ALLOWED_ACE_TYPE) return false;
        auto sid = &ace->SidStart;
        if (!(ace->Mask & writes) || trusted(sid)) continue;
        if (ace->Header.AceFlags & INHERIT_ONLY_ACE) {
            if (registry || IsWellKnownSid(sid, WinCreatorOwnerSid)) continue;
        }
        // Windows client Uninstall keys inherit a legacy Terminal Server application-mode ACE.
        if (registry && (ace->Header.AceFlags & INHERITED_ACE) && ace->Mask == 0x3001F &&
            IsWellKnownSid(sid, WinTerminalServerSid) && !GetSystemMetrics(SM_REMOTESESSION)) {
            OSVERSIONINFOEXW os{};
            os.dwOSVersionInfoSize = sizeof(os);
            os.wProductType = VER_NT_WORKSTATION;
            os.wSuiteMask = VER_SUITE_SINGLEUSERTS;
            DWORDLONG mask = VerSetConditionMask(0, VER_PRODUCT_TYPE, VER_EQUAL);
            if (VerifyVersionInfoW(&os, VER_PRODUCT_TYPE | VER_SUITENAME,
                VerSetConditionMask(mask, VER_SUITENAME, VER_AND))) continue;
        }
        return false;
    }
    return true;
}

void checkAcl(HANDLE handle, SE_OBJECT_TYPE kind)
{
    PSID owner = nullptr;
    PACL acl = nullptr;
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (GetSecurityInfo(handle, kind, OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION,
        &owner, nullptr, &acl, nullptr, &descriptor) != ERROR_SUCCESS) throw Permissions;
    Local release(descriptor, LocalFree);
    if (!safeAcl(owner, acl, kind == SE_REGISTRY_KEY)) throw Permissions;
}

wstring value(HKEY key, const wchar_t* name)
{
    wchar_t text[512]{};
    DWORD bytes = sizeof(text), type = 0;
    if (RegQueryValueExW(key, name, nullptr, &type, reinterpret_cast<BYTE*>(text), &bytes) != ERROR_SUCCESS ||
        type != REG_SZ || !bytes || bytes % sizeof(wchar_t) || text[bytes / sizeof(wchar_t) - 1] ||
        bytes != (wcslen(text) + 1) * sizeof(wchar_t)) throw Registration;
    return text;
}

bool matchesName(const wstring& version, const wstring& name)
{
    const auto prefix = version == L"1.2.18" ? L"Amon View version " : L"Amon View (Protected) version ";
    return baseline(version) && name == prefix + version;
}

struct Installation {
    wstring version, path, location, icon, uninstall, quiet;
    bool matches(const wstring& dir) const
    {
        const auto command = L"\"" + dir + L"\\unins000.exe\"";
        return baseline(version) && path == dir && location == dir + L"\\" &&
            icon == dir + L"\\MissionView.exe" && uninstall == command && quiet == command + L" /SILENT";
    }
};

const Baseline* registered(const wstring& dir)
{
    HKEY raw = nullptr;
    auto error = RegOpenKeyExW(HKEY_LOCAL_MACHINE, UninstallKey, REG_OPTION_OPEN_LINK, KEY_READ | KEY_WOW64_64KEY, &raw);
    if (error == ERROR_FILE_NOT_FOUND) return nullptr;
    if (error != ERROR_SUCCESS) throw Registration;
    std::unique_ptr<HKEY__, decltype(&RegCloseKey)> key(raw, RegCloseKey);
    checkAcl(raw, SE_REGISTRY_KEY);
    DWORD children = 0;
    if (RegQueryInfoKeyW(raw, nullptr, nullptr, nullptr, &children, nullptr, nullptr, nullptr, nullptr,
        nullptr, nullptr, nullptr) != ERROR_SUCCESS || children ||
        RegQueryValueExW(raw, L"SymbolicLinkValue", nullptr, nullptr, nullptr, nullptr) != ERROR_FILE_NOT_FOUND ||
        value(raw, L"Inno Setup: Setup Version") != L"6.7.3") throw Registration;
    const auto version = value(raw, L"DisplayVersion");
    if (!matchesName(version, value(raw, L"DisplayName")) ||
        !Installation{version, value(raw, L"Inno Setup: App Path"),
            value(raw, L"InstallLocation"), value(raw, L"DisplayIcon"), value(raw, L"UninstallString"),
            value(raw, L"QuietUninstallString")}.matches(dir)) throw Registration;
    return baseline(version);
}

wstring hash(const void* data, DWORD bytes)
{
    BYTE digest[32];
    if (BCryptHash(BCRYPT_SHA256_ALG_HANDLE, nullptr, 0, static_cast<PUCHAR>(const_cast<void*>(data)),
        bytes, digest, sizeof(digest)) != 0)
        throw Unverified;
    wstring hex;
    for (auto b : digest) {
        hex += L"0123456789ABCDEF"[b >> 4];
        hex += L"0123456789ABCDEF"[b & 15];
    }
    return hex;
}

bool safeEntry(DWORD attributes, DWORD links, bool directory)
{
    return !(attributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DEVICE | FILE_ATTRIBUTE_OFFLINE)) &&
        !!(attributes & FILE_ATTRIBUTE_DIRECTORY) == directory && (directory || links == 1);
}

Handle openEntry(const wstring& path, bool directory)
{
    HANDLE raw = CreateFileW(path.c_str(), GENERIC_READ, directory ? FILE_SHARE_READ | FILE_SHARE_WRITE : 0,
        nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_BACKUP_SEMANTICS, nullptr);
    if (raw == INVALID_HANDLE_VALUE) throw GetLastError() == ERROR_SHARING_VIOLATION ? Busy : Permissions;
    Handle handle(raw, CloseHandle);
    BY_HANDLE_FILE_INFORMATION info{};
    wchar_t finalPath[1024]{};
    DWORD size = GetFinalPathNameByHandleW(raw, finalPath, _countof(finalPath), FILE_NAME_NORMALIZED);
    if (!size || size >= _countof(finalPath) || L"\\\\?\\" + path != finalPath ||
        !GetFileInformationByHandle(raw, &info) || !safeEntry(info.dwFileAttributes, info.nNumberOfLinks, directory))
        throw Permissions;
    checkAcl(raw, SE_FILE_OBJECT);
    return handle;
}

void checkStreams(const wstring& path)
{
    WIN32_FIND_STREAM_DATA stream{};
    HANDLE raw = FindFirstStreamW(path.c_str(), FindStreamInfoStandard, &stream, 0);
    if (raw == INVALID_HANDLE_VALUE) {
        if (GetLastError() == ERROR_HANDLE_EOF) return;
        throw Unverified;
    }
    Search search(raw, FindClose);
    if (wcscmp(stream.cStreamName, L"::$DATA") || FindNextStreamW(raw, &stream) || GetLastError() != ERROR_HANDLE_EOF)
        throw Contents;
}

struct Inventory {
    int directories = 0;
    std::vector<wstring> files;
    wstring uninstaller, log;

    void scan(const wstring& root, const wstring& relative)
    {
        const auto path = root + relative;
        auto folder = openEntry(path, true);
        checkStreams(path);
        WIN32_FIND_DATAW item{};
        HANDLE raw = FindFirstFileW((path + L"\\*").c_str(), &item);
        if (raw == INVALID_HANDLE_VALUE) throw Contents;
        Search search(raw, FindClose);
        do {
            wstring name = item.cFileName;
            if (name == L"." || name == L"..") continue;
            const auto child = relative + L"\\" + name;
            if (item.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) throw Permissions;
            if (item.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) {
                if (++directories > 24) throw Contents;
                scan(root, child);
            } else {
                auto file = openEntry(root + child, false);
                checkStreams(root + child);
                LARGE_INTEGER length{};
                if (!GetFileSizeEx(file.get(), &length) || length.QuadPart < 0 || length.QuadPart > 32 * 1024 * 1024)
                    throw Contents;
                std::vector<BYTE> data(length.LowPart);
                DWORD read = 0;
                if (!ReadFile(file.get(), data.data(), length.LowPart, &read, nullptr) || read != length.LowPart)
                    throw Unverified;
                auto digest = hash(data.data(), read);
                if (child == L"\\unins000.exe") uninstaller = digest;
                else if (child == L"\\unins000.dat") log = digest;
                else {
                    if (files.size() >= 497) throw Contents;
                    files.push_back(child.substr(1) + L"|" + digest + L"\n");
                }
            }
        } while (FindNextFileW(raw, &item));
        if (GetLastError() != ERROR_NO_MORE_FILES) throw Unverified;
    }

    bool matches(const Baseline& expected)
    {
        if (directories != 24 || files.size() != 497 || uninstaller != expected.uninstaller || log != expected.log) return false;
        std::sort(files.begin(), files.end());
        wstring listing;
        for (const auto& line : files) listing += line;
        return hash(listing.data(), static_cast<DWORD>(listing.size() * sizeof(wchar_t))) == expected.payload;
    }
};

void checkIdle()
{
    HANDLE raw = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
    if (raw == INVALID_HANDLE_VALUE) throw Unverified;
    Handle snapshot(raw, CloseHandle);
    PROCESSENTRY32W process{};
    process.dwSize = sizeof(process);
    if (!Process32FirstW(raw, &process)) throw Unverified;
    do {
        if (!_wcsicmp(process.szExeFile, L"MissionView.exe") || !_wcsicmp(process.szExeFile, L"WindowScatter.exe"))
            throw Busy;
    } while (Process32NextW(raw, &process));
    if (GetLastError() != ERROR_NO_MORE_FILES) throw Unverified;
}

Result destination(bool installed, DWORD attributes, DWORD error)
{
    if (attributes == INVALID_FILE_ATTRIBUTES)
        return error == ERROR_FILE_NOT_FOUND && !installed ? Fresh : Registration;
    if (!installed) return Registration;
    return safeEntry(attributes, 1, true) ? Upgrade : Permissions;
}

Result check(const wstring& dir)
{
    HKEY raw = nullptr;
    if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, CurrentVersion, 0, KEY_READ | KEY_WOW64_64KEY, &raw) != ERROR_SUCCESS)
        return WrongPath;
    std::unique_ptr<HKEY__, decltype(&RegCloseKey)> key(raw, RegCloseKey);
    auto root = value(raw, L"ProgramFilesDir");
    if (root.size() <= 3 || root.substr(1, 2) != L":\\" || root.find(L'\\', 3) != wstring::npos ||
        dir != root + Folder || GetDriveTypeW(root.substr(0, 3).c_str()) != DRIVE_FIXED) return WrongPath;
    auto parent = openEntry(root, true);
    checkIdle();
    const auto installed = registered(dir);
    const auto attributes = GetFileAttributesW(dir.c_str());
    const auto action = destination(installed != nullptr, attributes, GetLastError());
    if (action != Upgrade) return action;
    Inventory inventory;
    inventory.scan(dir, L"");
    if (!inventory.matches(*installed)) return Contents;
    checkIdle();
    return Upgrade;
}
}

extern "C" int __stdcall CheckProtectedInstall(const wchar_t* dir) noexcept
{
    try { return dir ? check(dir) : WrongPath; }
    catch (Result error) { return error; }
    catch (const std::exception&) { return Unverified; }
}

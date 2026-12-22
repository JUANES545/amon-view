#include "../installer/ProtectedUpgrade.cpp"
#include <cassert>
#include <cstdio>

bool accepts(const wchar_t* text, bool registry = false)
{
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    assert(ConvertStringSecurityDescriptorToSecurityDescriptorW(text, SDDL_REVISION_1, &descriptor, nullptr));
    Local release(descriptor, LocalFree);
    PSID owner = nullptr;
    PACL acl = nullptr;
    BOOL present, defaulted;
    assert(GetSecurityDescriptorOwner(descriptor, &owner, &defaulted));
    assert(GetSecurityDescriptorDacl(descriptor, &present, &acl, &defaulted));
    return safeAcl(owner, acl, registry);
}

int wmain(int argc, wchar_t* argv[])
{
    const wstring dir = L"C:\\Program Files\\Amon View Protected";
    auto command = L"\"" + dir + L"\\unins000.exe\"";
    Installation previous{L"1.2.2", dir, dir + L"\\", dir + L"\\MissionView.exe", command, command + L" /SILENT"};
    for (auto version : {L"1.2.2", L"1.2.14", L"1.2.17", L"1.2.18"}) {
        previous.version = version;
        assert(previous.matches(dir));
        assert(matchesName(version, L"Amon View version " + previous.version) == (previous.version == L"1.2.18"));
        assert(matchesName(version, L"Amon View (Protected) version " + previous.version) == (previous.version != L"1.2.18"));
        assert(!matchesName(version, L"Amon View version 1.2.19"));
        for (auto field : {&Installation::path, &Installation::location, &Installation::icon,
                           &Installation::uninstall, &Installation::quiet}) {
            auto changed = previous;
            changed.*field = L"C:\\other\\app.exe";
            assert(!changed.matches(dir));
        }
    }
    for (auto version : {L"1.2.15", L"1.2.16", L"1.2.19", L"1.2.17.0"}) {
        previous.version = version;
        assert(!previous.matches(dir));
    }
    assert(accepts(L"O:BAD:(A;;FA;;;BA)(A;;FRFX;;;BU)"));
    assert(!accepts(L"O:BUD:(A;;FR;;;BU)"));
    assert(!accepts(L"O:BAD:(A;;FW;;;BU)"));
    assert(!accepts(L"O:BAD:(A;OIIO;GA;;;BU)"));
    assert(!accepts(L"O:BAD:(A;;KW;;;BU)", true));
    assert(!accepts(L"O:BAD:(A;;KA;;;S-1-5-13)", true));
    assert(!accepts(L"O:BA"));
    assert(safeEntry(FILE_ATTRIBUTE_ARCHIVE, 1, false));
    assert(!safeEntry(FILE_ATTRIBUTE_ARCHIVE, 2, false));
    assert(!safeEntry(FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY, 1, true));
    assert(!safeEntry(FILE_ATTRIBUTE_REPARSE_POINT, 1, false));
    assert(!safeEntry(FILE_ATTRIBUTE_DIRECTORY, 1, false));
    assert(destination(false, INVALID_FILE_ATTRIBUTES, ERROR_FILE_NOT_FOUND) == Fresh);
    assert(destination(false, INVALID_FILE_ATTRIBUTES, ERROR_ACCESS_DENIED) == Registration);
    assert(destination(false, FILE_ATTRIBUTE_DIRECTORY, 0) == Registration);
    assert(destination(true, INVALID_FILE_ATTRIBUTES, ERROR_FILE_NOT_FOUND) == Registration);
    assert(destination(true, FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY, 0) == Permissions);
    assert(destination(true, FILE_ATTRIBUTE_ARCHIVE, 0) == Permissions);
    assert(destination(true, FILE_ATTRIBUTE_DIRECTORY, 0) == Upgrade);
    {
        Handle held(CreateFileW(argv[0], GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr), CloseHandle);
        assert(held.get() != INVALID_HANDLE_VALUE);
        try { openEntry(argv[0], false); assert(false); }
        catch (Result status) { assert(status == Busy); }
    }
    assert(CheckProtectedInstall(L"C:\\Users\\Example\\Amon View Protected") == WrongPath);
    Inventory invalid;
    invalid.directories = 24;
    invalid.files.resize(497, L"unrecognized.txt|0000\n");
    for (const auto& expected : Baselines) {
        invalid.uninstaller = expected.uninstaller;
        invalid.log = expected.log;
        assert(!invalid.matches(expected));
    }
    puts("Fresh, registration, version, path, ACL, link, busy file and content fixtures passed.");
    if (argc == 1) return 0;
    const bool busy = argc == 4 && wstring(argv[3]) == L"--expect-busy";
    if (argc != 3 && !busy) return 1;
    HMODULE dll = LoadLibraryExW(argv[1], nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    assert(dll);
    auto preflight = reinterpret_cast<decltype(&CheckProtectedInstall)>(GetProcAddress(dll, "CheckProtectedInstall"));
    assert(preflight);
    const int result = preflight(argv[2]);
    printf("Installed protected preflight: %d (expected %d)\n", result, busy ? Busy : Upgrade);
    if (result != (busy ? Busy : Upgrade)) return 1;
    // While the regular edition is open, independently check the idle protected files.
    const auto expected = registered(argv[2]);
    assert(expected);
    printf("Checking registered protected %ls\n", expected->version);
    Inventory reference;
    reference.scan(argv[2], L"");
    assert(reference.matches(*expected));
    for (const auto& other : Baselines) {
        if (&other == expected) continue;
        reference.uninstaller = other.uninstaller;
        reference.log = other.log;
        assert(!reference.matches(*expected));
        assert(!reference.matches(other));
    }
    reference.uninstaller = expected->uninstaller;
    reference.log.clear();
    assert(!reference.matches(*expected));
    reference.log = expected->log;
    reference.uninstaller.clear();
    assert(!reference.matches(*expected));
    reference.uninstaller = expected->uninstaller;
    ++reference.directories;
    assert(!reference.matches(*expected));
    --reference.directories;
    reference.files.push_back(L"extra.txt|0000\n");
    assert(!reference.matches(*expected));
    reference.files.pop_back();
    reference.files.front()[0] ^= 1;
    assert(!reference.matches(*expected));
    reference.files.pop_back();
    assert(!reference.matches(*expected));
    puts("Original inventory accepted; wrong Inno records, extra directories, extra, modified and missing files rejected in memory.");
}

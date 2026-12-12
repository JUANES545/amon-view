use crate::input;
use std::{
    ffi::OsString,
    fs::{self, File, OpenOptions},
    io::{self, Write},
    os::windows::{
        ffi::{OsStrExt, OsStringExt},
        fs::{MetadataExt, OpenOptionsExt},
        io::IntoRawHandle,
    },
    path::{Component, Path, PathBuf, Prefix},
};

const PREVIEW: &str = "RustPersonalPreview";
const SETTINGS: &str = "settings.json";
const REPARSE_POINT: u32 = 0x400;
const OPEN_REPARSE_POINT: u32 = 0x0020_0000;
const BACKUP_SEMANTICS: u32 = 0x0200_0000;
const DELETE_ON_CLOSE: u32 = 0x0400_0000;
const SHARE_READ: u32 = 1;
const SHARE_WRITE: u32 = 2;

#[link(name = "kernel32")]
unsafe extern "system" {
    fn ReplaceFileW(
        target: *const u16,
        replacement: *const u16,
        backup: *const u16,
        flags: u32,
        exclude: usize,
        reserved: usize,
    ) -> i32;
    fn MoveFileExW(source: *const u16, target: *const u16, flags: u32) -> i32;
}

#[link(name = "ole32")]
unsafe extern "system" {
    fn CoCreateGuid(guid: *mut [u32; 4]) -> i32;
}

fn invalid() -> io::Error {
    io::Error::from_raw_os_error(87)
}

fn root(local_app_data: &[u16]) -> io::Result<PathBuf> {
    if local_app_data.contains(&0) {
        return Err(invalid());
    }
    let path = PathBuf::from(OsString::from_wide(local_app_data));
    if !path.is_absolute()
        || path.components().any(|c| match c {
            Component::ParentDir => true,
            Component::Prefix(prefix) => {
                matches!(prefix.kind(), Prefix::DeviceNS(_) | Prefix::Verbatim(_))
            }
            _ => false,
        })
    {
        return Err(invalid());
    }
    Ok(path.join("MissionView"))
}

fn missing<T>(result: io::Result<T>) -> io::Result<Option<T>> {
    match result {
        Err(e) if matches!(e.raw_os_error(), Some(2 | 3)) => Ok(None),
        other => other.map(Some),
    }
}

fn directory(path: &Path, create: bool) -> io::Result<File> {
    if create {
        match fs::create_dir(path) {
            Err(e) if e.kind() == io::ErrorKind::AlreadyExists => {}
            other => other?,
        }
    }
    open_directory(path, SHARE_READ)
}

fn open_directory(path: &Path, share: u32) -> io::Result<File> {
    let file = OpenOptions::new()
        .read(true)
        .share_mode(share)
        .custom_flags(BACKUP_SEMANTICS | OPEN_REPARSE_POINT)
        .open(path)?;
    let meta = file.metadata()?;
    if !meta.is_dir() || meta.file_attributes() & REPARSE_POINT != 0 {
        return Err(invalid());
    }
    Ok(file)
}

fn profile(path: &Path) -> io::Result<Option<File>> {
    let file = missing(
        OpenOptions::new()
            .read(true)
            .share_mode(SHARE_READ)
            .custom_flags(OPEN_REPARSE_POINT)
            .open(path),
    )?;
    if let Some(ref file) = file {
        let meta = file.metadata()?;
        if !meta.is_file() || meta.file_attributes() & REPARSE_POINT != 0 {
            return Err(invalid());
        }
    }
    Ok(file)
}

// The host validates the returned bytes before creating a new profile.
#[cfg(not(feature = "production"))]
fn open(root: &Path) -> io::Result<(Option<File>, bool)> {
    let Some(_root) = missing(directory(root, false))? else {
        return Ok((None, true));
    };
    let preview = root.join(PREVIEW);
    if let Some(_preview) = missing(directory(&preview, false))?
        && let Some(file) = profile(&preview.join(SETTINGS))?
    {
        return Ok((Some(file), false));
    }
    Ok((profile(&root.join(SETTINGS))?, true))
}

#[cfg(feature = "production")]
fn open(root: &Path) -> io::Result<(Option<File>, bool)> {
    let Some(_root) = missing(directory(root, false))? else {
        return Ok((None, true));
    };
    if let Some(file) = profile(&root.join(SETTINGS))? {
        return Ok((Some(file), false));
    }
    let old = root.join(PREVIEW);
    if let Some(_old) = missing(directory(&old, false))? {
        return Ok((profile(&old.join(SETTINGS))?, true));
    }
    Ok((None, true))
}

fn write(root: &Path, bytes: &[u8], overwrite: bool) -> io::Result<()> {
    #[cfg(not(feature = "production"))]
    let _root = directory(root, true)?;
    #[cfg(not(feature = "production"))]
    let destination = &root.join(PREVIEW);
    #[cfg(feature = "production")]
    let destination = root;
    let strict = directory(destination, true)?;
    let destination = fs::canonicalize(destination)?;
    let target = destination.join(SETTINGS);
    let replace = overwrite
        && match missing(fs::symlink_metadata(&target))? {
            None => false,
            Some(m) if m.is_file() && m.file_attributes() & REPARSE_POINT == 0 => true,
            Some(_) => return Err(invalid()),
        };
    let mut guid = [0; 4];
    if unsafe { CoCreateGuid(&mut guid) } < 0 {
        return Err(io::Error::other(
            "Could not allocate a temporary profile name.",
        ));
    }
    let [a, b, c, d] = guid;
    let temp = destination.join(format!(".settings-{a:08x}{b:08x}{c:08x}{d:08x}.tmp"));
    // Windows opens the destination directory for FILE_ADD_FILE during a path-based rename.
    // Keep denying directory deletion; the unmovable child keeps it nonempty so it cannot
    // become a junction when we release the stricter handle for the commit.
    let _pin = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .custom_flags(DELETE_ON_CLOSE)
        .open(temp.with_extension("pin"))?;
    let _commit_directory = open_directory(&destination, SHARE_READ | SHARE_WRITE)?;
    let mut file = OpenOptions::new()
        .create_new(true)
        .write(true)
        .share_mode(0)
        .open(&temp)?;
    let result = (|| {
        file.write_all(bytes)?;
        file.sync_all()?;
        drop(file);
        drop(strict);
        let wide = |p: &Path| p.as_os_str().encode_wide().chain([0]).collect::<Vec<_>>();
        let (temp, target) = (wide(&temp), wide(&target));
        let ok = unsafe {
            if replace {
                ReplaceFileW(target.as_ptr(), temp.as_ptr(), std::ptr::null(), 0, 0, 0)
            } else {
                MoveFileExW(temp.as_ptr(), target.as_ptr(), 0) // never overwrite a first-run winner
            }
        };
        if ok == 0 {
            Err(io::Error::last_os_error())
        } else {
            Ok(())
        }
    })();
    if result.is_err() {
        fs::remove_file(temp)?;
    }
    result
}

fn status(result: io::Result<()>) -> u32 {
    result
        .err()
        .map_or(0, |e| e.raw_os_error().unwrap_or(31) as u32)
}

/// # Safety
/// `base` borrows `n` UTF-16 units from Windows' LocalApplicationData path. Output slots
/// are writable and disjoint. Only a successful nonzero handle transfers ownership.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_preferences_open(
    base: *const u16,
    n: i32,
    handle: *mut isize,
    seed: *mut i32,
) -> u32 {
    if handle.is_null() || seed.is_null() {
        return 87;
    }
    unsafe {
        handle.write(0);
        seed.write(0);
    }
    status((|| {
        let root = root(unsafe { input(base, n) }.ok_or_else(invalid)?)?;
        let (file, needs_seed) = open(&root)?;
        unsafe {
            seed.write(i32::from(needs_seed));
            handle.write(file.map_or(0, |f| f.into_raw_handle() as isize));
        }
        Ok(())
    })())
}

/// # Safety
/// Input spans stay readable during this call. `bytes` contains a validated, serialized
/// profile. The destination is fixed by the crate, never supplied across the ABI.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn amon_preferences_write(
    base: *const u16,
    n: i32,
    bytes: *const u8,
    len: i32,
    overwrite: i32,
) -> u32 {
    if !(0..=1).contains(&overwrite) || len <= 0 {
        return 87;
    }
    status((|| {
        let root = root(unsafe { input(base, n) }.ok_or_else(invalid)?)?;
        write(
            &root,
            unsafe { input(bytes, len) }.ok_or_else(invalid)?,
            overwrite == 1,
        )
    })())
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn first_run_never_replaces_a_competing_profile() {
        let mut guid = [0; 4];
        assert_eq!(unsafe { CoCreateGuid(&mut guid) }, 0);
        let root = std::env::temp_dir().join(format!("AmonSeedFixture-{guid:x?}"));
        fs::create_dir(&root).unwrap();
        let existing = br#"{"Hotkey":"Win+F12"}"#;
        write(&root, existing, false).unwrap();
        assert!(write(&root, b"{}", false).is_err());
        let destination = if cfg!(feature = "production") { root.clone() } else { root.join(PREVIEW) };
        assert_eq!(fs::read(destination.join(SETTINGS)).unwrap(), existing);
        assert_eq!(fs::read_dir(&destination).unwrap().count(), 1);
        assert_eq!(root.join(SETTINGS).exists(), cfg!(feature = "production"));
        fs::remove_dir_all(root).unwrap();
    }

    #[cfg(feature = "production")]
    #[test]
    fn saving_respects_an_open_profile_and_cleans_up_after_commit() {
        let mut guid = [0; 4];
        assert_eq!(unsafe { CoCreateGuid(&mut guid) }, 0);
        let root = std::env::temp_dir().join(format!("AmonSaveFixture-{guid:x?}"));
        fs::create_dir(&root).unwrap();
        let target = root.join(SETTINGS);
        fs::write(&target, b"original").unwrap();

        let reader = profile(&target).unwrap().unwrap();
        assert!(write(&root, b"new", true).is_err());
        assert_eq!(fs::read(&target).unwrap(), b"original");
        assert_eq!(fs::read_dir(&root).unwrap().count(), 1);
        drop(reader);
        write(&root, b"new", true).unwrap();
        assert_eq!(fs::read(&target).unwrap(), b"new");
        assert_eq!(fs::read_dir(&root).unwrap().count(), 1);
        fs::remove_dir_all(root).unwrap();
    }

    #[cfg(feature = "production")]
    #[test]
    fn canonical_profile_wins_and_an_invalid_canonical_target_is_not_a_missing_file() {
        use std::io::Read;
        let mut guid = [0; 4];
        assert_eq!(unsafe { CoCreateGuid(&mut guid) }, 0);
        let root = std::env::temp_dir().join(format!("AmonCanonicalFixture-{guid:x?}"));
        let old = root.join(PREVIEW).join(SETTINGS);
        fs::create_dir_all(old.parent().unwrap()).unwrap();
        fs::write(&old, b"old").unwrap();
        let read = || {
            let (file, seed) = open(&root).unwrap();
            let mut data = String::new();
            file.unwrap().read_to_string(&mut data).unwrap();
            (data, seed)
        };
        assert_eq!(read(), ("old".into(), true));
        write(&root, b"canonical", false).unwrap();
        assert_eq!(read(), ("canonical".into(), false));
        assert_eq!(fs::read(&old).unwrap(), b"old");
        fs::remove_file(root.join(SETTINGS)).unwrap();
        fs::create_dir(root.join(SETTINGS)).unwrap();
        assert!(open(&root).is_err());
        fs::remove_dir_all(root).unwrap();
    }
}

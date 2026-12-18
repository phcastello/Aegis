// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use crate::{updates, DownloadProgress};
use rustix::fs::{fcntl_add_seals, memfd_create, MemfdFlags, SealFlags};
use semver::Version;
use serde::Serialize;
use serde_json::Value;
use std::{
    fs::File,
    io::{self, Write},
    os::fd::AsRawFd,
    os::unix::process::CommandExt,
    path::Path,
    process::{Command, Stdio},
    sync::Mutex,
    time::Duration,
};
use tauri::{ipc::Channel, Manager, Resource, ResourceId, Webview};
use tauri_plugin_updater::{Update, UpdaterExt};

const TARGET: &str = "linux-x86_64-rpm";
const RELEASE_ROOT: &str = "https://github.com/phcastello/Aegis/releases/download/node-fedora-v";
const ASSET_NAME: &str = "Aegis-Fedora-x86_64.rpm";
const EXECUTABLE: &str = "/usr/bin/aegis-node";
const RPM: &str = "/usr/bin/rpm";
const PKEXEC: &str = "/usr/bin/pkexec";
const RPM_FORMAT: &str = "%{NAME}\t%{EPOCHNUM}\t%{VERSION}\t%{RELEASE}\t%{ARCH}\n";
const CHECK_TIMEOUT: Duration = Duration::from_secs(10);
const DOWNLOAD_TIMEOUT: Duration = Duration::from_secs(120);
const MAX_PACKAGE_BYTES: u64 = 64 * 1024 * 1024;
static INSTALL_LOCK: Mutex<()> = Mutex::new(());

#[derive(Clone, Debug, PartialEq, Eq)]
struct PackageVersion {
    version: String,
    release: String,
}

impl PackageVersion {
    fn from_semver(version: &Version) -> Option<Self> {
        if !updates::supported_version(version) {
            return None;
        }
        let release = if version.pre.is_empty() {
            "1".into()
        } else {
            let number = version.pre.as_str().strip_prefix("unstable.")?;
            let parsed = number.parse::<u32>().ok()?;
            if parsed == 0 || parsed.to_string() != number {
                return None;
            }
            format!("0.unstable.{number}")
        };
        Some(Self {
            version: format!("{}.{}.{}", version.major, version.minor, version.patch),
            release,
        })
    }

    fn validate_rpm_query(&self, output: &[u8]) -> Result<(), &'static str> {
        let line = std::str::from_utf8(output)
            .ok()
            .and_then(|line| line.strip_suffix('\n'))
            .ok_or("update_package_mismatch")?;
        let fields = line.split('\t').collect::<Vec<_>>();
        let ["aegis", "0", version, release, "x86_64"] = fields.as_slice() else {
            return Err("update_package_mismatch");
        };
        if *version != self.version || *release != self.release {
            return Err("update_version_mismatch");
        }
        Ok(())
    }
}

struct FedoraMetadata {
    version: Version,
    package: PackageVersion,
    sha256: String,
    source_commit: String,
    published_at: String,
}

impl FedoraMetadata {
    fn validate(
        raw: &Value,
        current: &Version,
        selected_version: &str,
        selected_url: &str,
        selected_signature: &str,
    ) -> Result<Self, &'static str> {
        let version = Version::parse(selected_version).map_err(|_| "update_metadata_invalid")?;
        let package = PackageVersion::from_semver(&version).ok_or("update_metadata_invalid")?;
        if raw["schema"].as_u64() != Some(1)
            || raw["version"].as_str() != Some(selected_version)
            || version <= *current
        {
            return Err("update_metadata_invalid");
        }
        let source_commit = raw["sourceCommit"]
            .as_str()
            .filter(|value| lowercase_hex(value, 40))
            .ok_or("update_metadata_invalid")?;
        let published_at = raw["pub_date"]
            .as_str()
            .filter(|value| chrono::DateTime::parse_from_rfc3339(value).is_ok())
            .ok_or("update_metadata_invalid")?;
        let asset = &raw["platforms"][TARGET];
        let expected = format!("{RELEASE_ROOT}{version}/{ASSET_NAME}");
        if selected_url != expected
            || asset["url"].as_str() != Some(selected_url)
            || asset["signature"].as_str() != Some(selected_signature)
            || selected_signature.is_empty()
        {
            return Err("update_asset_mismatch");
        }
        let sha256 = asset["sha256"]
            .as_str()
            .filter(|value| lowercase_hex(value, 64))
            .ok_or("update_metadata_invalid")?;
        Ok(Self {
            version,
            package,
            sha256: sha256.into(),
            source_commit: source_commit.into(),
            published_at: published_at.into(),
        })
    }
}

fn lowercase_hex(value: &str, length: usize) -> bool {
    value.len() == length
        && value
            .bytes()
            .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte))
}

struct CheckedUpdate {
    update: Update,
    metadata: FedoraMetadata,
    installed: PackageVersion,
}
impl Resource for CheckedUpdate {}

struct VerifiedPackage {
    update_rid: ResourceId,
    file: File,
}
impl Resource for VerifiedPackage {}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
pub(crate) struct LinuxUpdate {
    update_rid: ResourceId,
    version: String,
    source_commit: String,
    published_at: String,
}

#[tauri::command]
pub(crate) async fn check_linux_update(webview: Webview) -> Result<Option<LinuxUpdate>, String> {
    let app = webview.app_handle();
    if !cfg!(target_arch = "x86_64")
        || app.env().appimage.is_some()
        || std::env::current_exe().ok().as_deref() != Some(Path::new(EXECUTABLE))
    {
        return Ok(None);
    }
    let current =
        Version::parse(env!("CARGO_PKG_VERSION")).map_err(|_| "update_metadata_invalid")?;
    let installed = PackageVersion::from_semver(&current).ok_or("update_metadata_invalid")?;
    let initial = installed.clone();
    tauri::async_runtime::spawn_blocking(move || validate_installed(&initial))
        .await
        .map_err(|_| "update_package_mismatch")??;

    // The RPM header keeps the base version, even when the running application's
    // version includes a prerelease. Compare the executable's compiled version.
    let comparison_version = current.clone();
    let update = app
        .updater_builder()
        .target(TARGET)
        .timeout(CHECK_TIMEOUT)
        .version_comparator(move |_, release| release.version > comparison_version)
        .build()
        .map_err(|_| "update_metadata_invalid")?
        .check()
        .await
        .map_err(|error| match error {
            tauri_plugin_updater::Error::TargetNotFound(_)
            | tauri_plugin_updater::Error::TargetsNotFound(_) => "update_metadata_invalid",
            _ => "update_feed_unavailable",
        })?;
    let Some(update) = update else {
        return Ok(None);
    };
    let metadata = FedoraMetadata::validate(
        &update.raw_json,
        &current,
        &update.version,
        update.download_url.as_str(),
        &update.signature,
    )?;
    let mut available = LinuxUpdate {
        update_rid: 0,
        version: metadata.version.to_string(),
        source_commit: metadata.source_commit.clone(),
        published_at: metadata.published_at.clone(),
    };
    available.update_rid = webview.resources_table().add(CheckedUpdate {
        update,
        metadata,
        installed,
    });
    Ok(Some(available))
}

#[tauri::command]
pub(crate) async fn prepare_linux_update(
    webview: Webview,
    update_rid: ResourceId,
    on_progress: Channel<DownloadProgress>,
) -> Result<ResourceId, String> {
    let checked = webview
        .resources_table()
        .get::<CheckedUpdate>(update_rid)
        .map_err(|_| "update_asset_mismatch")?;
    let oversized = tokio::sync::Notify::new();
    let mut received = 0u64;
    let download = checked.update.download(
        |chunk, total| {
            received = received.saturating_add(chunk as u64);
            if received > MAX_PACKAGE_BYTES || total.is_some_and(|size| size > MAX_PACKAGE_BYTES) {
                oversized.notify_one();
            } else {
                let _ = on_progress.send(DownloadProgress { received, total });
            }
        },
        || {},
    );
    let bytes = tokio::select! {
        biased;
        _ = oversized.notified() => return Err("update_archive_invalid".into()),
        result = tokio::time::timeout(DOWNLOAD_TIMEOUT, download) => {
            result.map_err(|_| "update_download_failed")?.map_err(download_error)?
        },
    };
    if bytes.is_empty() || bytes.len() as u64 > MAX_PACKAGE_BYTES {
        return Err("update_archive_invalid".into());
    }
    let file = tauri::async_runtime::spawn_blocking(move || {
        updates::verify_installer_hash(&bytes, &checked.metadata.sha256)?;
        let file = sealed_package(&bytes).map_err(|_| "update_archive_invalid")?;
        validate_rpm("--package", &rpm_path(&file), &checked.metadata.package)?;
        Ok::<_, String>(file)
    })
    .await
    .map_err(|_| "update_archive_invalid")??;
    Ok(webview
        .resources_table()
        .add(VerifiedPackage { update_rid, file }))
}

fn download_error(error: tauri_plugin_updater::Error) -> &'static str {
    match error {
        tauri_plugin_updater::Error::Minisign(_)
        | tauri_plugin_updater::Error::Base64(_)
        | tauri_plugin_updater::Error::SignatureUtf8(_)
        | tauri_plugin_updater::Error::MissingSignedVersion
        | tauri_plugin_updater::Error::SignedVersionMismatch { .. } => "update_signature_mismatch",
        _ => "update_download_failed",
    }
}

fn sealed_package(bytes: &[u8]) -> io::Result<File> {
    let fd = memfd_create(
        c"aegis-update.rpm",
        MemfdFlags::CLOEXEC | MemfdFlags::ALLOW_SEALING | MemfdFlags::NOEXEC_SEAL,
    )?;
    let mut file = File::from(fd);
    file.write_all(bytes)?;
    fcntl_add_seals(
        &file,
        SealFlags::SEAL | SealFlags::WRITE | SealFlags::GROW | SealFlags::SHRINK,
    )?;
    Ok(file)
}

fn rpm_path(file: &File) -> String {
    // pkexec closes inherited descriptors. The live parent retains this sealed
    // descriptor for rpm; there is no writable filesystem package to replace.
    format!("/proc/{}/fd/{}", std::process::id(), file.as_raw_fd())
}

fn validate_installed(expected: &PackageVersion) -> Result<(), &'static str> {
    validate_rpm("--file", EXECUTABLE, expected)
}

fn validate_rpm(option: &str, path: &str, expected: &PackageVersion) -> Result<(), &'static str> {
    let output = Command::new(RPM)
        .args(["--query", "--queryformat", RPM_FORMAT, option, path])
        .stdin(Stdio::null())
        .output()
        .map_err(|_| "update_package_mismatch")?;
    if !output.status.success() {
        return Err("update_package_mismatch");
    }
    expected.validate_rpm_query(&output.stdout)
}

#[tauri::command]
pub(crate) async fn install_linux_update(
    webview: Webview,
    update_rid: ResourceId,
    bytes_rid: ResourceId,
) -> Result<(), String> {
    let (checked, package) = {
        let table = webview.resources_table();
        (
            table
                .get::<CheckedUpdate>(update_rid)
                .map_err(|_| "update_asset_mismatch")?,
            table
                .get::<VerifiedPackage>(bytes_rid)
                .map_err(|_| "update_archive_invalid")?,
        )
    };
    if package.update_rid != update_rid {
        return Err("update_asset_mismatch".into());
    }
    tauri::async_runtime::spawn_blocking(move || {
        let _guard = INSTALL_LOCK.try_lock().map_err(|_| "update_install_busy")?;
        validate_installed(&checked.installed)?;
        let status = Command::new(PKEXEC)
            .args(["--disable-internal-agent", RPM, "-U", "--"])
            .arg(rpm_path(&package.file))
            .stdin(Stdio::null())
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .status()
            .map_err(|_| "update_authorization_failed")?;
        match status.code() {
            Some(0) => validate_installed(&checked.metadata.package),
            Some(126) => Err("update_install_cancelled"),
            Some(127) => Err("update_authorization_failed"),
            _ => Err("update_installer_failed"),
        }
    })
    .await
    .map_err(|_| "update_installer_failed")??;

    let _ = webview.resources_table().close(bytes_rid);
    webview.app_handle().exit(tauri::RESTART_EXIT_CODE);
    Ok(())
}

pub(crate) fn exit_or_restart(exit_code: i32) -> ! {
    if exit_code == tauri::RESTART_EXIT_CODE {
        // Keep the desktop service's main PID when replacing the installed binary.
        // A separate child can be stopped with the old process by the user manager.
        let error = Command::new(EXECUTABLE)
            .args(std::env::args_os().skip(1))
            .exec();
        eprintln!("Failed to restart Aegis after RPM update: {error}");
        std::process::exit(1);
    }
    std::process::exit(exit_code);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rejects_replayed_and_foreign_fedora_assets_before_download() {
        let version = "0.10.0-unstable.2";
        let current = Version::parse("0.10.0-unstable.1").unwrap();
        let url = format!("{RELEASE_ROOT}{version}/{ASSET_NAME}");
        let raw = serde_json::json!({
            "schema": 1, "version": version, "sourceCommit": "a".repeat(40),
            "pub_date": "2026-11-29T18:00:00-03:00",
            "platforms": { (TARGET): { "url": url, "sha256": "a".repeat(64), "signature": "fixture" } }
        });
        assert!(FedoraMetadata::validate(&raw, &current, version, &url, "fixture").is_ok());
        assert!(FedoraMetadata::validate(
            &raw,
            &Version::parse(version).unwrap(),
            version,
            &url,
            "fixture"
        )
        .is_err());
        assert!(FedoraMetadata::validate(
            &raw,
            &current,
            version,
            "https://wrong.invalid/Aegis-Fedora-x86_64.rpm",
            "fixture"
        )
        .is_err());
        assert!(
            FedoraMetadata::validate(&raw, &current, version, &url, "another signature").is_err()
        );
    }

    #[test]
    fn requires_the_exact_signed_rpm_identity_and_release() {
        let version = Version::parse("0.10.0-unstable.12").unwrap();
        let package = PackageVersion::from_semver(&version).unwrap();
        assert_eq!(
            package.validate_rpm_query(b"aegis\t0\t0.10.0\t0.unstable.12\tx86_64\n"),
            Ok(())
        );
        for fields in [
            b"aegis\t0\t0.10.0\t0.unstable.11\tx86_64\n".as_slice(),
            b"aegis\t1\t0.10.0\t0.unstable.12\tx86_64\n",
            b"aegis\t0\t0.10.0\t0.unstable.12\taarch64\n",
            b"foreign\t0\t0.10.0\t0.unstable.12\tx86_64\n",
        ] {
            assert!(package.validate_rpm_query(fields).is_err());
        }
        let rollback = Version::parse("0.10.0-unstable.12.rollback.1").unwrap();
        assert!(PackageVersion::from_semver(&rollback).is_none());
    }

    #[test]
    fn the_rpm_handoff_descriptor_cannot_be_rewritten_or_resized() {
        let mut file = sealed_package(b"test package").unwrap();
        assert_eq!(std::fs::read(rpm_path(&file)).unwrap(), b"test package");
        assert!(file.write_all(b"replacement").is_err());
        assert!(file.set_len(0).is_err());
    }
}

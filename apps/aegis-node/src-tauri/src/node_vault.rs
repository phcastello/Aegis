// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

use super::node_identity::{Record, Vault};
// Names are part of the persisted identity contract; preserve them across releases.
const SERVICE: &str = "com.aegis.node.identity.v1";
const USER: &str = "installation";
pub(crate) struct OsVault;
impl OsVault {
    pub fn initialize() -> Result<Self, String> {
        #[cfg(windows)]
        keyring_core::set_default_store(
            windows_native_keyring_store::Store::new().map_err(|_| storage_error())?,
        );
        #[cfg(target_os = "android")]
        keyring_core::set_default_store(
            android_native_keyring_store::Store::new_with_configuration(
                &std::collections::HashMap::from([("name", "aegis-node-identity-v1")]),
            )
            .map_err(|_| storage_error())?,
        );
        #[cfg(target_os = "linux")]
        keyring_core::set_default_store(
            zbus_secret_service_keyring_store::Store::new().map_err(|_| storage_error())?,
        );
        #[cfg(not(any(windows, target_os = "android", target_os = "linux")))]
        return Err("Esta plataforma não oferece armazenamento seguro de identidades.".into());
        #[cfg(any(windows, target_os = "android", target_os = "linux"))]
        Ok(Self)
    }
    #[cfg(any(windows, target_os = "android", target_os = "linux"))]
    fn entry() -> Result<keyring_core::Entry, String> {
        // Local persistence avoids roaming an installation's identity to another Windows PC.
        #[cfg(windows)]
        let modifiers = std::collections::HashMap::from([("persistence", "Local")]);
        #[cfg(target_os = "android")]
        let modifiers = std::collections::HashMap::new();
        #[cfg(target_os = "linux")]
        let modifiers =
            std::collections::HashMap::from([("label", "Identidade do dispositivo Aegis")]);
        keyring_core::Entry::new_with_modifiers(SERVICE, USER, &modifiers)
            .map_err(|_| storage_error())
    }
}
#[cfg(windows)]
pub(crate) fn scope_id() -> Result<Option<String>, String> {
    let origin = crate::config::configured_endpoint()?.base_url();
    match OsVault.load()? {
        Some(record) => record.scope_id(&origin),
        None => Ok(None),
    }
}
#[cfg(windows)]
pub(crate) fn scope_enabled() -> Result<bool, String> {
    let origin = crate::config::configured_endpoint()?.base_url();
    match OsVault.load()? {
        Some(record) => record.scope_enabled(&origin),
        None => Ok(false),
    }
}
fn storage_error() -> String {
    "O armazenamento seguro do sistema não está disponível. Nenhuma credencial será salva em arquivo comum.".into()
}
impl Vault for OsVault {
    fn load(&self) -> Result<Option<Record>, String> {
        #[cfg(any(windows, target_os = "android", target_os = "linux"))]
        match Self::entry()?.get_password() {
            Ok(value) => serde_json::from_str(&value)
                .map(Some)
                .map_err(|_| storage_error()),
            Err(keyring_core::Error::NoEntry) => Ok(None),
            Err(_) => Err(storage_error()),
        }
        #[cfg(not(any(windows, target_os = "android", target_os = "linux")))]
        Err(storage_error())
    }
    fn save(&self, record: &Record) -> Result<(), String> {
        #[cfg(any(windows, target_os = "android", target_os = "linux"))]
        {
            let value = serde_json::to_string(record).map_err(|_| storage_error())?;
            Self::entry()?
                .set_password(&value)
                .map_err(|_| storage_error())
        }
        #[cfg(not(any(windows, target_os = "android", target_os = "linux")))]
        {
            let _ = record;
            Err(storage_error())
        }
    }
}

#[cfg(all(test, any(windows, target_os = "linux")))]
mod tests {
    use super::*;
    // Three fresh processes share only a disposable OS keyring entry.
    #[test]
    #[cfg_attr(target_os = "linux", ignore = "requires an unlocked Secret Service")]
    fn secure_store_survives_process_restart_and_deletion() {
        if let Ok(mode) = std::env::var("AEGIS_VAULT_TEST_MODE") {
            OsVault::initialize().unwrap();
            let service = std::env::var("AEGIS_VAULT_TEST_SERVICE").unwrap();
            #[cfg(windows)]
            let modifiers = std::collections::HashMap::from([("persistence", "Local")]);
            #[cfg(target_os = "linux")]
            let modifiers = std::collections::HashMap::from([("label", "Aegis disposable test")]);
            let entry =
                keyring_core::Entry::new_with_modifiers(&service, "test", &modifiers).unwrap();
            match mode.as_str() {
                "write" => entry.set_password("disposable-test-value").unwrap(),
                "read" => {
                    assert_eq!(entry.get_password().unwrap(), "disposable-test-value");
                    entry.delete_credential().unwrap();
                }
                "deleted" => assert!(matches!(
                    entry.get_password(),
                    Err(keyring_core::Error::NoEntry)
                )),
                _ => panic!("Unknown test phase"),
            }
            return;
        }
        let service = format!("aegis-ci-{}", uuid::Uuid::new_v4());
        for mode in ["write", "read", "deleted"] {
            let mut child = std::process::Command::new(std::env::current_exe().unwrap());
            child.args([
                "--exact",
                "node_vault::tests::secure_store_survives_process_restart_and_deletion",
            ]);
            #[cfg(target_os = "linux")]
            child.arg("--ignored");
            let status = child
                .env("AEGIS_VAULT_TEST_MODE", mode)
                .env("AEGIS_VAULT_TEST_SERVICE", &service)
                .status()
                .unwrap();
            assert!(status.success(), "Secure store subprocess failed");
        }
    }
}

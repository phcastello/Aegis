// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

#[derive(Debug, PartialEq, serde::Serialize)]
#[serde(rename_all = "lowercase")]
pub enum Platform {
    Android,
    Windows,
    Linux,
    Unsupported,
}

impl Platform {
    pub fn as_str(&self) -> &'static str {
        match self {
            Self::Android => "android",
            Self::Windows => "windows",
            Self::Linux => "linux",
            Self::Unsupported => "unsupported",
        }
    }

    #[cfg(any(test, feature = "native-runtime"))]
    pub fn allows_local_navigation(&self, url: &url::Url) -> bool {
        if !url.username().is_empty() || url.password().is_some() || url.port().is_some() {
            return false;
        }

        match self {
            Self::Linux => url.scheme() == "tauri" && url.host_str() == Some("localhost"),
            Self::Android | Self::Windows => {
                url.scheme() == "https" && url.host_str() == Some("tauri.localhost")
            }
            Self::Unsupported => false,
        }
    }
}

pub fn current() -> Platform {
    if cfg!(target_os = "android") {
        Platform::Android
    } else if cfg!(target_os = "windows") {
        Platform::Windows
    } else if cfg!(target_os = "linux") {
        Platform::Linux
    } else {
        Platform::Unsupported
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn platform_contract_uses_lowercase_native_identifiers() {
        for platform in [
            Platform::Android,
            Platform::Windows,
            Platform::Linux,
            Platform::Unsupported,
        ] {
            assert_eq!(serde_json::to_value(&platform).unwrap(), platform.as_str());
        }
    }

    #[test]
    fn current_platform_matches_compilation_target() {
        let expected = if cfg!(target_os = "android") {
            Platform::Android
        } else if cfg!(target_os = "windows") {
            Platform::Windows
        } else if cfg!(target_os = "linux") {
            Platform::Linux
        } else {
            Platform::Unsupported
        };
        assert_eq!(current(), expected);
    }

    #[test]
    fn linux_webview_uses_only_its_local_custom_scheme() {
        for (raw, linux, windows) in [
            ("tauri://localhost/index.html", true, false),
            ("https://tauri.localhost/", false, true),
            ("tauri://localhost.evil.invalid/", false, false),
            ("tauri://user@localhost/", false, false),
            ("tauri://localhost:8000/", false, false),
            ("https://user@tauri.localhost/", false, false),
            ("file:///index.html", false, false),
        ] {
            let url = url::Url::parse(raw).unwrap();
            assert_eq!(
                Platform::Linux.allows_local_navigation(&url),
                linux,
                "{raw}"
            );
            assert_eq!(
                Platform::Windows.allows_local_navigation(&url),
                windows,
                "{raw}"
            );
            assert_eq!(
                Platform::Android.allows_local_navigation(&url),
                windows,
                "{raw}"
            );
        }
    }
}

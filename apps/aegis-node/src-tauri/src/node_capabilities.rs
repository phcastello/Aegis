// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! Build support for existing foreground interactive audio, not permission or remote delivery.
use serde::{Deserialize, Serialize};
#[derive(Clone, Debug, Deserialize, Serialize, PartialEq, Eq)]
#[serde(deny_unknown_fields)]
pub struct NodeCapability {
    pub name: String,
    pub version: u32,
}
pub(crate) struct CapabilityRegistry;
pub(crate) const REMINDER_OPPORTUNITY: &str = "reminder.opportunity";
impl CapabilityRegistry {
    // Supported Tauri builds embed shared push-to-talk/MediaRecorder and PCM/WebAudio.
    // Unknown/unsupported builds advertise nothing. No notification/location placeholders.
    pub fn current() -> Vec<NodeCapability> {
        match crate::platform::current() {
            crate::platform::Platform::Windows | crate::platform::Platform::Android => {
                let mut capabilities = Self::audio(true, true);
                if cfg!(feature = "native-runtime") {
                    for name in [
                        "notification.show",
                        "conversation.notify",
                        "reminder.notify",
                        "reminder.withdraw",
                        REMINDER_OPPORTUNITY,
                    ] {
                        capabilities.push(NodeCapability {
                            name: name.into(),
                            version: 1,
                        });
                    }
                    if crate::platform::current() == crate::platform::Platform::Windows {
                        capabilities.push(NodeCapability {
                            name: "conversation.sync".into(),
                            version: 1,
                        });
                    }
                    if matches!(
                        crate::platform::current(),
                        crate::platform::Platform::Android
                    ) {
                        // geofence.monitor 2: the phone also watches "quiet" rules (delay, hour, items, urgency) and only reports the crossing.
                        for (name, version) in [("location.current", 1), ("geofence.monitor", 2), ("answer.status", 1)] {
                            capabilities.push(NodeCapability {
                                name: name.into(),
                                version,
                            });
                        }
                    }
                }
                capabilities
            }
            crate::platform::Platform::Unsupported => Vec::new(),
            crate::platform::Platform::Linux => {
                let mut capabilities = Self::audio(true, true);
                if cfg!(feature = "native-runtime") {
                    capabilities.extend(
                        [
                            "notification.show",
                            "conversation.notify",
                            "conversation.sync",
                            REMINDER_OPPORTUNITY,
                        ]
                        .map(|name| NodeCapability {
                            name: name.into(),
                            version: 1,
                        }),
                    );
                    #[cfg(all(feature = "native-runtime", target_os = "linux"))]
                    capabilities.extend(Self::reminder_answers(
                        crate::linux_notifications::reminder_actions_supported(),
                    ));
                }
                capabilities
            }
        }
    }
    /// Fedora answers a reminder on the notification only when the shell offers buttons.
    #[allow(dead_code)]
    pub fn reminder_answers(actions: bool) -> Vec<NodeCapability> {
        ["reminder.notify", "reminder.withdraw"]
            .into_iter()
            .filter(|_| actions)
            .map(|name| NodeCapability {
                name: name.into(),
                version: 1,
            })
            .collect()
    }
    pub fn audio(input: bool, output: bool) -> Vec<NodeCapability> {
        [("audio.input", input), ("audio.output", output)]
            .into_iter()
            .filter(|(_, supported)| *supported)
            .map(|(name, _)| NodeCapability {
                name: name.into(),
                version: 1,
            })
            .collect()
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stable_real_audio_support_has_no_future_placeholders() {
        let expected = vec![
            NodeCapability {
                name: "audio.input".into(),
                version: 1,
            },
            NodeCapability {
                name: "audio.output".into(),
                version: 1,
            },
        ];
        assert_eq!(CapabilityRegistry::audio(true, true), expected);
        assert_eq!(
            CapabilityRegistry::audio(true, true),
            CapabilityRegistry::audio(true, true)
        );
        assert_eq!(CapabilityRegistry::audio(false, true), expected[1..]);
        assert!(CapabilityRegistry::audio(false, false).is_empty());
        assert!(!serde_json::to_string(&expected)
            .unwrap()
            .contains("credential"));
    }
    #[test]
    fn fedora_announces_reminder_buttons_only_with_actions() {
        assert!(CapabilityRegistry::reminder_answers(false).is_empty());
        assert_eq!(
            CapabilityRegistry::reminder_answers(true),
            ["reminder.notify", "reminder.withdraw"].map(|name| NodeCapability {
                name: name.into(),
                version: 1
            })
        );
    }
    #[test]
    fn actual_build_provider_matches_supported_runtime() {
        let mut actual: Vec<_> = CapabilityRegistry::current()
            .into_iter()
            .map(|capability| (capability.name, capability.version))
            .collect();
        let mut expected = match crate::platform::current() {
            crate::platform::Platform::Windows | crate::platform::Platform::Android => {
                let mut capabilities = vec![("audio.input", 1), ("audio.output", 1)];
                if cfg!(feature = "native-runtime") {
                    capabilities.extend([
                        ("notification.show", 1),
                        ("conversation.notify", 1),
                        ("reminder.notify", 1),
                        ("reminder.withdraw", 1),
                        (REMINDER_OPPORTUNITY, 1),
                    ]);
                    if crate::platform::current() == crate::platform::Platform::Windows {
                        capabilities.push(("conversation.sync", 1));
                    }
                    if crate::platform::current() == crate::platform::Platform::Android {
                        capabilities.extend([("location.current", 1), ("geofence.monitor", 2), ("answer.status", 1)]);
                    }
                }
                capabilities
            }
            crate::platform::Platform::Unsupported => Vec::new(),
            crate::platform::Platform::Linux => {
                let mut capabilities = vec![("audio.input", 1), ("audio.output", 1)];
                if cfg!(feature = "native-runtime") {
                    capabilities.extend([
                        ("notification.show", 1),
                        ("conversation.notify", 1),
                        ("conversation.sync", 1),
                        (REMINDER_OPPORTUNITY, 1),
                    ]);
                    #[cfg(all(feature = "native-runtime", target_os = "linux"))]
                    if crate::linux_notifications::reminder_actions_supported() {
                        capabilities.extend([("reminder.notify", 1), ("reminder.withdraw", 1)]);
                    }
                }
                capabilities
            }
        }
        .into_iter()
        .map(|(name, version)| (name.to_owned(), version))
        .collect::<Vec<_>>();
        // Compare the complete name/version contract, independent of advertisement order.
        // Keeping vectors also detects duplicate capabilities instead of hiding them in a set.
        actual.sort();
        expected.sort();
        assert_eq!(actual, expected);
    }
}

#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct RequiredCapability {
    pub name: String,
    pub minimum_version: i32,
}
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct TargetRequest {
    pub required_capabilities: Vec<RequiredCapability>,
    pub preferred_node_id: Option<String>,
}
impl TargetRequest {
    pub fn validate(&self) -> Result<(), &'static str> {
        let mut names = std::collections::HashSet::new();
        if self.required_capabilities.is_empty()
            || self.required_capabilities.len() > 32
            || self.required_capabilities.iter().any(|r| {
                !matches!(
                    r.name.as_str(),
                    "audio.input" | "audio.output" | "notification.show"
                ) || r.minimum_version < 1
                    || !names.insert(&r.name)
            })
        {
            return Err("Requisitos de capabilities inválidos.");
        }
        if let Some(id) = &self.preferred_node_id {
            if uuid::Uuid::parse_str(id).map_or(true, |id| id.is_nil()) {
                return Err("Node preferido inválido.");
            }
        }
        Ok(())
    }
}
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TargetNode {
    pub id: String,
    pub name: String,
}
#[derive(Clone, Debug, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct TargetResult {
    pub node: Option<TargetNode>,
    pub code: Option<String>,
    pub online_nodes: u32,
    pub capability_compatible_nodes: u32,
}

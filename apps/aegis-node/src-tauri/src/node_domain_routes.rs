// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

//! Closed domain routes shared by portable tests and native IPC.
use serde_json::{json, Value};
fn id(value: Option<String>) -> Result<String, String> {
    let value = value.ok_or("Identificador necessário.")?;
    let uuid = uuid::Uuid::parse_str(&value).map_err(|_| "Identificador inválido.")?;
    if uuid.is_nil() {
        return Err("Identificador inválido.".into());
    }
    Ok(uuid.to_string())
}
fn revision(payload: &Value) -> Result<u64, String> {
    payload["expectedRevision"]
        .as_u64()
        .filter(|v| *v > 0)
        .ok_or_else(|| "Atualize os dados antes de alterar.".into())
}
fn reminder_list_path(payload: &Value) -> Result<String, String> {
    let fields = payload.as_object().ok_or("Dados de página inválidos.")?;
    if fields
        .keys()
        .any(|key| !matches!(key.as_str(), "offset" | "seriesOffset" | "focusId" | "v"))
    {
        return Err("Dados de página inválidos.".into());
    }
    let mut query = url::form_urlencoded::Serializer::new(String::new());
    for field in ["offset", "seriesOffset"] {
        if let Some(value) = fields.get(field) {
            let offset = value
                .as_u64()
                .filter(|value| *value <= 1_000_000)
                .ok_or("Página inválida.")?;
            query.append_pair(field, &offset.to_string());
        }
    }
    if let Some(value) = fields.get("v") {
        let version = value
            .as_u64()
            .filter(|value| (1..=2).contains(value))
            .ok_or("Página inválida.")?;
        query.append_pair("v", &version.to_string());
    }
    if let Some(value) = fields.get("focusId") {
        let identifier = id(Some(
            value.as_str().ok_or("Identificador inválido.")?.into(),
        ))?;
        query.append_pair("focusId", &identifier);
    }
    let query = query.finish();
    Ok(if query.is_empty() {
        "/reminders".into()
    } else {
        format!("/reminders?{query}")
    })
}

// The offline queue keeps Feito, Vi and the ten-minute snooze, the three buttons of a notification.
pub(crate) fn answer_waits_offline(body: &Value) -> bool {
    match body["action"].as_str() {
        Some("done" | "acknowledge") => true,
        // A chosen moment ("until") or a place is not the ten-minute button: it needs the server now.
        Some("snooze") => body.get("until").is_none() && body.get("place").is_none() && body.get("snoozeMinutes").and_then(Value::as_u64).unwrap_or(10) == 10,
        _ => false,
    }
}

// A shopping operation the backend answered "no" to comes back as a normal answer with refused=true, so the phone drops it from
// its queue. Only a missing connection or a problem with this device's own access is an error: the queue keeps those and waits.
pub(crate) fn shopping_outcome(result: Result<Value, (String, String)>) -> Result<Value, String> {
    match result {
        Err((_, code)) if !matches!(code.as_str(), "" | "network_unavailable" | "node_authentication_required" | "node_disabled" | "node_revoked" | "node_rate_limited") => Ok(json!({"refused": true})),
        other => other.map_err(|(message, _)| message),
    }
}

fn valid_spoken_claim(payload: &Value) -> bool {
    let Some(fields) = payload.as_object() else {
        return false;
    };
    if let Some(reuse) = fields.get("useReportedActivity") {
        return fields.len() == 1 && reuse.as_bool() == Some(true);
    }
    let media_playing = match fields.get("mediaPlaying") {
        None => false,
        Some(value) => match value.as_bool() {
            Some(playing) => playing,
            None => return false,
        },
    };
    let maximum = if media_playing { 86_400_000 } else { 45_000 };
    fields.keys().all(|key| matches!(key.as_str(), "idleMilliseconds" | "privateAudio" | "mediaPlaying"))
        && payload["idleMilliseconds"].as_u64().is_some_and(|idle| idle <= maximum)
        && payload["privateAudio"].is_boolean()
}

pub(crate) fn route(
    domain: &str,
    operation: &str,
    identifier: Option<String>,
    payload: &mut Value,
) -> Result<(reqwest::Method, String), String> {
    use reqwest::Method;
    match (domain, operation) {
        ("reminders", "list") => return Ok((Method::GET, reminder_list_path(payload)?)),
        ("reminders", "create") => return Ok((Method::POST, "/reminders".into())),
        // The shopping list is edited by item text, with no reminder id.
        ("reminders", "shopping") if identifier.is_none() => return Ok((Method::POST, "/reminders/shopping".into())),
        ("reminders", "spokenOpportunity")
            if identifier.is_none()
                && payload.as_object().is_some_and(|fields| fields.is_empty()) =>
        {
            return Ok((Method::GET, "/reminders/spoken-opportunity".into()));
        }
        ("reminders", "spokenStatus")
            if identifier.is_none()
                && payload.as_object().is_some_and(|fields| fields.is_empty()) =>
        {
            return Ok((Method::GET, "/reminders/spoken-status".into()));
        }
        ("reminders", "claimSpoken")
            if identifier.is_none() && valid_spoken_claim(payload) =>
        {
            return Ok((Method::POST, "/reminders/spoken-claim".into()));
        }
        ("reminders", "update") => {
            return Ok((Method::PATCH, format!("/reminders/{}", id(identifier)?)))
        }
        ("reminders", "cancel") => {
            return Ok((
                Method::DELETE,
                format!(
                    "/reminders/{}?expectedRevision={}",
                    id(identifier)?,
                    revision(payload)?
                ),
            ))
        }
        ("reminders", "action") => {
            if payload.get("actionId").is_none() {
                payload["actionId"] = json!(uuid::Uuid::new_v4());
            }
            return Ok((
                Method::POST,
                format!("/reminders/{}/actions", id(identifier)?),
            ));
        }
        ("reminders", "seriesCreate") => return Ok((Method::POST, "/reminder-series".into())),
        ("reminders", "seriesUpdate") => {
            return Ok((
                Method::PATCH,
                format!("/reminder-series/{}", id(identifier)?),
            ))
        }
        ("reminders", "seriesCancel") => {
            return Ok((
                Method::DELETE,
                format!(
                    "/reminder-series/{}?expectedRevision={}",
                    id(identifier)?,
                    revision(payload)?
                ),
            ))
        }
        ("reminders", "seriesPause" | "seriesResume" | "seriesSkip") => {
            let action = match operation {
                "seriesPause" => "pause",
                "seriesResume" => "resume",
                _ => "skip",
            };
            return Ok((
                Method::POST,
                format!("/reminder-series/{}/{action}", id(identifier)?),
            ));
        }
        ("trips", "list") => return Ok((Method::GET, "/trips".into())),
        ("trips", "remove") => return Ok((Method::DELETE, format!("/trips/{}", id(identifier)?))),
        ("places", "list") => return Ok((Method::GET, "/places".into())),
        ("places", "create") => return Ok((Method::POST, "/places".into())),
        ("places", "update") => return Ok((Method::PUT, format!("/places/{}", id(identifier)?))),
        ("places", "remove") => {
            return Ok((
                Method::DELETE,
                format!(
                    "/places/{}?expectedRevision={}",
                    id(identifier)?,
                    revision(payload)?
                ),
            ))
        }
        ("places", "config") => return Ok((Method::GET, "/places/config".into())),
        ("places", "search") => {
            if payload
                .as_object()
                .is_none_or(|fields| fields.keys().any(|key| key != "query"))
            {
                return Err("Dados de busca inválidos.".into());
            }
            payload["query"]
                .as_str()
                .filter(|value| {
                    !value.trim().is_empty()
                        && value.encode_utf16().count() <= 200
                        && !value.chars().any(char::is_control)
                })
                .ok_or("Informe um endereço válido.")?;
            // Native authentication is unchanged; personal addresses belong in
            // the JSON body, rather than proxy access logs of request URLs.
            return Ok((Method::POST, "/places/search".into()));
        }
        ("location", "settings") => return Ok((Method::GET, "/location/settings".into())),
        ("location", "configureNode" | "selectSource") => {
            return Ok((Method::PUT, "/location/settings".into()))
        }
        ("location", "current") => return Ok((Method::POST, "/location/current".into())),
        ("geofences", "sync") => return Ok((Method::POST, "/geofences/sync-request".into())),
        ("geofences", "list") => return Ok((Method::GET, "/geofences".into())),
        ("geofences", "create") => return Ok((Method::POST, "/geofences".into())),
        ("geofences", "update") => {
            return Ok((Method::PUT, format!("/geofences/{}", id(identifier)?)))
        }
        ("geofences", "pause" | "resume" | "cancel") => {
            payload["action"] = json!(operation);
            return Ok((
                Method::POST,
                format!("/geofences/{}/actions", id(identifier)?),
            ));
        }
        _ => return Err("Operação não disponível.".into()),
    }
}
#[cfg(test)]
mod tests {
    use reqwest::Method;
    use super::*;
    #[test]
    fn spoken_reminder_claim_uses_only_the_fixed_node_route() {
        assert_eq!(
            route("reminders", "spokenOpportunity", None, &mut json!({})).unwrap(),
            (Method::GET, "/reminders/spoken-opportunity".into())
        );
        assert_eq!(
            route("reminders", "spokenStatus", None, &mut json!({})).unwrap(),
            (Method::GET, "/reminders/spoken-status".into())
        );
        assert_eq!(
            route("reminders", "claimSpoken", None, &mut json!({"idleMilliseconds":500,"privateAudio":true})).unwrap(),
            (Method::POST, "/reminders/spoken-claim".into())
        );
        for mut payload in [
            json!({"idleMilliseconds": 1_800_000, "privateAudio": true, "mediaPlaying": true}),
            json!({"useReportedActivity": true}),
        ] {
            assert!(route("reminders", "claimSpoken", None, &mut payload).is_ok());
        }
        for mut payload in [
            json!({}),
            json!({"idleMilliseconds":-1,"privateAudio":true}),
            json!({"idleMilliseconds":100_000,"privateAudio":true}),
            json!({"idleMilliseconds":null,"privateAudio":true}),
            json!({"idleMilliseconds":1,"privateAudio":"true"}),
            json!({"idleMilliseconds":1,"privateAudio":true,"nodeId":"other"}),
            json!({"idleMilliseconds":1_800_000,"privateAudio":true,"mediaPlaying":false}),
            json!({"idleMilliseconds":1,"privateAudio":true,"mediaPlaying":"true"}),
            json!({"useReportedActivity":false}),
            json!({"useReportedActivity":true,"mediaPlaying":true}),
        ] {
            assert!(route("reminders", "claimSpoken", None, &mut payload).is_err());
        }
        assert!(route(
            "reminders",
            "claimSpoken",
            Some(uuid::Uuid::new_v4().to_string()),
            &mut json!({"idleMilliseconds":1,"privateAudio":true})
        )
        .is_err());
    }
    #[test]
    fn reminder_pages_preserve_the_legacy_route_and_encode_only_bounded_parameters() {
        assert_eq!(
            route("reminders", "list", None, &mut json!({})).unwrap(),
            (reqwest::Method::GET, "/reminders".into())
        );
        let identifier = uuid::Uuid::new_v4().to_string();
        let (_, path) = route(
            "reminders",
            "list",
            None,
            &mut json!({"offset":200,"seriesOffset":100,"focusId":identifier}),
        )
        .unwrap();
        assert_eq!(
            path,
            format!("/reminders?offset=200&seriesOffset=100&focusId={identifier}")
        );
        assert!(route("reminders", "list", None, &mut json!({"offset":1_000_000})).is_ok());
        // The task view asks for every row with v=2; anything else is refused.
        assert_eq!(
            route("reminders", "list", None, &mut json!({"v":2})).unwrap(),
            (reqwest::Method::GET, "/reminders?v=2".into())
        );
        for version in [json!(0), json!(3), json!("2"), json!(null)] {
            assert!(route("reminders", "list", None, &mut json!({ "v": version })).is_err());
        }
    }
    #[test]
    fn only_the_three_notification_answers_wait_offline() {
        for waits in [
            json!({"action":"done"}),
            json!({"action":"acknowledge"}),
            json!({"action":"snooze"}),
            json!({"action":"snooze","snoozeMinutes":10}),
        ] {
            assert!(answer_waits_offline(&waits), "{waits}");
        }
        for refused in [
            json!({"action":"reopen"}),
            json!({"action":"tick","items":[1]}),
            json!({"action":"untick","items":[1]}),
            json!({"action":"snooze","snoozeMinutes":30}),
            json!({"action":"snooze","until":"2027-01-02T20:00:00-03:00"}),
            json!({"action":"snooze","snoozeMinutes":10,"until":"2027-01-02T20:00:00-03:00"}),
            json!({"action":"snooze","place":"Casa"}),
            json!({"action":"wait"}),
            json!({}),
        ] {
            assert!(!answer_waits_offline(&refused), "{refused}");
        }
    }
    #[test]
    fn reminder_pages_reject_arbitrary_queries_and_invalid_offsets_or_focus_ids() {
        for payload in [
            json!({"offset":-1}),
            json!({"offset":1_000_001}),
            json!({"offset":1.5}),
            json!({"offset":"200&nodeId=other"}),
            json!({"seriesOffset":null}),
            json!({"url":"https://evil.invalid"}),
            json!({"focusId":"../admin"}),
            json!({"focusId":uuid::Uuid::nil()}),
            json!([]),
        ] {
            assert!(route("reminders", "list", None, &mut payload.clone()).is_err());
        }
    }
    #[test]
    fn trips_only_list_and_remove_one_item_by_uuid() {
        assert_eq!(route("trips", "list", None, &mut json!({})).unwrap(), (reqwest::Method::GET, "/trips".into()));
        let item = uuid::Uuid::new_v4().to_string();
        assert_eq!(route("trips", "remove", Some(item.clone()), &mut json!({})).unwrap(), (reqwest::Method::DELETE, format!("/trips/{item}")));
        assert!(route("trips", "remove", None, &mut json!({})).is_err());
        assert!(route("trips", "remove", Some("../nodes".into()), &mut json!({})).is_err());
        assert!(route("trips", "remove", Some(uuid::Uuid::nil().to_string()), &mut json!({})).is_err());
        for operation in ["create", "update", "settings", "/trips"] {
            assert!(route("trips", operation, None, &mut json!({})).is_err());
        }
    }
    #[test]
    fn rejects_arbitrary_routes_and_identifiers() {
        for operation in ["/api/admin", "https://evil.invalid", "deleteAll"] {
            assert!(route("places", operation, None, &mut json!({})).is_err());
        }
        assert!(route("places", "update", Some("../nodes".into()), &mut json!({})).is_err());
        assert!(route(
            "places",
            "remove",
            Some(uuid::Uuid::new_v4().to_string()),
            &mut json!({})
        )
        .is_err());
    }
    #[test]
    fn search_keeps_the_exact_address_in_the_body_and_out_of_the_url() {
        let mut payload = json!({"query":"São Paulo & x=y / número 12"});
        let original = payload.clone();
        let (method, path) = route("places", "search", None, &mut payload).unwrap();
        assert_eq!(method, Method::POST);
        assert_eq!(path, "/places/search");
        assert_eq!(payload, original);
        assert!(!path.contains('?'));
    }
    #[test]
    fn search_has_a_closed_bounded_body_including_unicode() {
        for mut payload in [
            json!({}),
            json!({"query":"  "}),
            json!({"query":"private\naddress"}),
            json!({"query":"a".repeat(201)}),
            json!({"query":"😀".repeat(101)}),
            json!({"query":"Rua sintética", "url":"https://evil.invalid"}),
            json!([]),
        ] {
            assert!(route("places", "search", None, &mut payload).is_err());
        }
        for query in ["界".repeat(200), "😀".repeat(100)] {
            assert!(route("places", "search", None, &mut json!({"query":query})).is_ok());
        }
    }
    #[test]
    fn the_shopping_list_has_one_route_without_an_id() {
        let mut payload = json!({"action":"tick","items":["leite"]});
        assert_eq!(route("reminders", "shopping", None, &mut payload).unwrap(), (reqwest::Method::POST, "/reminders/shopping".to_string()));
        assert!(route("reminders", "shopping", Some(uuid::Uuid::new_v4().to_string()), &mut payload).is_err());
    }

    #[test]
    fn a_refused_shopping_operation_is_told_apart_from_no_connection_by_code() {
        let err = |code: &str| Err(("texto qualquer".to_string(), code.to_string()));
        assert_eq!(shopping_outcome(err("invalid_shopping")).unwrap(), json!({"refused": true}));
        assert_eq!(shopping_outcome(err("node_request_failed")).unwrap(), json!({"refused": true}));
        for keeps in ["network_unavailable", "node_disabled", "node_revoked", "node_authentication_required", ""] {
            assert_eq!(shopping_outcome(err(keeps)).unwrap_err(), "texto qualquer", "{keeps}");
        }
        assert_eq!(shopping_outcome(Ok(json!({"say":"ok"}))).unwrap(), json!({"say":"ok"}));
    }

    #[test]
    fn binds_revisions_to_the_known_action_route() {
        let (_, path) = route(
            "reminders",
            "seriesCancel",
            Some(uuid::Uuid::new_v4().to_string()),
            &mut json!({"expectedRevision":3}),
        )
        .unwrap();
        assert!(path.ends_with("?expectedRevision=3"));
    }
}

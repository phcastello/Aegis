# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

import importlib.util
import hashlib
import io
import json
from pathlib import Path
import tempfile
import subprocess
import sys
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location("publish_dev", Path(__file__).with_name("publish_dev.py"))
dev = importlib.util.module_from_spec(spec)
spec.loader.exec_module(dev)


class FixtureHost:
    """In-memory deployment: no Docker, credentials or personal databases."""
    def __init__(self, failure=None):
        self.failure, self.events = failure, []
        self.writers_stopped = self.backup_valid = self.checkpointed = False
        self.api = self.feed = "old"
        self.legacy = b"legacy-stable-feed"
        self.distributions = {"old": b"immutable-signed-bytes"}
        self.selected = "a" * 40

    def step(self, event):
        self.events.append(event)
        if event == self.failure:
            raise dev.Blocked(event)

    def record(self, journal, **values):
        journal.update(values)

    def pin(self, sha):
        self.step("pin")
        dev.require(sha == self.selected, "Selected commit changed")

    def preflight(self, plan):
        self.step("preflight")
        dev.require(plan.get("safe", True), "Migration uncertain")

    def prepare(self, plan):
        for component in ("backend", "pwa"):
            if component in plan["components"]:
                self.step("build-" + component)

    def backup_and_rehearse(self, plan):
        self.writers_stopped = True
        self.step("backup")
        self.step("restore")
        self.backup_valid = True

    def unchanged(self, plan):
        self.step("unchanged")

    def deploy(self, plan):
        if plan["pending"]:
            dev.require(self.backup_valid, "No restored backup")
            self.step("migrate")
        self.api = "candidate"
        self.step("deploy")
        self.writers_stopped = False

    def validate(self, plan):
        self.step("health")

    def checkpoint(self, plan):
        self.checkpointed = True
        self.step("checkpoint")

    def native(self, plan):
        dev.require(self.checkpointed, "API not validated")
        self.step("dispatch-native")
        return {"status": "requested", "sha": plan["sha"], "url": "https://github.com/fixture/run"}

    def recover(self, plan):
        self.step("recover-images")
        self.api = "old"
        self.writers_stopped = False

    def cleanup(self):
        self.step("cleanup-disposable")


def plan(components=("backend",), pending=(), **extra):
    return dict(sha="a" * 40, components=list(components), pending=list(pending), **extra)


class PublicationTests(unittest.TestCase):
    def test_backend_only_never_builds_native_or_consumes_version(self):
        host = FixtureHost()
        self.assertTrue(dev.publish(host, plan(), {})["success"])
        self.assertEqual(host.feed, "old")
        self.assertNotIn("dispatch-native", host.events)
        self.assertNotIn("build-native", host.events)

    def test_component_dependency_selection(self):
        cases = [(["backend/src/Aegis.Api/A.cs"], {"backend"}),
                 (["frontend/aegis-pwa/index.html", "frontend/aegis-pwa/src/sw.ts"], {"pwa"}),
                 ([".env.example"], {"backend", "pwa"}),
                 (["global.json"], {"backend"}),
                 (["docs/a.md", "AGENTS.md", "README.md"], set()),
                 (["apps/aegis-node/README.md", "backend/README.md", "frontend/aegis-pwa/README.md", "packages/aegis-client/README.md"], set()),
                 (["backend/src/Aegis.Infrastructure/Prompts/agent.md"], {"backend"}),
                 (["apps/aegis-node/src-tauri/src/lib.rs"], {"native"}),
                 (["packages/aegis-client/src/App.vue"], {"native"}),
                 (["backend/a.cs", "apps/aegis-node/src/App.vue"], {"backend", "native"}),
                 (["LICENSE"], {"native"}),
                 (["AUTHORS.md", "NOTICE.md", "THIRD-PARTY-NOTICES.md"], {"native"})]
        for paths, expected in cases:
            with self.subTest(paths=paths):
                self.assertEqual(dev.scope(paths), expected)

    def test_unknown_environment_files_remain_fail_closed(self):
        for path in (".env", ".env.production", ".env.example.bak", ".env.example/runtime.conf"):
            with self.subTest(path=path), self.assertRaisesRegex(dev.Blocked, "Unclassified"):
                dev.scope([path])

    def test_unknown_dependency_blocks(self):
        with self.assertRaisesRegex(dev.Blocked, "Unclassified"):
            dev.scope(["new-runtime/runtime.conf"])

    def test_private_file_storage_additions_only(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        added = [f"      - {k}:{v}\n" for k, v in dev.FILE_VOLUMES.items()]
        added += [f"    tmpfs:\n      - {dev.SCRIPT_TMPFS}\n", *(f"  {k}:\n" for k in dev.FILE_VOLUMES)]
        before = after
        for line in added:
            before = before.replace(line, "")
        self.assertTrue(dev.adds_file_volumes(before, after))
        self.assertFalse(dev.adds_file_volumes(before, after.replace("size=1073741824", "size=9999999999")))
        self.assertFalse(dev.adds_file_volumes(before, after + "  other:\n"))
        config = {"services": {"aegis-api": {"volumes": [{"type": "volume", "source": "keys", "target": "/keys"}]}}}
        dev.add_file_mounts(config, "aegis")
        with self.assertRaises(dev.Blocked):
            dev.add_file_mounts(config, "aegis")
        old = {"Mounts": [{"Type": "volume", "Name": "aegis_keys", "Destination": "/keys", "RW": True}]}
        new = {"Mounts": old["Mounts"] + [{"Type": "volume", "Name": "aegis_" + k, "Destination": v, "RW": True}
                                           for k, v in dev.FILE_VOLUMES.items()],
               "HostConfig": {"Tmpfs": dict([dev.SCRIPT_TMPFS.split(":", 1)])}}
        dev.validate_mounts(old, new, "aegis", True)
        new["Mounts"].pop(0)
        with self.assertRaises(dev.Blocked):
            dev.validate_mounts(old, new, "aegis", True)

    def test_reconciled_reasoning_default_requires_exact_reviewed_change_and_runtime_low(self):
        before = "services:\n  aegis-api:\n    environment:\n      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-medium}\n"
        after = before.replace("EFFORT:-medium", "EFFORT:-low")
        self.assertTrue(dev.reconciled_reasoning_default(["docker-compose.yml"], before, after,
                                                       {"AEGIS_CHAT_REASONING_EFFORT": "low"}))
        cases = [
            (["docker-compose.yml"], before, after, {"AEGIS_CHAT_REASONING_EFFORT": "medium"}),
            (["docker-compose.yml"], before, after, {}),
            (["docker-compose.private.yml"], before, after, {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
            (["docker-compose.yml", "docker-compose.private.yml"], before, after, {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
            (["docker-compose.yml"], before, after + "\n", {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
            (["docker-compose.yml"], before, after.replace("aegis-api", "other-api"), {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
            (["docker-compose.yml"], before, before, {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
            (["docker-compose.yml"], before + before, after + after, {"AEGIS_CHAT_REASONING_EFFORT": "low"}),
        ]
        for paths, old, new, environment in cases:
            with self.subTest(paths=paths, environment=environment, changed=new):
                self.assertFalse(dev.reconciled_reasoning_default(paths, old, new, environment))

    def test_reviewed_web_search_defaults_preserve_live_configuration(self):
        root = Path(__file__).resolve().parents[1]
        after = (root / "docker-compose.yml").read_text()
        before = "\n".join(line for line in after.split("\n")
                           if not line.startswith(("      AEGIS_WEB_SEARCH_ENABLED:",
                                                   "      AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS:")))
        for live, previous in (("AEGIS_CHAT_MODEL:-gpt-6.1-terra", "AEGIS_CHAT_MODEL:-gpt-6-luna"),
                               ("AEGIS_TITLE_MODEL:-gpt-6-luna", "AEGIS_TITLE_MODEL:-gpt-5-nano"),
                               ("AEGIS_TITLE_REASONING_EFFORT:-none", "AEGIS_TITLE_REASONING_EFFORT:-minimal")):
            before = before.replace(live, previous)
        settings = json.loads((root / "backend/src/Aegis.Api/appsettings.json").read_text())
        env = {"AEGIS_CHAT_MODEL": "gpt-6.1-terra", "AEGIS_CHAT_REASONING_EFFORT": "low",
               "AEGIS_TITLE_MODEL": "gpt-6-luna", "AEGIS_TITLE_REASONING_EFFORT": "none"}
        paths = ["docker-compose.yml"]
        self.assertTrue(dev.reconciled_web_search_defaults(paths, before, after, env, settings))
        self.assertFalse(dev.reconciled_web_search_defaults(paths, before, after + "\n", env, settings))
        self.assertFalse(dev.reconciled_web_search_defaults(paths, before, after, {**env, "AEGIS_WEB_SEARCH_MAX_CALLS": "10"}, settings))
        self.assertFalse(dev.reconciled_web_search_defaults(paths, before, after, {**env, "AEGIS_TITLE_MODEL": "gpt-5-nano"}, settings))
        self.assertFalse(dev.reconciled_web_search_defaults(paths, before, after, env, {}))

    def test_preflight_records_only_proved_reasoning_reconciliation(self):
        before = "services:\n  aegis-api:\n    environment:\n      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-medium}\n"
        after = before.replace("EFFORT:-medium", "EFFORT:-low")
        for runtime, expected in (("low", True), ("medium", False)):
            with self.subTest(runtime=runtime), tempfile.TemporaryDirectory() as directory:
                host = object.__new__(dev.PrivateHost)
                host.source = host.op = Path(directory)
                host.api_env = {"AEGIS_CHAT_REASONING_EFFORT": runtime}
                host.api = host.pwa = host.pg = {"State": {"Running": True}}
                host.others = []
                host.git = lambda *args: "docker-compose.yml" if args[0] == "diff" else ""
                host.run = lambda args, **kwargs: before if args[2].startswith("old:") else after
                host.gh = lambda path: {"status": "identical"} if path.startswith("compare/") else {"check_runs": []}
                host.validate = lambda *args, **kwargs: None
                candidate = plan(previous={"backend": {"sha": "old"}}, branch="feature")
                if expected:
                    host.preflight(candidate)
                    evidence = json.loads((host.op / "compose-reconciliation.json").read_text())
                    self.assertEqual(evidence["runtimeReasoningEffort"], "low")
                    self.assertEqual(evidence["sourceCommit"], candidate["sha"])
                else:
                    with self.assertRaisesRegex(dev.Blocked, "Compose changes"):
                        host.preflight(candidate)
                    self.assertFalse((host.op / "compose-reconciliation.json").exists())

    def test_reviewed_ai_provider_routing_requires_exact_change_and_openai_still_active(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        added = [line for line in after.split("\n") if line.startswith((
            "      AEGIS_AI_PROVIDER:", "      AEGIS_AI_FALLBACK_PROVIDER:", "      ANTHROPIC_API_KEY:",
            "      AEGIS_ANTHROPIC_CHAT_MODEL:", "      AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT:",
            "      AEGIS_ANTHROPIC_UTILITY_MODEL:"))]
        self.assertEqual(len(added), 6)
        before = "\n".join(line for line in after.split("\n") if line not in added).replace(
            "      OPENAI_API_KEY: ${OPENAI_API_KEY:-}\n", "      OPENAI_API_KEY: ${OPENAI_API_KEY}\n")
        paths, env = ["docker-compose.yml"], {"OPENAI_API_KEY": "key", "AEGIS_CHAT_REASONING_EFFORT": "low"}
        self.assertTrue(dev.reconciled_ai_provider_routing(paths, before, after, env))
        cases = [
            (paths, before, after, {}),
            (paths, before, after, {**env, "OPENAI_API_KEY": ""}),
            (paths, before, after, {**env, "AEGIS_AI_PROVIDER": "anthropic"}),
            (paths, before, after, {**env, "ANTHROPIC_API_KEY": "key"}),
            (paths, before, after, {**env, "AEGIS_ANTHROPIC_CHAT_MODEL": "claude-sonnet-5-5"}),
            (["docker-compose.private.yml"], before, after, env),
            (paths + ["docker-compose.private.yml"], before, after, env),
            (paths, before, after + "\n", env),
            (paths, before, after.replace("AEGIS_AI_PROVIDER:-openai", "AEGIS_AI_PROVIDER:-anthropic"), env),
            (paths, before, before, env),
        ]
        for changed, old, new, environment in cases:
            with self.subTest(paths=changed, environment=sorted(environment), same=new == after):
                self.assertFalse(dev.reconciled_ai_provider_routing(changed, old, new, environment))

    def test_preflight_records_ai_provider_reconciliation_only_while_openai_is_active(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        before = "\n".join(line for line in after.split("\n") if not line.startswith((
            "      AEGIS_AI_PROVIDER:", "      AEGIS_AI_FALLBACK_PROVIDER:", "      ANTHROPIC_API_KEY:",
            "      AEGIS_ANTHROPIC_"))).replace("OPENAI_API_KEY: ${OPENAI_API_KEY:-}", "OPENAI_API_KEY: ${OPENAI_API_KEY}")
        running = {"AEGIS_CHAT_REASONING_EFFORT": "low", "OPENAI_API_KEY": "key"}
        for runtime, expected in ((running, True), ({**running, "AEGIS_AI_PROVIDER": "anthropic"}, False)):
            with self.subTest(expected=expected), tempfile.TemporaryDirectory() as directory:
                host = object.__new__(dev.PrivateHost)
                host.source = host.op = Path(directory)
                host.api_env = runtime
                host.api = host.pwa = host.pg = {"State": {"Running": True}}
                host.others = []
                host.git = lambda *args: "docker-compose.yml" if args[0] == "diff" else ""
                host.run = lambda args, **kwargs: before if args[2].startswith("old:") else after
                host.gh = lambda path: {"status": "identical"} if path.startswith("compare/") else {"check_runs": []}
                host.validate = lambda *args, **kwargs: None
                candidate = plan(previous={"backend": {"sha": "old"}}, branch="feature")
                if expected:
                    host.preflight(candidate)
                    evidence = json.loads((host.op / "compose-reconciliation.json").read_text())
                    self.assertEqual(evidence["reviewedChange"], "ai-provider-routing-with-openai-still-active")
                else:
                    with self.assertRaisesRegex(dev.Blocked, "Compose changes"):
                        host.preflight(candidate)
                    self.assertFalse((host.op / "compose-reconciliation.json").exists())

    def test_reviewed_voice_switches_require_exact_change_and_unset_runtime(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        added = [line for line in after.split("\n") if line.startswith((
            "      AEGIS_VOICE_DIRECT_REPLY:", "      AEGIS_VOICE_PREWARM:"))]
        self.assertEqual(len(added), 2)
        before = "\n".join(line for line in after.split("\n") if line not in added)
        paths, env = ["docker-compose.yml"], {"AEGIS_CHAT_REASONING_EFFORT": "low"}
        self.assertTrue(dev.reconciled_voice_switches(paths, before, after, env))
        cases = [
            (paths, before, after, {**env, "AEGIS_VOICE_DIRECT_REPLY": "false"}),
            (paths, before, after, {**env, "AEGIS_VOICE_PREWARM": "true"}),
            (["docker-compose.private.yml"], before, after, env),
            (paths + ["docker-compose.private.yml"], before, after, env),
            (paths, before, after + "\n", env),
            (paths, before, after.replace("AEGIS_VOICE_PREWARM:-true", "AEGIS_VOICE_PREWARM:-false"), env),
            (paths, before, before, env),
        ]
        for changed, old, new, environment in cases:
            with self.subTest(paths=changed, environment=sorted(environment), same=new == after):
                self.assertFalse(dev.reconciled_voice_switches(changed, old, new, environment))

    def test_reviewed_tts_placeholder_requires_exact_change_and_own_address(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        self.assertEqual(after.count(dev.TTS_PLACEHOLDER), 1)
        before = after.replace(dev.TTS_PLACEHOLDER, "http://voice.test:8001")
        paths, env = ["docker-compose.yml"], {"AEGIS_TTS_BASE_URL": "http://voice.test:8001"}
        self.assertTrue(dev.reconciled_tts_placeholder(paths, before, after, env))
        cases = [
            (paths, before, after, {}),
            (paths, before, after, {"AEGIS_TTS_BASE_URL": dev.TTS_PLACEHOLDER}),
            (["docker-compose.private.yml"], before, after, env),
            (paths + ["docker-compose.private.yml"], before, after, env),
            (paths, before, after + "\n", env),
            (paths, before, before.replace("voice.test", "other.test"), env),
            (paths, after, after, env),
        ]
        for changed, old, new, environment in cases:
            with self.subTest(paths=changed, environment=environment, same=new == after):
                self.assertFalse(dev.reconciled_tts_placeholder(changed, old, new, environment))

    def test_reviewed_github_token_passthrough_requires_exact_change_and_unset_runtime(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        line = "      AEGIS_GITHUB_TOKEN: ${AEGIS_GITHUB_TOKEN:-}\n"
        self.assertEqual(after.count(line), 1)
        before = after.replace(line, "", 1)
        paths, env = ["docker-compose.yml"], {"AEGIS_CHAT_REASONING_EFFORT": "low"}
        self.assertTrue(dev.reconciled_github_token(paths, before, after, env))
        cases = [
            (paths, before, after, {**env, "AEGIS_GITHUB_TOKEN": "already-set"}),
            (["docker-compose.private.yml"], before, after, env),
            (paths, before, after + "\n", env),
            (paths, before, after.replace("${AEGIS_GITHUB_TOKEN:-}", "${AEGIS_GITHUB_TOKEN}"), env),
            (paths, before, before, env),
        ]
        for changed, old, new, environment in cases:
            with self.subTest(paths=changed, environment=sorted(environment), same=new == after):
                self.assertFalse(dev.reconciled_github_token(changed, old, new, environment))

    def test_preflight_records_voice_switches_only_while_the_installation_sets_none(self):
        after = (Path(__file__).resolve().parents[1] / "docker-compose.yml").read_text()
        before = "\n".join(line for line in after.split("\n") if not line.startswith("      AEGIS_VOICE_"))
        running = {"AEGIS_CHAT_REASONING_EFFORT": "low"}
        for runtime, expected in ((running, True), ({**running, "AEGIS_VOICE_DIRECT_REPLY": "false"}, False)):
            with self.subTest(expected=expected), tempfile.TemporaryDirectory() as directory:
                host = object.__new__(dev.PrivateHost)
                host.source = host.op = Path(directory)
                host.api_env = runtime
                host.api = host.pwa = host.pg = {"State": {"Running": True}}
                host.others = []
                host.git = lambda *args: "docker-compose.yml" if args[0] == "diff" else ""
                host.run = lambda args, **kwargs: before if args[2].startswith("old:") else after
                host.gh = lambda path: {"status": "identical"} if path.startswith("compare/") else {"check_runs": []}
                host.validate = lambda *args, **kwargs: None
                candidate = plan(previous={"backend": {"sha": "old"}}, branch="feature")
                if expected:
                    host.preflight(candidate)
                    evidence = json.loads((host.op / "compose-reconciliation.json").read_text())
                    self.assertEqual(evidence["reviewedChange"], "voice-switches-on-by-default-and-unset")
                else:
                    with self.assertRaisesRegex(dev.Blocked, "Compose changes"):
                        host.preflight(candidate)
                    self.assertFalse((host.op / "compose-reconciliation.json").exists())

    def test_reviewed_max_output_tokens_update_is_applied_only_from_the_old_value(self):
        def config(value):
            return {"services": {"aegis-api": {"environment": {"AEGIS_MAX_OUTPUT_TOKENS": value, "AEGIS_CHAT_MODEL": "m",
                                                                  "AEGIS_MEMORY_CLAIMS_ENABLED": "true"}}}}
        original = config("7000")
        updated, applied = dev.apply_reviewed_env_updates(original)
        self.assertEqual(applied, [{"key": "AEGIS_MAX_OUTPUT_TOKENS", "old": "7000", "new": "15000"}])
        self.assertEqual(updated, config("15000"))
        self.assertEqual(original, config("7000"))
        self.assertEqual(dev.apply_reviewed_env_updates(config("15000")), (config("15000"), []))
        self.assertEqual(dev.apply_reviewed_env_updates(config("4000")), (config("4000"), []))
        missing = {"services": {"aegis-api": {"environment": {"AEGIS_CHAT_MODEL": "m", "AEGIS_MEMORY_CLAIMS_ENABLED": "true"}}}}
        self.assertEqual(dev.apply_reviewed_env_updates(missing), (missing, []))

    def test_reworked_memory_is_turned_on_only_when_the_server_has_no_choice(self):
        def config(**env):
            return {"services": {"aegis-api": {"environment": env}}}
        updated, applied = dev.apply_reviewed_env_updates(config())
        self.assertEqual(updated, config(AEGIS_MEMORY_CLAIMS_ENABLED="true"))
        self.assertEqual(applied, [{"key": "AEGIS_MEMORY_CLAIMS_ENABLED", "old": None, "new": "true"}])
        off = config(AEGIS_MEMORY_CLAIMS_ENABLED="false")
        self.assertEqual(dev.apply_reviewed_env_updates(off), (off, []))

    def test_reviewed_chat_model_update_moves_only_the_old_sonnet_default_to_opus_high(self):
        def config(model, effort):
            return {"services": {"aegis-api": {"environment": {
                "AEGIS_ANTHROPIC_CHAT_MODEL": model, "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT": effort,
                "AEGIS_MEMORY_CLAIMS_ENABLED": "true"}}}}
        updated, applied = dev.apply_reviewed_env_updates(config("claude-sonnet-5-5", "low"))
        self.assertEqual(updated, config("claude-opus-5-6", "high"))
        self.assertEqual(applied, [
            {"key": "AEGIS_ANTHROPIC_CHAT_MODEL", "old": "claude-sonnet-5-5", "new": "claude-opus-5-6"},
            {"key": "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT", "old": "low", "new": "high"}])
        # A server that already chose another model keeps its value, and its effort is left alone too.
        self.assertEqual(dev.apply_reviewed_env_updates(config("claude-sonnet-5-6", "low")),
                         (config("claude-sonnet-5-6", "low"), []))

    def test_owner_github_token_is_copied_once_and_never_recorded(self):
        def config(**env):
            return {"services": {"aegis-api": {"environment": {"AEGIS_CHAT_MODEL": "m", **env}}}}
        with tempfile.TemporaryDirectory() as temp:
            env_file = Path(temp) / ".env"
            self.assertEqual(dev.apply_owner_github_token(config(), env_file), (config(), []))
            env_file.write_text("AEGIS_GITHUB_TOKEN=\n")
            self.assertEqual(dev.apply_owner_github_token(config(), env_file), (config(), []))
            env_file.write_text("OTHER=x\nAEGIS_GITHUB_TOKEN='fake-token'\n")
            for before in (config(), config(AEGIS_GITHUB_TOKEN="")):
                updated, applied = dev.apply_owner_github_token(before, env_file)
                self.assertEqual(updated, config(AEGIS_GITHUB_TOKEN="fake-token"))
                self.assertNotIn("fake-token", json.dumps(applied))
                self.assertEqual([item["key"] for item in applied], ["AEGIS_GITHUB_TOKEN"])
            running = config(AEGIS_GITHUB_TOKEN="already-running")
            self.assertEqual(dev.apply_owner_github_token(running, env_file), (running, []))

    def test_deploy_applies_the_reviewed_update_to_the_candidate_only_when_backend_is_deployed(self):
        def run(images):
            with tempfile.TemporaryDirectory() as tmp:
                host = object.__new__(dev.PrivateHost)
                host.op, host.project, host.deploy_root = Path(tmp), "p", Path(tmp) / "old-publication"
                host.images = images
                (Path(tmp) / ".env").write_text("AEGIS_GITHUB_TOKEN=fake-token\n")
                host.config = {"services": {"aegis-api": {"environment": {"AEGIS_MAX_OUTPUT_TOKENS": "7000", "K": "v"}},
                                            "aegis-pwa": {}}}
                host.run = lambda args, *a, **k: tmp + "/.git\n" if args[0] == "git" else ""
                host.deploy({"sha": "a" * 40, "pending": []})
                candidate = json.loads((host.op / "deployment.compose.private.json").read_text())
                report = host.op / "env-updates.json"
                return (candidate["services"]["aegis-api"]["environment"], host.config["services"]["aegis-api"]["environment"],
                        json.loads(report.read_text()) if report.exists() else None)
        env, original, report = run({"backend": "img"})
        self.assertEqual(env, {"AEGIS_MAX_OUTPUT_TOKENS": "15000", "K": "v", "AEGIS_GITHUB_TOKEN": "fake-token",
                               "AEGIS_MEMORY_CLAIMS_ENABLED": "true"})
        self.assertEqual(original["AEGIS_MAX_OUTPUT_TOKENS"], "7000")
        self.assertEqual(report, [{"key": "AEGIS_MAX_OUTPUT_TOKENS", "old": "7000", "new": "15000"},
                                  {"key": "AEGIS_MEMORY_CLAIMS_ENABLED", "old": None, "new": "true"},
                                  {"key": "AEGIS_GITHUB_TOKEN", "old": "unset", "new": "set from .env"}])
        env, _, report = run({"pwa": "img"})
        self.assertEqual(env["AEGIS_MAX_OUTPUT_TOKENS"], "7000")
        self.assertIsNone(report)

    def test_docs_only_no_application_mutation(self):
        host = FixtureHost()
        dev.publish(host, plan(components=()), {})
        self.assertEqual(host.api, "old")
        self.assertFalse(any(e.startswith("build-") or e == "deploy" for e in host.events))

    def test_gateway_only_no_native_or_backend_build(self):
        host = FixtureHost()
        dev.publish(host, plan(("pwa",)), {})
        self.assertIn("build-pwa", host.events)
        self.assertNotIn("build-backend", host.events)
        self.assertNotIn("dispatch-native", host.events)

    def gateway_fixture(self, directory, *, legacy=False):
        host = object.__new__(dev.PrivateHost)
        host.source = Path(directory)
        manifest = host.source / "frontend/aegis-pwa/package.json"
        manifest.parent.mkdir(parents=True)
        # The selected source is the new gateway, but initial preflight may see
        # the old PWA image and its original single production worker URL.
        manifest.write_text(json.dumps({"name": "aegis-web-gateway"}))
        marker = b"" if legacy else b'<meta name="aegis-deployment" content="native-gateway">'
        index = b'<!doctype html><html><head>' + marker + b'</head><body>' + b"Aegis " * 30 + b"</body></html>"
        worker = b"// historical worker endpoint\n" * 8
        html_type = {"Content-Type": "text/html", "Cache-Control": "no-store"}
        worker_type = {"Content-Type": "application/javascript", "Cache-Control": "no-cache"}
        responses = {"/": (200, html_type, index),
                     "/?email=connected": (200, html_type, index),
                     "/?email=connect_failed": (200, html_type, index),
                     "/sw.js": (200, worker_type, worker)}
        files = {"index.html": index, "sw.js": worker}
        if not legacy:
            responses["/manifest.webmanifest"] = (410, {}, b"")
            responses["/dev-sw.js"] = (200, worker_type, worker)
            files["dev-sw.js"] = worker
        host.http = responses.__getitem__
        def checksum(args):
            self.assertEqual(args[:4], ["docker", "exec", "aegis-pwa", "sha256sum"])
            filename = Path(args[-1]).name
            return hashlib.sha256(files[filename]).hexdigest() + "  " + args[-1]
        host.run = checksum
        return host, responses

    def test_gateway_health_covers_both_historical_worker_urls_and_oauth_results(self):
        with tempfile.TemporaryDirectory() as directory:
            host, responses = self.gateway_fixture(directory)
            self.assertTrue(host.validate_gateway())
            for route, failure, message in [
                ("/", (200, {"Content-Type": "text/html", "Cache-Control": "public"}, responses["/"][2]), "OAuth result|cache"),
                ("/?email=connect_failed", (200, {"Content-Type": "text/html"}, b"other app"), "OAuth result"),
                ("/manifest.webmanifest", (200, {}, b"legacy manifest"), "manifest was not retired"),
                ("/dev-sw.js", (404, {}, b""), "retirement endpoint"),
                ("/sw.js", (200, {"Content-Type": "application/javascript", "Cache-Control": "public"}, responses["/sw.js"][2]), "cache policy"),
                ("/sw.js", (200, responses["/sw.js"][1], responses["/sw.js"][2] + b"modified"), "different retirement code"),
            ]:
                with self.subTest(route=route, message=message):
                    original = responses[route]
                    responses[route] = failure
                    try:
                        with self.assertRaisesRegex(dev.Blocked, message):
                            host.validate_gateway()
                    finally:
                        responses[route] = original

            # Both URLs could return the same stale bytes from a proxy. The
            # independent hash check must still reject the deployed mismatch.
            for path in ("/sw.js", "/dev-sw.js"):
                responses[path] = (200, responses[path][1], responses[path][2] + b"modified")
            with self.assertRaisesRegex(dev.Blocked, "bytes differ"):
                host.validate_gateway()

    def test_legacy_preflight_remains_compatible_but_post_deploy_requires_gateway(self):
        with tempfile.TemporaryDirectory() as directory:
            host, _ = self.gateway_fixture(directory, legacy=True)
            self.assertFalse(host.validate_gateway(initial=True))
            with self.assertRaisesRegex(dev.Blocked, "Expected the retired-PWA"):
                host.validate_gateway()

    def test_native_only_returns_after_dispatch_without_claiming_feed_publication(self):
        host = FixtureHost()
        result = dev.publish(host, plan(("native",)), {})
        self.assertNotIn("deploy", host.events)
        self.assertNotIn("build-native", host.events)
        self.assertEqual(host.feed, "old")
        self.assertEqual(result["phase"], "native-requested")
        self.assertEqual(result["native"]["status"], "requested")
        self.assertLess(host.events.index("health"), host.events.index("dispatch-native"))
        self.assertEqual(host.events.count("health"), 1)

    def test_backend_health_and_checkpoint_precede_native_dispatch(self):
        host = FixtureHost()
        dev.publish(host, plan(("backend", "native")), {})
        self.assertLess(host.events.index("deploy"), host.events.index("health"))
        self.assertLess(host.events.index("checkpoint"), host.events.index("dispatch-native"))

    def test_no_pending_migration_never_backs_up_rehearses_or_runs_migrator(self):
        host = FixtureHost()
        dev.publish(host, plan(), {})
        self.assertFalse({"backup", "restore", "migrate"} & set(host.events))

    def test_preparation_builds_changed_image_without_repeating_suites_or_database_tests(self):
        for component in ("backend", "pwa"):
            with self.subTest(component=component), tempfile.TemporaryDirectory() as directory:
                host = object.__new__(dev.PrivateHost)
                host.source = host.op = Path(directory)
                host.api = host.pwa = {"Image": "old-image"}
                host.images = {}
                commands = []
                host.run = lambda args, **kw: commands.append(list(map(str, args))) or ""
                host.inspect = lambda name: {"Id": "new-image"}
                host.prepare(plan((component,)))
                self.assertTrue(host.recovery_proved)
                self.assertEqual(host.images, {component: "new-image"})
                self.assertEqual(sum(c[:2] == ["docker", "build"] for c in commands), 1)
                self.assertFalse(any("test" in c or "createdb" in c or "pg_dump" in c for c in commands))

    def native_fixture(self, directory, *, listing_failure=False, incompatible=False, fedora_tags=()):
        import base64
        host = dev.PrivateHost(Path(directory), Path(directory))
        package = host.source / "apps/aegis-node/package.json"
        package.parent.mkdir(parents=True)
        package.write_text(json.dumps({"version": "0.7.2"}))
        dev.save(host.state / "current.json", {"sourceCommit": "a" * 40,
                 "backend": {"sha": "b" * 40}, "pwa": {"sha": "c" * 40},
                 "health": {"clientApiV1": True}, "compatibility": {"api": 2 if incompatible else 1, "nodeData": 1}})
        calls = []
        listings = 0
        def github(path, method="GET", body=None):
            nonlocal listings
            calls.append((path, method, body))
            if path.startswith("contents/ledger.json"):
                return {"content": base64.b64encode(json.dumps({"reservations": [
                    {"version": "0.7.2-unstable.2"}, {"version": "0.7.2-unstable.3"}]}).encode()).decode()}
            if path == "git/matching-refs/tags/node-fedora-v":
                return [{"ref": "refs/tags/node-fedora-v" + version} for version in fedora_tags]
            if "/runs?" in path:
                listings += 1
                if listings == 2 and listing_failure:
                    raise dev.Blocked("temporary listing failure")
                return {"workflow_runs": [] if listings == 1 else [{"id": 123,
                        "display_title": "Aegis Native Preview · 0.7.2-unstable.4 · " + "a" * 40,
                        "html_url": "https://github.com/phcastello/Aegis/actions/runs/123"}]}
            if path.endswith("/dispatches"):
                return None
            self.fail("Unexpected GitHub request: " + path)
        host.gh = github
        return host, calls

    def test_native_dispatch_is_once_with_fixed_contract_snapshot_and_next_unused_version(self):
        with tempfile.TemporaryDirectory() as directory:
            host, calls = self.native_fixture(directory)
            with patch.object(dev.time, "sleep", side_effect=AssertionError("No wait after dispatch")):
                publication = host.native(plan(("native",), branch="development", compatibility={"api": 1, "nodeData": 1}))
            self.assertEqual(publication["status"], "requested")
            self.assertEqual(publication["version"], "0.7.2-unstable.4")
            self.assertEqual(publication["runId"], 123)
            dispatched = [c for c in calls if c[1] == "POST"]
            self.assertEqual(len(dispatched), 1)
            inputs = dispatched[0][2]["inputs"]
            self.assertEqual(dispatched[0][2]["ref"], "main")
            self.assertEqual(inputs["publish_dev"], "true")
            self.assertEqual(json.loads(inputs["deployment"]), {"sourceCommit": "a" * 40,
                             "backend": "b" * 40, "pwa": "c" * 40, "compatibility": {"api": 1, "nodeData": 1}})
            self.assertFalse(any("statuses" in c[0] or c[0].endswith("/cancel") for c in calls))
            self.assertEqual(json.loads((host.op / "native-run.json").read_text()), publication)

    def test_accepted_native_dispatch_survives_run_listing_failure(self):
        with tempfile.TemporaryDirectory() as directory:
            host, calls = self.native_fixture(directory, listing_failure=True)
            publication = host.native(plan(("native",), branch="development", compatibility={"api": 1, "nodeData": 1}))
            self.assertEqual(publication["status"], "requested")
            self.assertIn("actions/workflows/aegis-native-preview.yml", publication["url"])
            self.assertEqual(sum(c[1] == "POST" for c in calls), 1)

    def test_native_preview_respects_explicit_minimum_and_existing_reservations(self):
        for floor, expected in ((2, "0.7.2-unstable.4"), (6, "0.7.2-unstable.6")):
            with self.subTest(floor=floor), tempfile.TemporaryDirectory() as directory:
                host, calls = self.native_fixture(directory, listing_failure=True)
                publication = host.native(plan(("native",), branch="development", minimumPreviewNumber=floor,
                                               compatibility={"api": 1, "nodeData": 1}))
                self.assertEqual(publication["version"], expected)
                dispatched = [call for call in calls if call[1] == "POST"]
                self.assertEqual(len(dispatched), 1)
                self.assertEqual(dispatched[0][2]["inputs"]["version"], expected)

    def test_native_preview_follows_manual_fedora_tags_without_requiring_a_release_page(self):
        with tempfile.TemporaryDirectory() as directory:
            host, calls = self.native_fixture(directory, fedora_tags=("0.7.1-unstable.20", "0.7.2-unstable.6"))
            publication = host.native(plan(("native",), branch="development", compatibility={"api": 1, "nodeData": 1}))
            self.assertEqual(publication["version"], "0.7.2-unstable.7")
            dispatched = [call for call in calls if call[1] == "POST"]
            self.assertEqual(len(dispatched), 1)
            self.assertEqual(dispatched[0][2]["inputs"]["version"], publication["version"])

    def test_invalid_minimum_preview_number_is_rejected_before_opening_publish_state(self):
        for minimum in ("0", "65536"):
            with self.subTest(minimum=minimum), patch.object(sys, "argv", ["publish-dev.py", "--ref", "main", "--minimum-preview-number", minimum]), \
                    patch.object(dev, "locked", side_effect=AssertionError("Invalid number must not open state")), \
                    patch.object(sys, "stderr", new_callable=io.StringIO), self.assertRaises(SystemExit) as result:
                dev.main()
            self.assertEqual(result.exception.code, 2)
    def test_exhausted_fedora_preview_range_blocks_before_dispatch(self):
        with tempfile.TemporaryDirectory() as directory:
            host, calls = self.native_fixture(directory, fedora_tags=("0.7.2-unstable.65535",))
            with self.assertRaisesRegex(dev.Blocked, "Preview number exceeds the native version range"):
                host.native(plan(("native",), branch="development", compatibility={"api": 1, "nodeData": 1}))
            self.assertFalse(any(call[1] == "POST" for call in calls))

    def test_unsupported_private_contract_blocks_before_native_dispatch(self):
        with tempfile.TemporaryDirectory() as directory:
            host, calls = self.native_fixture(directory, incompatible=True)
            with self.assertRaisesRegex(dev.Blocked, "contract"):
                host.native(plan(("native",), branch="development", compatibility={"api": 1, "nodeData": 1}))
            self.assertFalse(any(c[1] == "POST" for c in calls))

    def test_safe_migration_requires_restore_before_production_write(self):
        host = FixtureHost()
        dev.publish(host, plan(pending=["safe"]), {})
        self.assertLess(host.events.index("build-backend"), host.events.index("backup"))
        self.assertLess(host.events.index("restore"), host.events.index("migrate"))

    def test_migration_failure_recovers_images_without_database_downgrade(self):
        host = FixtureHost("migrate")
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(pending=["safe"]), {})
        self.assertIn("recover-images", host.events)
        self.assertEqual(host.feed, "old")
        self.assertNotIn("database-downgrade", host.events)

    def test_destructive_or_uncertain_migration_blocks_before_build(self):
        host = FixtureHost()
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(pending=["drop"], safe=False), {})
        self.assertNotIn("build-backend", host.events)
        self.assertNotIn("backup", host.events)

    def test_usage_ledger_migration_is_registered_with_its_exact_bytes(self):
        name = "20270101024443_AddModelUsage"
        path = Path(__file__).resolve().parents[1] / f"backend/src/Aegis.Infrastructure/Migrations/{name}.cs"
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), dev.SAFE_MIGRATIONS[name])

    def test_reminder_tasks_migration_is_registered_with_its_exact_bytes_and_only_adds(self):
        name = "20270102054716_ReminderTasks"
        path = Path(__file__).resolve().parents[1] / f"backend/src/Aegis.Infrastructure/Migrations/{name}.cs"
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), dev.SAFE_MIGRATIONS[name])
        up = path.read_text(encoding="utf-8-sig").split("protected override void Down")[0]
        for forbidden in ("DropColumn", "DropTable", "DropIndex", "AlterColumn", "RenameColumn", "Sql(", "UpdateData", "DeleteData"):
            self.assertNotIn(forbidden, up)

    def test_trip_items_migration_is_registered_with_its_exact_bytes_and_only_adds(self):
        name = "20270102154307_TripItems"
        path = Path(__file__).resolve().parents[1] / f"backend/src/Aegis.Infrastructure/Migrations/{name}.cs"
        self.assertEqual(hashlib.sha256(path.read_bytes()).hexdigest(), dev.SAFE_MIGRATIONS[name])
        up = path.read_text(encoding="utf-8-sig").split("protected override void Down")[0]
        for forbidden in ("DropColumn", "DropTable", "DropIndex", "AlterColumn", "RenameColumn", "Sql(", "UpdateData", "DeleteData"):
            self.assertNotIn(forbidden, up)

    def test_migration_review_binds_exact_bytes_not_name_or_keyword(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            migration = root / "backend/src/Aegis.Infrastructure/Migrations/reviewed.cs"
            migration.parent.mkdir(parents=True)
            migration.write_text("reviewed additive Up")
            with patch.dict(dev.SAFE_MIGRATIONS, {"reviewed": dev.sha256(migration)}):
                dev.migration_policy(root, ["reviewed"])
                migration.write_text("DROP TABLE personal_data")
                with self.assertRaises(dev.Blocked):
                    dev.migration_policy(root, ["reviewed"])
                with self.assertRaises(dev.Blocked):
                    dev.migration_policy(root, ["unreviewed"])

    def test_sentinel_migration_matches_its_exact_reviewed_bytes(self):
        root = Path(__file__).resolve().parents[1]
        dev.migration_policy(root, ["20261130013109_AddSentinelInfrastructure"])

    def test_backup_or_restore_failure_never_migrates_and_restarts_writer(self):
        for failure in ("backup", "restore"):
            with self.subTest(failure=failure):
                host = FixtureHost(failure)
                with self.assertRaises(dev.Blocked):
                    dev.publish(host, plan(pending=["safe"]), {})
                self.assertNotIn("migrate", host.events)
                self.assertFalse(host.writers_stopped)

    def test_build_failure_never_changes_private_installation(self):
        host = FixtureHost("build-backend")
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(), {})
        self.assertNotIn("deploy", host.events)
        self.assertNotIn("recover-images", host.events)

    def test_deploy_or_health_failure_recovers_images_never_feed(self):
        for failure in ("deploy", "health"):
            with self.subTest(failure=failure):
                host = FixtureHost(failure)
                result = {}
                with self.assertRaises(dev.Blocked):
                    dev.publish(host, plan(("backend", "native")), result)
                self.assertFalse(result["success"])
                self.assertEqual(host.api, "old")
                self.assertEqual(host.feed, "old")
                self.assertNotIn("dispatch-native", host.events)

    def test_dispatch_failure_retains_healthy_backend_and_existing_feed(self):
        host = FixtureHost("dispatch-native")
        result = {}
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(("backend", "native")), result)
        self.assertFalse(result["success"])
        self.assertEqual(host.feed, "old")
        self.assertEqual(host.api, "candidate")
        self.assertEqual(host.legacy, b"legacy-stable-feed")
        self.assertEqual(host.distributions["old"], b"immutable-signed-bytes")
        self.assertNotIn("recover-images", host.events)

    def test_retry_partial_failure_native_without_redeploying_api(self):
        host = FixtureHost("dispatch-native")
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(("backend", "native")), {})
        self.assertTrue(host.checkpointed)
        host.failure = None
        host.events.clear()
        self.assertTrue(dev.publish(host, plan(("native",)), {})["success"])
        self.assertNotIn("deploy", host.events)

    def test_reexecution_no_new_distribution(self):
        host = FixtureHost()
        dev.publish(host, plan(), {})
        host.events.clear()
        dev.publish(host, plan(components=()), {})
        self.assertNotIn("deploy", host.events)
        self.assertNotIn("dispatch-native", host.events)

    def test_different_commit_and_concurrent_deployment_block(self):
        for failure in ("wrong-sha", "unchanged"):
            host = FixtureHost("unchanged" if failure == "unchanged" else None)
            candidate = plan()
            if failure == "wrong-sha":
                candidate["sha"] = "b" * 40
            with self.assertRaises(dev.Blocked):
                dev.publish(host, candidate, {})
            self.assertNotIn("deploy", host.events)

    def test_concurrent_invocations_excluded_lock_released(self):
        with tempfile.TemporaryDirectory() as directory:
            state = Path(directory)
            with dev.locked(state):
                with self.assertRaisesRegex(dev.Blocked, "Another"):
                    with dev.locked(state):
                        self.fail("Second invocation acquired lock")
            with dev.locked(state):
                pass

    def test_cleanup_failure_is_reported_instead_of_false_success(self):
        host = FixtureHost("cleanup-disposable")
        result = {}
        with self.assertRaises(dev.Blocked):
            dev.publish(host, plan(), result)
        self.assertFalse(result["success"])
        self.assertIn("cleanupError", result)

    def test_disposable_database_waits_for_final_tcp_server_and_never_publishes_ports(self):
        host = object.__new__(dev.PrivateHost)
        host.network, host.disposable = None, []
        host.op = Path("fixture-only")
        host.pg = {"Image": "postgres-fixture"}
        host.sql = lambda query: "1000000"
        commands = []
        host.run = lambda args, **kw: commands.append(args) or ("db-id\n" if args[:2] == ["docker", "create"] else "")
        host.test_db()
        readiness = commands[-1]
        self.assertIn("pg_isready", readiness)
        self.assertEqual(readiness[readiness.index("-h") + 1], "127.0.0.1")
        create = next(c for c in commands if c[:2] == ["docker", "create"])
        self.assertIn("--tmpfs", create)
        self.assertNotIn("-p", create)
        self.assertNotIn("--publish", create)
        self.assertIn(["docker", "start", "db-id"], commands)
        host.network = None
        host.sql = lambda query: str(2 * 1024**3)
        commands.clear()
        host.test_db()
        large_create = next(c for c in commands if c[:2] == ["docker", "create"])
        self.assertEqual(large_create[large_create.index("--volume") + 1], "/var/lib/postgresql/data")
        self.assertNotIn("--tmpfs", large_create)
        self.assertNotIn("-p", large_create)

    def test_failed_database_start_removes_its_container_and_anonymous_volume(self):
        host = object.__new__(dev.PrivateHost)
        host.network, host.disposable = None, []
        host.op = Path("fixture-start-failure")
        host.pg = {"Image": "postgres-fixture"}
        host.sql = lambda query: str(2 * 1024**3)
        commands = []

        def run(args):
            commands.append(args)
            if args[:2] == ["docker", "create"]:
                self.assertIn("--volume", args)
                return "created-db-id\n"
            if args[:2] == ["docker", "start"]:
                raise dev.Blocked("container failed to start")
            return ""

        host.run = run
        with self.assertRaisesRegex(dev.Blocked, "failed to start"):
            try:
                host.test_db()
            finally:
                host.cleanup()
        self.assertEqual(commands[-3:], [["docker", "start", "created-db-id"],
                                         ["docker", "rm", "-fv", "created-db-id"],
                                         ["docker", "network", "rm", host.network]])

    def test_cleanup_attempts_database_volume_and_network_even_if_api_removal_fails(self):
        host = object.__new__(dev.PrivateHost)
        host.network, host.disposable = "fixture-network", ["db-id", "api-id"]
        commands = []

        def run(args):
            commands.append(args)
            if args[-1] == "api-id":
                raise dev.Blocked("failed to remove api")

        host.run = run
        with self.assertRaisesRegex(dev.Blocked, "failed to remove api"):
            host.cleanup()
        self.assertEqual(commands, [["docker", "rm", "-fv", "api-id"],
                                    ["docker", "rm", "-fv", "db-id"],
                                    ["docker", "network", "rm", "fixture-network"]])

    def test_worker_health_observes_real_polling_without_creating_reminders(self):
        with tempfile.TemporaryDirectory() as directory:
            host = object.__new__(dev.PrivateHost)
            host.source = host.op = Path(directory)
            registration = host.source / "backend/src/Aegis.Infrastructure/DependencyInjection.cs"
            registration.parent.mkdir(parents=True)
            registration.write_text("services.AddHostedService<A.ReminderInterventionWorker>();\nservices.AddHostedService<A.ProactiveNotificationWorker>();")
            queries = []
            answers = iter(['{"reminder_interventions":10,"proactive_notifications":20}',
                            '{"reminder_interventions":11,"proactive_notifications":21}'])
            host.sql = lambda query: queries.append(query) or next(answers)
            with patch.object(dev.time, "sleep"):
                host.verify_proactivity_workers()
            self.assertTrue(host.worker_evidence["ordinaryDatabasePollingObserved"])
            self.assertTrue(all(q.strip().startswith("SELECT") for q in queries))

    def test_actual_git_checkout_rejects_dirty_source_and_different_commit(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            def git(*args):
                return subprocess.check_output(["git", "-C", str(root), *args], stderr=subprocess.DEVNULL).decode().strip()
            git("init")
            git("config", "user.email", "fixture@example.invalid")
            git("config", "user.name", "Fixture")
            (root / "source.txt").write_text("selected")
            git("add", "source.txt")
            git("commit", "-m", "fixture")
            sha = git("rev-parse", "HEAD")
            state = root / "state"
            state.mkdir()
            host = dev.PrivateHost(root, state)
            host.git("worktree", "add", "--detach", str(host.source), sha)
            host.pin(sha)
            (host.source / "source.txt").write_text("changed after selection")
            with self.assertRaisesRegex(dev.Blocked, "modified"):
                host.pin(sha)
            with self.assertRaises(dev.Blocked):
                host.pin("b" * 40)

    def test_docker_adapter_updates_only_the_affected_private_service(self):
        for components in (("backend",), ("pwa",), ("backend", "pwa")):
            with self.subTest(components=components), tempfile.TemporaryDirectory() as directory:
                host = object.__new__(dev.PrivateHost)
                host.op = host.deploy_root = Path(directory)
                host.project = "fixture"
                host.config = {"services": {"aegis-api": {"image": "old-api"}, "aegis-pwa": {"image": "old-pwa"}}}
                host.images = {component: "new-image" for component in components}
                commands = []
                host.run = lambda args, **kw: commands.append(args) or ""
                host.wait_health = lambda: None
                host.deploy(plan(components))
                ups = [c for c in commands if "up" in c]
                expected_services = ["aegis-api" if component == "backend" else "aegis-pwa" for component in components]
                self.assertEqual([c[-1] for c in ups], expected_services)
                for command in ups:
                    self.assertIn("--no-deps", command)
                    self.assertIn("--no-build", command)
                reloads = [c for c in commands if c[:2] == ["docker", "exec"]]
                self.assertEqual(reloads, [["docker", "exec", "aegis-pwa", "nginx", "-s", "reload"]]
                                 if components == ("backend",) else [],
                                 "a newly started gateway must not race an unnecessary nginx reload")
                config = json.loads((host.op / "deployment.compose.private.json").read_text())
                for component, service in (("backend", "aegis-api"), ("pwa", "aegis-pwa")):
                    if component not in components:
                        self.assertEqual(config["services"][service], host.config["services"][service])


if __name__ == "__main__":
    unittest.main()

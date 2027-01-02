# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

"""Private development publication. No daemon, runner, or production DB test doubles.

The state machine is deliberately separate from Docker/GitHub IO so failures can
be exercised without touching personal data. Run through publish-dev.py.
"""
import argparse
import contextlib
import datetime as dt
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import time
import urllib.error
import urllib.request
import uuid

REPOSITORY = "phcastello/Aegis"
REVISION = "org.opencontainers.image.revision"
MAX_PREVIEW_NUMBER = 65535
LINUX_PAIRING_MIGRATION = "20261129215953_AllowLinuxNodePairing"
LINUX_READ_COMPATIBLE_API = "4301c1841144369878fb35ec73ab7f9b64fb702f"
# Reviewed Up: additive columns with defaults, new tables and indexes; replaces
# a nonunique ConversationId index with a prefix-compatible composite index.
# The UPDATE initializes NEW columns only. Down is never executed.
SAFE_MIGRATIONS = {
    "20261022133709_ReminderInterventions":
        "b9be5eb44e2fa979234d399c1ab79e3b6775e4813d4441128266e9200e60b5e1",
    # Reviewed Up: nullable SharedIncidentId on existing interventions, new
    # communication table, partial uniqueness and SetNull FKs. No data rewrite,
    # dropped object, changed old column or old-client contract. Rehearsal still
    # must preserve row hashes and prove old API/migrator compatibility.
    "20261027073015_SharedReminderIncidents":
        "c0f4a2591bbfe47a31b7c48f66b90b3b5a7104836108cf5db3af42c7dda94a78",
    # Reviewed Up: creates an independent usage table and an index on that
    # table only. It does not reference or modify any existing schema or rows.
    "20261126180000_AddWebSearchUsage":
        "7425c574af1898d36c88e28627db2738bce67afa7df3556acf2a42b7545a7622",
    # Reviewed Up creates only the background jobs table, its indexes and
    # relationships to existing conversations/messages. No historical rows
    # or definitions of previously deployed tables are changed.
    "20261126202048_AddBackgroundResearchJobs":
        "7cb9e393e04f6ba0de0af3c83aa2119e9e0f2e502981960134921ca3373e37f9",
    # Reviewed Up creates attachment rows referencing existing messages, their
    # unique position index, and a new preferences table with one empty row.
    # Existing rows and table definitions are preserved.
    "20261127152245_ChatAttachmentsAndOwnerPreferences":
        "6595a88847b6363b3facbc4b587585dfd14ce57e0370d266aad26f807ea1f816",
    # Up adds upload metadata and binary chunks. Both indexes and foreign
    # keys belong to new tables; existing attachments and their bytes stay intact.
    "20261127155758_ChunkedChatUploads":
        "94b646a46d0b4d07b95c75d31bc183eb89df45849c4c4e0c5b8714317ff676be",
    # Up widens two platform check constraints without changing stored rows.
    # The recovery API must be able to read Linux identities after pairing.
    LINUX_PAIRING_MIGRATION:
        "10cb3773377a90dc44e5e3afdf0f3606e7080e60cd433b1ab2eddbd0bcbec453",
    # Reviewed Up creates only the sentinel, source state and decision tables
    # and their indexes. References to existing conversations and messages
    # are nullable with SetNull. Existing rows and table definitions stay intact.
    "20261130013109_AddSentinelInfrastructure":
        "bf96b1eee077d2e0b88283cbd58f86cd48908785483df5a0a77218eb1cf3dc08",
    # Up adds optional expiry and recheck identity, a false default for existing
    # scoped watchers, and two indexes. The new check keeps old workers away
    # from the new modes. Existing cursors and decisions are preserved.
    "20261130172505_AddGeneralGmailSentinel":
        "b352a230950872c6cd417c193fa69116b63726e7b53e584d9e3c42aaf03b3818",
    # Up adds a false-by-default marker and a filtered unique index to
    # conversations. Existing rows and old client/API contracts are preserved.
    "20261130200242_AddPrimaryConversation":
        "eff7452d33144fa88a7fa185179ae11b1375f03794e5dc2f8277b937eb526790",
    # Up adds an optional digest summary and a filtered, nonunique index.
    # Old writes can omit the column and existing rows retain their prior data.
    "20261208134651_AddGmailSentinelDigest":
        "e8346e423ec072145f99a2460d6da448f365aad53d5b8603ff40a3f72ed1420b",
    # Up adds nullable SenderAddress columns to sentinel_decisions and
    # pending_email_actions and creates gmail_sender_rules with a unique index
    # on its own column. Old writes omit the new columns; no row is rewritten.
    "20261217070641_AddGmailSenderRules":
        "1e9ee9800e97d130762f83d76d23e3b9edd5c57dcce1d67f14ec8fc2267eca0f",
    # Up adds one nullable integer column, MaxNoticesPerDay, to sentinels.
    # Existing rows read NULL (no limit); no row is rewritten.
    "20261218032019_AddSentinelTaskNoticeLimit":
        "082721ce7b2c355fd9daf868f8f15f13340eac8626d5acd81f6bb1a0c7c6e7f6",
    # Up adds two nullable text columns to owner_preferences: ChatModel (64)
    # and ChatReasoningEffort (16). Existing rows read NULL (configured chat
    # default); no row is rewritten.
    "20261221120000_AddOwnerChatModel":
        "c1491ec9c835c6cd045768c629c6b27c687361b84ffc78c35e5507360ee6f916",
    # Up adds nullable claim columns to memory_records and memory_entities (IsOwner
    # defaults to false), four new tables, indexes and check constraints. Two checks
    # are replaced by wider ones. No row is deleted or rewritten.
    "20261223082020_AddMemoryClaimFoundation":
        "9797d59ddd7971ee437a5091c860f6f8814f192728abefe37d4c897a92a24ab9",
    # Up widens one check constraint with the Held extraction status. No row changes.
    "20261224000000_HeldMemoryExtractionJobs":
        "ed07187d783bcefa12b5b0a30d4082f3d523a78a56cae1546f293644363a0eaa",
    # Up creates one new table, notice_lessons. No existing table changes.
    "20261224120000_AddNoticeLessons":
        "a601af224a6831ea741e6d1ce6df78e892ff6e8982ae25b9e8f7404c674d8117",
    # Up adds one nullable SupersededAt column to chat_messages. No row changes;
    # hiding is done by the application query filter.
    "20261226120000_AddChatMessageSupersession":
        "9b14bd80889345adfe157b2348be53834dfc5b430843f38ae2f5fadeb375e3fe",
    # Up adds three nullable columns (Width, Height, SourceUrl) to chat_attachments.
    # No row changes; old images are measured on their first preview.
    "20261226180000_AddChatAttachmentImageInfo":
        "ba57f6577a821293907475539053f195f0cb096a032081af2a7b25d136c2ff31",
    # Up creates one new table, node_music_tests. No existing table changes.
    "20261227060000_AddNodeMusicTests":
        "0ae97371392f92785cf2ac1d5ff79a3679ed4798cfa4d3bed49158cd5c95f6cb",
    # Up creates one new table, model_usage, and one index on its time column. No existing table changes.
    "20270101024443_AddModelUsage":
        "bb63a65b4fe1aa6ecf2c7102c965cc42f508ad7aeab09095b19b6e057047bec9",
    # Up only adds nullable or defaulted columns to reminders, reminder_series and geographic_reminder_rules, three partial
    # indexes and one SetNull foreign key (reminders.WaitRuleId). No data rewrite, no dropped object, no changed column.
    "20270102054716_ReminderTasks":
        "c5e4f21101604095c8f506f912a11c494531029d976af7f3f65c0a144ea76296",
    # Up creates one new table, trip_items, one partial index on it, and adds one defaulted boolean column to owner_preferences.
    # No existing row or column changes, no UPDATE, nothing dropped. An old server ignores the table and the column.
    "20270102154307_TripItems":
        "2b3b280fde20caf665d80403e38bd5b40de23f07424a1fb8aa24d9773767ec0a",
}


class Blocked(RuntimeError):
    pass


def require(value, message):
    if not value:
        raise Blocked(message)


def save(path, value):
    path = Path(path)
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(value, indent=2) + "\n")
    temp.replace(path)


def sha256(path):
    digest = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


LEGAL_TEXTS = ("LICENSE", "AUTHORS.md", "NOTICE.md", "THIRD-PARTY-NOTICES.md")


def scope(paths):
    result = set()
    for path in paths:
        # The About screen bundles these legal texts into the native app.
        if path in LEGAL_TEXTS:
            result.add("native")
            continue
        # Match CI's distinction: packaged prompts are runtime input; README,
        # AGENTS and other Markdown documentation never publish applications.
        if path.endswith(".md") and not re.match(r"^backend/src/[^/]+/Prompts/", path):
            continue
        # The root environment template defines defaults shared by both private
        # Compose applications. Recognize this exact path only; unknown env files
        # remain blocked instead of bypassing dependency classification.
        if path == ".env.example":
            result.update(("backend", "pwa"))
            continue
        # The repository-level SDK selector belongs to the .NET toolchain.
        # Conservatively rebuild the API if that selector changes.
        if path == "global.json":
            result.add("backend")
            continue
        if path.startswith("backend/") or path.startswith("docker-compose"):
            result.add("backend")
        if path.startswith("frontend/aegis-pwa/") or path.startswith("docker-compose"):
            result.add("pwa")
        if path.startswith("packages/aegis-client/"):
            # The legacy pwa component now contains a standalone static
            # gateway and retirement worker, not the shared Vue chat client.
            result.add("native")
        if path.startswith("apps/aegis-node/"):
            result.add("native")
        if not (path.startswith(("docs/", ".github/", "scripts/", "backend/", "frontend/", "packages/", "apps/"))
                or path.endswith((".md", ".zip")) or path in (".gitignore", ".dockerignore")
                or path.startswith("docker-compose")):
            raise Blocked("Unclassified application dependency: " + path)
    return result


def reconciled_reasoning_default(paths, before, after, runtime_env):
    """Allow only the reviewed default change already active on this installation."""
    old = "      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-medium}\n"
    new = "      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-low}\n"
    return (paths == ["docker-compose.yml"]
            and runtime_env.get("AEGIS_CHAT_REASONING_EFFORT") == "low"
            and before.count(old) == 1
            and after == before.replace(old, new, 1))


def reconciled_web_search_defaults(paths, before, after, runtime_env, appsettings):
    """Allow only the reviewed additive variables and already-active model defaults."""
    old = """      AEGIS_CHAT_MODEL: ${AEGIS_CHAT_MODEL:-gpt-6-luna}
      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-low}
      AEGIS_TITLE_MODEL: ${AEGIS_TITLE_MODEL:-gpt-5-nano}
      AEGIS_TITLE_REASONING_EFFORT: ${AEGIS_TITLE_REASONING_EFFORT:-minimal}
"""
    new = """      AEGIS_WEB_SEARCH_ENABLED: ${AEGIS_WEB_SEARCH_ENABLED:-true}
      AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS: ${AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS:-${AEGIS_WEB_SEARCH_MAX_CALLS:-20}}
      AEGIS_CHAT_MODEL: ${AEGIS_CHAT_MODEL:-gpt-6.1-terra}
      AEGIS_CHAT_REASONING_EFFORT: ${AEGIS_CHAT_REASONING_EFFORT:-low}
      AEGIS_TITLE_MODEL: ${AEGIS_TITLE_MODEL:-gpt-6-luna}
      AEGIS_TITLE_REASONING_EFFORT: ${AEGIS_TITLE_REASONING_EFFORT:-none}
"""
    expected_models = {
        "AEGIS_CHAT_MODEL": "gpt-6.1-terra", "AEGIS_CHAT_REASONING_EFFORT": "low",
        "AEGIS_TITLE_MODEL": "gpt-6-luna", "AEGIS_TITLE_REASONING_EFFORT": "none",
    }
    return (paths == ["docker-compose.yml"]
            and before.count(old) == 1 and after == before.replace(old, new, 1)
            and all(runtime_env.get(key) == value for key, value in expected_models.items())
            and not any(key in runtime_env for key in (
                "AEGIS_WEB_SEARCH_ENABLED", "AEGIS_WEB_SEARCH_MAX_SEARCH_ACTIONS",
                "AEGIS_WEB_SEARCH_MAX_CALLS", "AegisWebSearch__Enabled",
                "AegisWebSearch__MaxSearchActionsPerTurn"))
            and appsettings.get("AegisWebSearch") == {"Enabled": True, "MaxSearchActionsPerTurn": 20})


def reconciled_ai_provider_routing(paths, before, after, runtime_env):
    """Allow only the reviewed provider variables while the installation still runs on OpenAI."""
    old = "      OPENAI_API_KEY: ${OPENAI_API_KEY}\n"
    new = """      AEGIS_AI_PROVIDER: ${AEGIS_AI_PROVIDER:-openai}
      AEGIS_AI_FALLBACK_PROVIDER: ${AEGIS_AI_FALLBACK_PROVIDER:-}
      OPENAI_API_KEY: ${OPENAI_API_KEY:-}
      ANTHROPIC_API_KEY: ${ANTHROPIC_API_KEY:-}
      AEGIS_ANTHROPIC_CHAT_MODEL: ${AEGIS_ANTHROPIC_CHAT_MODEL:-claude-sonnet-5-5}
      AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT: ${AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT:-low}
      AEGIS_ANTHROPIC_UTILITY_MODEL: ${AEGIS_ANTHROPIC_UTILITY_MODEL:-claude-haiku-5-5}
"""
    # Publication keeps the installation's own environment. Without these variables the new
    # API stays on OpenAI, so its key must exist and no route may be configured yet.
    return (paths == ["docker-compose.yml"]
            and before.count(old) == 1 and after == before.replace(old, new, 1)
            and bool(runtime_env.get("OPENAI_API_KEY"))
            and not any(key in runtime_env for key in (
                "AEGIS_AI_PROVIDER", "AEGIS_AI_FALLBACK_PROVIDER", "ANTHROPIC_API_KEY",
                "AEGIS_ANTHROPIC_CHAT_MODEL", "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT",
                "AEGIS_ANTHROPIC_UTILITY_MODEL")))


def reconciled_voice_switches(paths, before, after, runtime_env):
    """Allow only the reviewed voice switches while the installation sets neither of them."""
    old = "      AEGIS_ANTHROPIC_UTILITY_MODEL: ${AEGIS_ANTHROPIC_UTILITY_MODEL:-claude-haiku-5-5}\n"
    new = old + """      AEGIS_VOICE_DIRECT_REPLY: ${AEGIS_VOICE_DIRECT_REPLY:-true}
      AEGIS_VOICE_PREWARM: ${AEGIS_VOICE_PREWARM:-true}
"""
    # Publication keeps the installation's own environment. Unset, the API already runs with
    # both on, which is also the Compose default, so nothing changes until the owner sets one.
    return (paths == ["docker-compose.yml"]
            and before.count(old) == 1 and after == before.replace(old, new, 1)
            and not any(key in runtime_env for key in ("AEGIS_VOICE_DIRECT_REPLY", "AEGIS_VOICE_PREWARM")))


TTS_PLACEHOLDER = "http://tts.example.internal:8001"


def reconciled_tts_placeholder(paths, before, after, api_env):
    """Allow only the speech address default becoming a neutral example, while the installation has its own address."""
    line = r"(?m)^      AEGIS_TTS_BASE_URL: \$\{AEGIS_TTS_BASE_URL:-(http://[^}\s]+)\}$"
    old = re.findall(line, before)
    running = api_env.get("AEGIS_TTS_BASE_URL", "")
    return (paths == ["docker-compose.yml"] and len(old) == 1 and old[0] != TTS_PLACEHOLDER and
            running.startswith("http") and running != TTS_PLACEHOLDER and
            after == before.replace("${AEGIS_TTS_BASE_URL:-" + old[0] + "}", "${AEGIS_TTS_BASE_URL:-" + TTS_PLACEHOLDER + "}"))


def reconciled_github_token(paths, before, after, runtime_env):
    """Allow only the reviewed pass-through of the owner's GitHub token into the API container."""
    old = "      AEGIS_VOICE_PREWARM: ${AEGIS_VOICE_PREWARM:-true}\n"
    new = old + "      AEGIS_GITHUB_TOKEN: ${AEGIS_GITHUB_TOKEN:-}\n"
    # The token is the owner's own value from the server's .env; the change only forwards it when the runtime has none.
    return (paths == ["docker-compose.yml"]
            and before.count(old) == 1 and after == before.replace(old, new, 1)
            and "AEGIS_GITHUB_TOKEN" not in runtime_env)


# The owner raised the chat output limit on 2026-12-20; production still reads 7000 from the previous publication.
REVIEWED_ENV_UPDATES = {
    "AEGIS_MAX_OUTPUT_TOKENS": ("7000", "15000"),
    "AEGIS_ANTHROPIC_CHAT_MODEL": ("claude-sonnet-5-5", "claude-opus-5-6"),
    "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT": ("low", "high"),
    # Turns on the reworked memory once. An explicit "false" on the server is kept.
    "AEGIS_MEMORY_CLAIMS_ENABLED": (None, "true"),
    # A hands-free command may now last 2 minutes; the old value would refuse it when realtime transcription is down.
    "AEGIS_STT_MAX_RECORDING_SECONDS": ("90", "125"),
}


def apply_reviewed_env_updates(config):
    """Return a copy of the Compose config with reviewed aegis-api values raised, and the applied changes."""
    updated = json.loads(json.dumps(config))
    env = updated["services"]["aegis-api"].get("environment", {})
    applied = []
    # The effort was reviewed only for the Sonnet 5.5 model, so it moves only when the model update applies.
    model_applies = env.get("AEGIS_ANTHROPIC_CHAT_MODEL") == "claude-sonnet-5-5"
    for key, (old, new) in REVIEWED_ENV_UPDATES.items():
        if key == "AEGIS_ANTHROPIC_CHAT_REASONING_EFFORT" and not model_applies:
            continue
        if env.get(key) == old:
            env[key] = new
            applied.append({"key": key, "old": old, "new": new})
    return updated, applied


def apply_owner_github_token(config, env_file):
    """Copy the owner's GitHub token from the server's .env when the API has none. The evidence never holds the value."""
    updated = json.loads(json.dumps(config))
    env = updated["services"]["aegis-api"].setdefault("environment", {})
    if env.get("AEGIS_GITHUB_TOKEN") or not env_file.is_file():
        return updated, []
    lines = [line.partition("=")[2].strip().strip("\"'") for line in env_file.read_text(encoding="utf-8").splitlines()
             if line.startswith("AEGIS_GITHUB_TOKEN=")]
    if not lines or not lines[-1]:
        return updated, []
    # Compose interpolates the candidate file again, so a literal dollar sign needs escaping.
    env["AEGIS_GITHUB_TOKEN"] = lines[-1].replace("$", "$$")
    return updated, [{"key": "AEGIS_GITHUB_TOKEN", "old": "unset", "new": "set from .env"}]


def migration_policy(source, pending):
    for migration in pending:
        path = source / "backend/src/Aegis.Infrastructure/Migrations" / (migration + ".cs")
        require(migration in SAFE_MIGRATIONS and path.is_file()
                and sha256(path) == SAFE_MIGRATIONS[migration],
                "Migration destructive or uncertain; specific review/authorization required: " + migration)


# The private installation is reconstructed from its resolved Compose snapshot.
# Apply only these reviewed additions to the candidate, keeping rollback's snapshot intact.
FILE_VOLUMES = {"script_workspaces": "/var/lib/aegis/script-workspaces", "wake_dataset": "/var/lib/aegis/wake-dataset"}
SCRIPT_TMPFS = "/run/aegis-script:rw,nosuid,nodev,noexec,size=1073741824,nr_inodes=16384,mode=0700"


def adds_file_volumes(before, after):
    anchor = "      - ${AEGIS_FCM_CREDENTIALS_DIR:-./.runtime-secrets/fcm}:/run/aegis-fcm:ro\n"
    if before.count(anchor) != 1 or not before.endswith("  data_protection_keys:\n"):
        return False
    mounts = "".join(f"      - {name}:{target}\n" for name, target in FILE_VOLUMES.items())
    expected = before.replace(anchor, anchor + mounts + "    tmpfs:\n      - " + SCRIPT_TMPFS + "\n")
    return after == expected + "".join(f"  {name}:\n" for name in FILE_VOLUMES)


def add_file_mounts(config, project):
    api = config["services"]["aegis-api"]
    tmp_target = SCRIPT_TMPFS.partition(":")[0]
    destinations = {v["target"] for v in api.get("volumes", [])}
    destinations.update(t.partition(":")[0] for t in api.get("tmpfs", []))
    require(not destinations.intersection([*FILE_VOLUMES.values(), tmp_target]) and
            not FILE_VOLUMES.keys() & config.get("volumes", {}).keys(),
            "Existing private storage conflicts with the new dataset/workspace mounts.")
    for name, target in FILE_VOLUMES.items():
        config.setdefault("volumes", {})[name] = {"name": f"{project}_{name}"}
        api.setdefault("volumes", []).append({"type": "volume", "source": name, "target": target})
    api.setdefault("tmpfs", []).append(SCRIPT_TMPFS)


def validate_mounts(previous, current, project, added):
    mounts = {v["Destination"]: v for v in current["Mounts"]}
    if added:
        for name, target in FILE_VOLUMES.items():
            mount = mounts.pop(target, {})
            require(mount.get("Type") == "volume" and mount.get("Name") == f"{project}_{name}" and mount.get("RW"),
                    "New private volume missing or incompatible: " + name)
        target, _, options = SCRIPT_TMPFS.partition(":")
        scratch = mounts.pop(target, None)
        actual = (current["HostConfig"].get("Tmpfs") or {}).get(target, "")
        require((scratch is None or scratch["Type"] == "tmpfs") and
                set(options.split(",")) <= set(actual.split(",")), "Bounded script tmpfs is missing or incompatible.")
    require(mounts == {v["Destination"]: v for v in previous["Mounts"]}, "Persistent mounts changed.")


def publish(port, plan, journal):
    """Never advance a feed until private deployment passed. Journal every boundary.

    The port must prepare recovery BEFORE stop/migrate/deploy. Database downgrade
    is deliberately absent. Recovery is allowed only after rehearsal has proved
    the old application accepts the resulting schema.
    """
    changed = False
    private_ready = False
    journal.update(sourceCommit=plan["sha"], components=plan["components"], success=False)
    port.record(journal)
    try:
        port.pin(plan["sha"])
        port.preflight(plan)
        port.record(journal, phase="preflight")
        port.prepare(plan)  # build deployable images; tests precede publish-dev
        port.record(journal, phase="prepared")
        if plan["pending"]:
            port.backup_and_rehearse(plan)
            port.record(journal, phase="backup-verified")
        port.pin(plan["sha"])
        port.unchanged(plan)
        if {"backend", "pwa"} & set(plan["components"]):
            changed = True  # even a failing up may have changed a container
            port.deploy(plan)
        port.validate(plan)
        port.checkpoint(plan)
        private_ready = True
        port.record(journal, phase="private-healthy", migrations=plan["pending"])
        if "native" in plan["components"]:
            publication = port.native(plan)  # GitHub owns the rest; no live terminal required
            port.record(journal, phase="native-requested", native=publication, success=True)
        else:
            port.record(journal, phase="complete", success=True)
    except BaseException as error:
        recovery = "not-needed"
        if private_ready:
            recovery = "healthy-private-deployment-retained"
        elif changed or port.writers_stopped:
            try:
                port.recover(plan)
                recovery = "previous-images-healthy-schema-retained"
            except BaseException:
                recovery = "manual-inspection-required"
        port.record(journal, phase="failed", error=str(error), recovery=recovery, success=False)
        raise
    finally:
        try:
            port.cleanup()
        except Exception as error:
            port.record(journal, phase="failed", success=False, cleanupError=str(error))
            raise
    return journal


@contextlib.contextmanager
def locked(state):
    state.mkdir(parents=True, exist_ok=True, mode=0o700)
    with (state / "publish.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError:
            raise Blocked("Another publish-dev is running on this private host.") from None
        yield


class PrivateHost:
    writers_stopped = False

    def __init__(self, root, state):
        self.root, self.state = root, state
        self.op = state / (dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ-") + uuid.uuid4().hex[:8])
        self.op.mkdir(mode=0o700)
        self.source = self.op / "source"
        self.disposable = []
        self.network = None
        self.recovery_proved = False
        self.migration_attempted = False
        self.images = {}
        self.current = json.loads((state / "current.json").read_text()) if (state / "current.json").exists() else {}

    def run(self, args, *, cwd=None, data=None, stdin=None, output=None, env=None):
        # Never display command output: Compose, pg tools and API errors can
        # contain credentials or personal data. All logs stay owner-only.
        with (self.op / "operations.private.log").open("ab") as log:
            result = subprocess.run(list(map(str, args)), cwd=cwd or self.root,
                                    input=data, stdin=stdin, stdout=output or subprocess.PIPE,
                                    stderr=log, env=env)
            if result.returncode:
                if result.stdout:
                    log.write(result.stdout)
                raise Blocked(f"{Path(str(args[0])).name} {args[1]} failed; inspect {self.op}/operations.private.log")
            if result.stdout:
                log.write(result.stdout)
            return result.stdout.decode() if result.stdout is not None else ""

    def git(self, *args):
        return self.run(["git", *args]).strip()

    def gh(self, path, method="GET", body=None):
        args = ["gh", "api", "repos/" + REPOSITORY + "/" + path, "--method", method]
        if body is not None:
            args += ["--input", "-"]
        out = self.run(args, data=json.dumps(body).encode() if body is not None else None)
        return json.loads(out) if out.strip() else None

    def inspect(self, name):
        return json.loads(self.run(["docker", "inspect", name]))[0]

    def record(self, journal, **changes):
        journal.update(changes, evidence=str(self.op), updatedAt=dt.datetime.now(dt.timezone.utc).isoformat())
        save(self.op / "result.json", journal)
        print(json.dumps({k: journal[k] for k in ("phase", "success", "evidence") if k in journal}), flush=True)

    def pin(self, sha):
        require(self.git("rev-parse", "--verify", sha + "^{commit}") == sha, "Selected commit changed.")
        if self.source.exists():
            require(self.git("rev-parse", "HEAD") != "", "Repository unavailable.")
            require(self.run(["git", "-C", self.source, "rev-parse", "HEAD"]).strip() == sha,
                    "Candidate checkout differs from selected commit.")
            require(not self.run(["git", "-C", self.source, "status", "--porcelain", "--untracked-files=all"]).strip(),
                    "Candidate checkout was modified after selection.")

    def sql(self, sql, container=None, database=None, user=None):
        env = self.pg_env
        return self.run(["docker", "exec", "-i", container or self.pg["Id"], "psql", "-XAt", "-v", "ON_ERROR_STOP=1",
                         "-U", user or env["POSTGRES_USER"], "-d", database or env["POSTGRES_DB"]], data=sql.encode()).strip()

    @staticmethod
    def identity(container):
        labels = container["Config"].get("Labels") or {}
        return {"sha": labels.get(REVISION), "image": container["Image"]}

    def discover(self, ref, full=False, rebuild=(), minimum_preview_number=1):
        require(not os.environ.get("DOCKER_HOST") and not os.environ.get("DOCKER_CONTEXT"),
                "Use the local private Docker socket; remote Docker endpoints are not supported.")
        require(self.run(["docker", "context", "show"]).strip() == "default", "Use the local private Docker context.")
        self.git("fetch", "origin", "main", "aegis-distribution")
        if not re.fullmatch(r"[0-9a-f]{40}", ref):
            require(not ref.startswith("-"), "Invalid ref.")
            self.git("check-ref-format", "--branch", ref)
            self.git("fetch", "origin", ref)
            sha = self.git("rev-parse", "FETCH_HEAD^{commit}")
            branch = ref
        else:
            sha = ref
            branch = self.git("branch", "-r", "--contains", sha).splitlines()
            branch = next((x.strip().removeprefix("origin/") for x in branch
                           if x.strip().startswith("origin/") and " -> " not in x and "aegis-distribution" not in x), "")
            require(branch, "Selected SHA must be pushed to a repository branch.")
        self.pin(sha)
        self.api, self.pwa, self.pg = [self.inspect(n) for n in ("aegis-api", "aegis-pwa", "aegis-postgres")]
        self.others = [self.inspect(n) for n in ("aegis-qdrant", "aegis-neo4j")]
        labels = self.api["Config"]["Labels"]
        self.project = labels["com.docker.compose.project"]
        require(all(c["Config"]["Labels"]["com.docker.compose.project"] == self.project
                    for c in [self.pwa, self.pg, *self.others]), "Compose projects differ.")
        self.deploy_root = Path(labels["com.docker.compose.project.working_dir"])
        files = labels["com.docker.compose.project.config_files"].split(",")
        self.dc = ["docker", "compose", "--project-directory", str(self.deploy_root), "-p", self.project]
        envfile = labels.get("com.docker.compose.project.environment_file")
        if envfile:
            self.dc += ["--env-file", envfile]
        for file in files:
            self.dc += ["-f", file]
        self.config = json.loads(self.run([*self.dc, "config", "--format", "json"]))
        save(self.op / "compose-before.private.json", self.config)
        save(self.op / "containers-before.private.json", [self.api, self.pwa, self.pg, *self.others])
        self.pg_env = dict(x.split("=", 1) for x in self.pg["Config"]["Env"])
        self.api_env = dict(x.split("=", 1) for x in self.api["Config"]["Env"])
        require(self.api_env.get("ASPNETCORE_ENVIRONMENT") == "Production", "Private API must be in Production.")
        effective_env = self.config["services"]["aegis-api"]["environment"]
        require(all(self.api_env.get(k) == str(v) for k, v in effective_env.items() if v is not None),
                "Compose environment differs from the running API; reconcile without changing credentials.")
        self.url = self.api_env["AEGIS_PUBLIC_APP_URL"].rstrip("/")
        require(self.url.startswith("https://"), "Private HTTPS endpoint required.")
        for service, container in (("aegis-api", self.api), ("aegis-pwa", self.pwa)):
            # Freeze the actual images for reliable recovery, never a mutable tag.
            self.config["services"][service]["image"] = container["Image"]
            self.config["services"][service].pop("build", None)
        self.frozen = self.op / "previous.compose.private.json"
        save(self.frozen, self.config)
        self.fdc = ["docker", "compose", "--project-directory", str(self.deploy_root), "-p", self.project, "-f", str(self.frozen)]
        feed = self.gh("contents/latest.json?ref=aegis-distribution")
        import base64
        self.feed = json.loads(base64.b64decode(feed["content"]))
        self.feed_blob = feed["sha"]
        require(self.feed.get("compatibility") == {"api": 1, "nodeData": 1}, "Unknown installed client contracts.")
        known = {"backend": self.identity(self.api), "pwa": self.identity(self.pwa),
                 "native": {"sha": self.feed["sourceCommit"]}}
        components = []
        for component, identity in known.items():
            if full or component in rebuild or not identity["sha"] or component in scope(self.git("diff", "--name-only", identity["sha"], sha).splitlines()):
                components.append(component)
        applied = self.sql('SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";').splitlines()
        names = self.git("ls-tree", "-r", "--name-only", sha, "backend/src/Aegis.Infrastructure/Migrations").splitlines()
        migrations = sorted(Path(n).stem for n in names if re.search(r"/\d{14}_[^/]+\.cs$", n) and not n.endswith(".Designer.cs"))
        require(applied == migrations[:len(applied)], "Database is ahead/divergent; automatic schema downgrade is forbidden.")
        pending = [m for m in migrations if m not in applied]
        if pending:
            require("backend" in components, "Pending migration requires backend publication.")
        plan = dict(sha=sha, branch=branch, components=components, pending=pending, appliedMigrations=applied, previous=known,
                    previousRecommended=self.feed["version"], compatibility=self.feed["compatibility"],
                    composeProject=self.project, privateAccess="local Docker socket on existing private host")
        if minimum_preview_number > 1:
            plan["minimumPreviewNumber"] = minimum_preview_number
        save(self.op / "plan.json", plan)
        return plan

    def preflight(self, plan):
        self.git("worktree", "add", "--detach", str(self.source), plan["sha"])
        migration_policy(self.source, plan["pending"])
        if LINUX_PAIRING_MIGRATION in plan["pending"]:
            previous_backend = plan["previous"]["backend"]["sha"]
            require(previous_backend, "Deploy a Linux-readable API before enabling Linux pairing.")
            try:
                self.git("merge-base", "--is-ancestor", LINUX_READ_COMPATIBLE_API, previous_backend)
            except Blocked:
                raise Blocked("Deploy a Linux-readable API before enabling Linux pairing.") from None
        comparison = self.gh(f"compare/{plan['sha']}...{plan['branch']}")
        require(comparison["status"] in ("ahead", "identical"), "Selected SHA is not on the pushed branch.")
        if "native" in plan["components"]:
            control = self.git("show", "origin/main:.github/workflows/aegis-native-preview.yml")
            require("deployment:" in control, "Integrate the publish-dev controls through protected main first.")
        if "backend" in plan["components"] and plan["previous"]["backend"]["sha"]:
            config_changes = self.git("diff", "--name-only", plan["previous"]["backend"]["sha"], plan["sha"],
                                      "docker-compose.yml", "docker-compose.private.yml")
            if config_changes:
                paths = config_changes.splitlines()
                reviewed_change = None
                if paths == ["docker-compose.yml"]:
                    # Keep complete bytes, including whitespace: a second edit must
                    # not be hidden by the git helper's normal output stripping.
                    previous_sha = plan["previous"]["backend"]["sha"]
                    before = self.run(["git", "show", previous_sha + ":docker-compose.yml"])
                    after = self.run(["git", "show", plan["sha"] + ":docker-compose.yml"])
                    if reconciled_reasoning_default(paths, before, after, self.api_env):
                        reviewed_change = "conversation-reasoning-default-medium-to-low"
                    elif adds_file_volumes(before, after):
                        reviewed_change = "private-workspace-and-wake-dataset-storage"
                        # Detect target collisions before building images. Existing named volumes
                        # may belong to a previous unsuccessful attempt for this same project.
                        import copy
                        add_file_mounts(copy.deepcopy(self.config), self.project)
                        existing = set(self.run(["docker", "volume", "ls", "--format", "{{.Name}}"]).splitlines())
                        for name in FILE_VOLUMES:
                            volume_name = f"{self.project}_{name}"
                            if volume_name in existing:
                                labels = json.loads(self.run(["docker", "volume", "inspect", volume_name]))[0].get("Labels") or {}
                                require(labels.get("com.docker.compose.project") == self.project and
                                        labels.get("com.docker.compose.volume") == name,
                                        "New mount name is already used by another volume.")
                        self.add_file_volumes = True
                    elif reconciled_ai_provider_routing(paths, before, after, self.api_env):
                        reviewed_change = "ai-provider-routing-with-openai-still-active"
                    elif reconciled_voice_switches(paths, before, after, self.api_env):
                        reviewed_change = "voice-switches-on-by-default-and-unset"
                    elif reconciled_github_token(paths, before, after, self.api_env):
                        reviewed_change = "github-token-passthrough-to-api"
                    elif reconciled_tts_placeholder(paths, before, after, self.api_env):
                        reviewed_change = "tts-address-default-made-neutral-with-own-address-set"
                    else:
                        settings = self.source / "backend/src/Aegis.Api/appsettings.json"
                        if settings.is_file() and reconciled_web_search_defaults(
                                paths, before, after, self.api_env, json.loads(settings.read_text())):
                            reviewed_change = "web-search-app-defaults-and-existing-model-defaults"
                require(reviewed_change, "Compose changes require reconciliation with the real installation before image publication.")
                save(self.op / "compose-reconciliation.json", {
                    "reviewedChange": reviewed_change,
                    "runtimeReasoningEffort": self.api_env["AEGIS_CHAT_REASONING_EFFORT"],
                    "previousBackendCommit": previous_sha, "sourceCommit": plan["sha"]})
        checks = self.gh(f"commits/{plan['sha']}/check-runs?per_page=100")
        save(self.op / "existing-checks.json", [{k: c[k] for k in ("name", "status", "conclusion", "head_sha")}
                                               for c in checks["check_runs"]])
        # An explicit development publication does not require release acceptance.
        # The required INTEGRATION result deliberately fails on draft PRs; it is
        # evidence for merging main, not authorization for private publication.
        # The implementing agent runs pertinent tests before commit and dispatch.
        # This command checks deployment integrity without repeating whole suites.
        for c in (self.api, self.pwa, self.pg, *self.others):
            require(c["State"]["Running"], "Existing private service is not running.")
        self.validate(plan, initial=True)

    def prepare(self, plan):
        for component in ("backend", "pwa"):
            if component not in plan["components"]:
                continue
            previous = self.api if component == "backend" else self.pwa
            # Retain the old digest even if a forced rebuild replaces its tag.
            self.run(["docker", "image", "tag", previous["Image"],
                      "aegis-dev-recovery:" + self.op.name.lower() + "-" + component])
            tag = "aegis-dev-" + component + ":" + plan["sha"]
            if component == "backend":
                context, dockerfile = self.source / "backend", self.source / "backend/Dockerfile"
            else:
                context, dockerfile = self.source, self.source / "frontend/aegis-pwa/Dockerfile"
            self.run(["docker", "build", "--label", REVISION + "=" + plan["sha"], "-t", tag, "-f", dockerfile, context])
            self.images[component] = self.inspect(tag)["Id"]
        self.recovery_proved = not plan["pending"]

    def start_disposable(self, args):
        # Register the exact container (and its anonymous volumes) before start can fail.
        container_id = self.run(["docker", "create", *args]).strip()
        self.disposable.append(container_id)
        self.run(["docker", "start", container_id])

    def test_db(self):
        if self.network:
            return
        network = "aegis-publish-test-" + self.op.name.lower()
        self.db = network + "-pg"
        # Large originals can outgrow a RAM-backed recovery database, including its WAL.
        size = int(self.sql("SELECT pg_database_size(current_database());"))
        storage = (["--tmpfs", "/var/lib/postgresql/data:rw,nosuid,size=1g"] if size <= 256 * 1024 * 1024
                   else ["--volume", "/var/lib/postgresql/data"])
        self.run(["docker", "network", "create", "--internal", network])
        self.network = network
        self.start_disposable(["--name", self.db, "--network", self.network, *storage,
                               "-e", "POSTGRES_USER=test", "-e", "POSTGRES_PASSWORD=disposable_only",
                               "-e", "POSTGRES_DB=aegis_operation_test", self.pg["Image"]])
        for _ in range(60):
            try:
                # The entrypoint's temporary initializer accepts Unix sockets
                # before shutting down. TCP opens only on the final server.
                self.run(["docker", "exec", self.db, "pg_isready", "-h", "127.0.0.1", "-U", "test"])
                return
            except Blocked:
                time.sleep(1)
        raise Blocked("Disposable PostgreSQL did not become ready.")

    def admin(self, image, *, rehearsal=False):
        if rehearsal:
            args = ["docker", "run", "--rm", "--network", self.network, "-e",
                    "ConnectionStrings__AegisDatabase=Host=" + self.db + ";Database=recovery;Username=test;Password=disposable_only",
                    "--entrypoint", "dotnet", image, "/app/node-admin/Aegis.NodeAdmin.dll", "migrate"]
        else:
            args = [*self.ndc, "run", "--rm", "--no-deps", "--entrypoint", "dotnet", "aegis-api",
                    "/app/node-admin/Aegis.NodeAdmin.dll", "migrate"]
        self.run(args)

    def inventory(self, *, rehearsal=False, columns=None):
        kw = dict(container=self.db, database="recovery", user="test") if rehearsal else {}
        if columns is None:
            rows = self.sql("SELECT table_name, column_name FROM information_schema.columns WHERE table_schema='public' ORDER BY table_name, ordinal_position;", **kw)
            columns = {}
            for row in rows.splitlines():
                table, column = row.split("|")
                columns.setdefault(table, []).append(column)
        result = {}
        quote = lambda s: '"' + s.replace('"', '""') + '"'
        for table, names in columns.items():
            selected = ",".join(map(quote, names))
            # Stream only hashes/counts from PG; never export personal rows to logs.
            result[table] = self.sql(f"SELECT count(*),md5(COALESCE(string_agg(h,'' ORDER BY h),'')) FROM (SELECT md5(row({selected})::text) h FROM {quote(table)}) s;", **kw)
        return {"columns": columns, "rows": result}

    def backup_and_rehearse(self, plan):
        self.test_db()
        # Stop only the writer. The web gateway stays available; no DB or vector/graph restart.
        self.writers_stopped = True
        self.run([*self.fdc, "stop", "--timeout", "30", "aegis-api"])
        self.before = self.inventory()
        backup = self.op / "backup"
        backup.mkdir(mode=0o700)
        with (backup / "postgres.dump").open("wb") as output:
            self.run(["docker", "exec", self.pg["Id"], "sh", "-ec",
                      'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc'], output=output)
        with (backup / "keys.tar.gz").open("wb") as output:
            self.run(["docker", "run", "--rm", "--network", "none", "--volumes-from", self.api["Id"] + ":ro",
                      "--entrypoint", "tar", self.api["Image"], "-C", "/root/.aspnet", "-czf", "-", "DataProtection-Keys"], output=output)
        with tarfile.open(backup / "keys.tar.gz") as archive:
            require(any(x.isfile() for x in archive), "Data Protection backup is empty.")
        # Full resolved config (including connection/provider credentials) was
        # saved privately above. Copy mounted FCM credentials without displaying.
        import shutil
        for mount in self.api["Mounts"]:
            if mount["Destination"] == "/run/aegis-fcm":
                shutil.copytree(mount["Source"], backup / "fcm", dirs_exist_ok=True)
        self.run(["docker", "exec", self.db, "createdb", "-U", "test", "recovery"])
        with (backup / "postgres.dump").open("rb") as dump:
            self.run(["docker", "exec", "-i", self.db, "pg_restore", "--exit-on-error", "--no-owner", "--no-privileges", "-U", "test", "-d", "recovery"],
                     stdin=dump)
        require(self.inventory(rehearsal=True) == self.before, "Backup restore differs from production.")
        self.admin(self.images["backend"], rehearsal=True)
        self.admin(self.images["backend"], rehearsal=True)  # idempotence
        # Old migrator must accept the expanded schema too; never calls Down.
        self.admin(self.api["Image"], rehearsal=True)
        after = self.inventory(rehearsal=True, columns=self.before["columns"])
        require(all(after["rows"][t] == v for t, v in self.before["rows"].items() if t != "__EFMigrationsHistory"),
                "Rehearsal changed historical fields; publication blocked.")
        self.rehearse_previous_api()
        self.recovery_proved = True
        self.backup_result = dict(restored=True, historicalTables=len(self.before["rows"]) - 1,
                                  sha256=sha256(backup / "postgres.dump"), previousMigratorCompatible=True,
                                  previousApiReadContract=True)
        save(self.op / "backup-result.json", self.backup_result)

    def rehearse_previous_api(self):
        name = self.network + "-previous-api"
        # Only the disposable restored database is reachable. No production
        # environment, FCM file, identity/keyring volume or published host port.
        self.start_disposable(["--name", name, "--network", self.network,
                               "-e", "ASPNETCORE_ENVIRONMENT=Production", "-e", "ASPNETCORE_URLS=http://+:8090",
                               "-e", "ConnectionStrings__AegisDatabase=Host=" + self.db + ";Database=recovery;Username=test;Password=disposable_only",
                               "-e", "AEGIS_MEMORY_SEMANTIC_ENABLED=false", "-e", "AEGIS_MEMORY_GRAPH_ENABLED=false",
                               "-e", "AEGIS_MEMORY_AUTOMATIC_WRITES_ENABLED=false", "--entrypoint", "dotnet", self.api["Image"], "/app/Aegis.Api.dll"])
        address = self.inspect(name)["NetworkSettings"]["Networks"][self.network]["IPAddress"]
        for attempt in range(45):
            try:
                for path in ("/api/health", "/api/chat/conversations"):
                    with urllib.request.urlopen("http://" + address + ":8090" + path, timeout=3) as response:
                        require(response.status == 200 and isinstance(json.load(response), (dict, list)),
                                "Previous API cannot read the expanded schema.")
                return
            except Exception:
                time.sleep(1)
        raise Blocked("Previous API failed recovery rehearsal against migrated disposable backup.")

    def unchanged(self, plan):
        for original in (self.api, self.pwa, self.pg, *self.others):
            now = self.inspect(original["Name"].lstrip("/"))
            require(now["Id"] == original["Id"] and now["Image"] == original["Image"], "Deployment changed concurrently.")
        # Detect local operator/Compose edits too, before any application writes.
        require(json.loads(self.run([*self.dc, "config", "--format", "json"])) ==
                json.loads((self.op / "compose-before.private.json").read_text()), "Compose changed during publication.")
        require(self.gh("contents/latest.json?ref=aegis-distribution")["sha"] == self.feed_blob,
                "Recommended feed changed concurrently; inspect and rerun.")

    def deploy(self, plan):
        config = json.loads(json.dumps(self.config))
        if getattr(self, "add_file_volumes", False):
            add_file_mounts(config, self.project)
        for component, image in self.images.items():
            service = "aegis-api" if component == "backend" else "aegis-pwa"
            config["services"][service]["image"] = image
            config["services"][service].setdefault("labels", {})[REVISION] = plan["sha"]
        if "backend" in self.images:
            config, env_updates = apply_reviewed_env_updates(config)
            # The Compose project directory is an old publication's folder. The owner keeps .env in the main checkout.
            checkout = Path(self.run(["git", "rev-parse", "--path-format=absolute", "--git-common-dir"]).strip()).parent
            config, token_update = apply_owner_github_token(config, checkout / ".env")
            env_updates += token_update
            if env_updates:
                save(self.op / "env-updates.json", env_updates)
        candidate = self.op / "deployment.compose.private.json"
        save(candidate, config)
        self.ndc = ["docker", "compose", "--project-directory", str(self.deploy_root), "-p", self.project, "-f", str(candidate)]
        if plan["pending"]:
            self.migration_attempted = True
            self.admin(self.images["backend"])
            after = self.inventory(columns=self.before["columns"])
            require(all(after["rows"][t] == v for t, v in self.before["rows"].items() if t != "__EFMigrationsHistory"),
                    "Production historical data changed unexpectedly; inspect backup.")
        for component in ("backend", "pwa"):
            if component in self.images:
                self.run([*self.ndc, "up", "-d", "--no-deps", "--no-build", "aegis-api" if component == "backend" else "aegis-pwa"])
        self.writers_stopped = False
        # A new gateway resolves the upstream at startup. Reload only an existing
        # nginx after an API replacement; compose up can precede its PID file.
        if "backend" in self.images and "pwa" not in self.images:
            self.run(["docker", "exec", "aegis-pwa", "nginx", "-s", "reload"])

    def http(self, path):
        with urllib.request.urlopen(self.url + path, timeout=10) as response:
            return response.status, response.headers, response.read()

    def wait_health(self):
        for _ in range(45):
            try:
                status, _, body = self.http("/api/health")
                if status == 200 and json.loads(body).get("status") == "ok":
                    return
            except Exception:
                pass
            time.sleep(1)
        raise Blocked("Real private HTTPS API failed health checks.")

    def validate(self, plan, initial=False):
        self.wait_health()
        port = self.api["NetworkSettings"]["Ports"]["8090/tcp"][0]["HostPort"]
        with urllib.request.urlopen("http://127.0.0.1:" + port + "/api/health", timeout=5) as response:
            require(response.status == 200 and json.load(response).get("status") == "ok", "Direct API health failed.")
        for old in (self.pg, *self.others):
            require(self.inspect(old["Name"].lstrip("/"))["Id"] == old["Id"], "Persistent service was recreated.")
        for service, old, component in (("aegis-api", self.api, "backend"), ("aegis-pwa", self.pwa, "pwa")):
            current = self.inspect(service)
            expected = old["Image"] if initial else self.images.get(component, old["Image"])
            require(current["State"]["Running"] and current["Image"] == expected, "Running image differs from selected image.")
            validate_mounts(old, current, self.project, not initial and component == "backend" and
                            getattr(self, "add_file_volumes", False))
            if not initial and component in self.images:
                require(current["Config"]["Labels"].get(REVISION) == plan["sha"], "Running SHA differs from candidate.")
        is_gateway = self.validate_gateway(initial)
        # Read-only normal API contract; no reminder creation or synthetic push.
        for path in ("/api/chat/conversations",):
            status, _, body = self.http(path)
            require(status == 200 and isinstance(json.loads(body), (list, dict)), "Installed client API contract failed.")
        if not initial:
            self.health = {"https": True, "serviceWorker": True, "gateway": is_gateway, "clientApiV1": True}
            if "backend" in plan["components"] and not getattr(self, "workers_checked", False):
                worker_source = self.source / "backend/src/Aegis.Infrastructure/Proactivity/ReminderInterventionWorker.cs"
                if worker_source.exists():
                    self.verify_proactivity_workers()
                self.workers_checked = True
            if getattr(self, "worker_evidence", None):
                self.health["workers"] = self.worker_evidence

    def validate_gateway(self, initial=False):
        # Validate the actual public gateway, including the same Google OAuth
        # result routes used by installed nodes. The initial/recovery image
        # may still be the old PWA during the migration; do not require new
        # gateway markers in it, nor invalidate the old rollback path.
        status, index_headers, index = self.http("/")
        require(status == 200 and "text/html" in index_headers.get("Content-Type", "") and len(index) > 100,
                "Web gateway root is unavailable.")
        for result in ("connected", "connect_failed"):
            callback_status, callback_headers, body = self.http("/?email=" + result)
            require(callback_status == 200 and "text/html" in callback_headers.get("Content-Type", "") and body == index,
                    "Web gateway OAuth result route differs from its root page.")
        marker = b'name="aegis-deployment" content="native-gateway"'
        manifest = self.source / "frontend/aegis-pwa/package.json"
        gateway_expected = not initial and manifest.is_file() and json.loads(manifest.read_text()).get("name") == "aegis-web-gateway"
        is_gateway = marker in index
        require(not gateway_expected or is_gateway, "Expected the retired-PWA native download gateway.")
        if is_gateway:
            require("no-store" in index_headers.get("Cache-Control", "") or "no-cache" in index_headers.get("Cache-Control", ""),
                    "Native gateway cache policy is unsafe.")
            # urllib raises for HTTP 410, which is the deliberate permanent
            # retirement of the old installable PWA manifest (not an outage).
            try:
                manifest_status, _, _ = self.http("/manifest.webmanifest")
            except urllib.error.HTTPError as error:
                manifest_status = error.code
                error.close()
            require(manifest_status == 410, "Legacy installable manifest was not retired.")
        public_files = [("index.html", index)]
        # The old production build only guarantees sw.js. Once it is replaced,
        # either historical worker URL must serve the retirement implementation.
        for path in (("sw.js", "dev-sw.js") if is_gateway else ("sw.js",)):
            worker_status, worker_headers, worker = self.http("/" + path)
            require(worker_status == 200 and "javascript" in worker_headers.get("Content-Type", "") and len(worker) > 100,
                    "Legacy worker retirement endpoint is unavailable: " + path)
            require("no-cache" in worker_headers.get("Cache-Control", "") or "no-store" in worker_headers.get("Cache-Control", ""),
                    "Worker cache policy is unsafe: " + path)
            public_files.append((path, worker))
        if is_gateway:
            require(public_files[-1][1] == public_files[-2][1], "Legacy worker URLs serve different retirement code.")
        for path, body in public_files:
            actual = self.run(["docker", "exec", "aegis-pwa", "sha256sum", "/usr/share/nginx/html/" + path]).split()[0]
            require(hashlib.sha256(body).hexdigest() == actual, "HTTPS gateway bytes differ from running image: " + path)
        return is_gateway

    def verify_proactivity_workers(self):
        registration = (self.source / "backend/src/Aegis.Infrastructure/DependencyInjection.cs").read_text()
        for worker in ("ReminderInterventionWorker", "ProactiveNotificationWorker"):
            require("." + worker + ">()" in registration, "Expected background worker is not registered: " + worker)
        query = """SELECT json_object_agg(relname, seq_scan + coalesce(idx_scan,0))
                   FROM pg_stat_user_tables WHERE relname IN ('reminder_interventions','proactive_notifications');"""
        before = json.loads(self.sql(query))
        require(before and len(before) == 2, "Proactivity schema is incomplete.")
        # Observe ordinary database polling, without inventing an incident,
        # touching a reminder or generating a proactive production message.
        for _ in range(45):
            time.sleep(1)
            after = json.loads(self.sql(query))
            if all(after.get(table, 0) > scans for table, scans in before.items()):
                self.worker_evidence = {"registered": True, "ordinaryDatabasePollingObserved": True}
                save(self.op / "worker-health.json", {"before": before, "after": after, **self.worker_evidence})
                return
        raise Blocked("Expected background polling was not observed; native promotion blocked.")

    def checkpoint(self, plan):
        state = {"sourceCommit": plan["sha"], "backend": self.identity(self.inspect("aegis-api")),
                 "pwa": self.identity(self.inspect("aegis-pwa")), "recommended": self.feed["version"],
                 "previousRecommended": plan["previousRecommended"], "migrations": plan["pending"],
                 "health": self.health, "compatibility": plan["compatibility"], "evidence": str(self.op)}
        state["migrationHistory"] = plan["appliedMigrations"] + plan["pending"]
        state["backup"] = getattr(self, "backup_result", None)
        state["previousEvidence"] = self.current.get("evidence")
        save(self.state / "current.json", state)

    def native(self, plan):
        # Main owns reservation, secret-free builds, isolated signatures and the
        # immutable feed update. This process finishes as soon as dispatch works.
        ledger = self.gh("contents/ledger.json?ref=aegis-distribution")
        import base64
        reservations = json.loads(base64.b64decode(ledger["content"]))["reservations"]
        line = json.loads((self.source / "apps/aegis-node/package.json").read_text())["version"].split("-")[0]
        events = [int(m[1]) for r in reservations if (m := re.fullmatch(re.escape(line) + r"-unstable\.(\d+)(?:\.rollback\.\d+)?", r["version"]))]
        # Early Fedora RPMs were distributed before the shared ledger covered
        # Fedora. Their tags outlive the pre-release pages and installed copies.
        fedora_tags = self.gh("git/matching-refs/tags/node-fedora-v")
        pattern = rf"refs/tags/node-fedora-v{re.escape(line)}-unstable\.([1-9]\d*)"
        events.extend(int(match[1]) for tag in fedora_tags if (match := re.fullmatch(pattern, tag["ref"])))
        number = max(max(events, default=0) + 1, plan.get("minimumPreviewNumber", 1))
        require(1 <= number <= MAX_PREVIEW_NUMBER, "Preview number exceeds the native version range.")
        version = line + "-unstable." + str(number)
        actual = json.loads((self.state / "current.json").read_text())
        require(actual["sourceCommit"] == plan["sha"] and actual["health"].get("clientApiV1"),
                "Prepare and validate the selected private API before native publication.")
        require(actual["compatibility"] == plan["compatibility"] == {"api": 1, "nodeData": 1},
                "Unknown API or Node persistence contract.")
        deployment = {"sourceCommit": plan["sha"], "backend": actual["backend"]["sha"],
                      "pwa": actual["pwa"]["sha"], "compatibility": actual["compatibility"]}
        require(all(re.fullmatch(r"[a-f0-9]{40}", deployment[c] or "") for c in ("backend", "pwa")),
                "Private deployment component commits must be verifiable.")
        runs_path = "actions/workflows/aegis-native-preview.yml/runs?event=workflow_dispatch&per_page=100"
        before = {r["id"] for r in self.gh(runs_path)["workflow_runs"]}
        self.gh("actions/workflows/aegis-native-preview.yml/dispatches", "POST", {"ref": "main", "inputs": {
            "sha": plan["sha"], "branch": plan["branch"], "version": version, "kind": "normal", "platform": "both",
            "compatibility_confirmed": "false", "publish_dev": "true", "deployment": json.dumps(deployment)}})
        publication = {"status": "requested", "version": version, "sha": plan["sha"],
                       "url": f"https://github.com/{REPOSITORY}/actions/workflows/aegis-native-preview.yml",
                       "deployment": deployment}
        save(self.op / "native-run.json", publication)
        # Dispatch has no response body. One best-effort lookup gives a direct
        # run link; listing delay/failure cannot revoke an accepted publication.
        try:
            matches = [r for r in self.gh(runs_path)["workflow_runs"]
                       if r["id"] not in before and version in r["display_title"] and plan["sha"] in r["display_title"]]
            if len(matches) == 1:
                publication.update(runId=matches[0]["id"], url=matches[0]["html_url"])
                save(self.op / "native-run.json", publication)
        except Blocked:
            pass
        print("Native publication requested: " + version + ". GitHub will finish independently. " + publication["url"], flush=True)
        return publication

    def recover(self, plan):
        require(not self.migration_attempted or self.recovery_proved, "Schema compatibility unproved; automatic image recovery blocked.")
        self.run([*self.fdc, "up", "-d", "--no-deps", "--no-build", "aegis-api", "aegis-pwa"])
        self.run(["docker", "exec", "aegis-pwa", "nginx", "-s", "reload"])
        self.wait_health()
        self.writers_stopped = False
        if (self.state / "current.json").exists():
            (self.state / "current.json").unlink()

    def cleanup(self):
        commands = [["docker", "rm", "-fv", container_id] for container_id in reversed(self.disposable)]
        if self.network:
            commands.append(["docker", "network", "rm", self.network])
        failures = []
        for command in commands:
            try:
                self.run(command)
            except (Blocked, OSError) as error:
                failures.append(str(error))
        if failures:
            raise Blocked("Rehearsal cleanup failed: " + "; ".join(failures))
        # Preserve pinned source and private evidence for diagnostics/recovery.


def main():
    os.umask(0o077)
    parser = argparse.ArgumentParser(description="Publish selected development code on the existing private Aegis host.")
    parser.add_argument("--ref", required=True, help="pushed branch or full commit SHA")
    parser.add_argument("--full", action="store_true", help="explicitly rebuild all components, allocating a native preview")
    parser.add_argument("--rebuild", action="append", choices=("backend", "pwa", "native"), default=[],
                        help="force a component rebuild; native allocates a preview")
    parser.add_argument("--minimum-preview-number", type=int, default=1,
                        help="use at least this number for the next unstable (1..65535)")
    parser.add_argument("--plan", action="store_true", help="inspect and print scope without builds/deploy/versions")
    args = parser.parse_args()
    if not 1 <= args.minimum_preview_number <= MAX_PREVIEW_NUMBER:
        parser.error("--minimum-preview-number must be between 1 and 65535")
    root = Path(__file__).resolve().parents[1]
    state = Path(os.environ.get("XDG_STATE_HOME", str(Path.home() / ".local/state"))) / "aegis/publish-dev"
    with locked(state):
        port = PrivateHost(root, state)
        plan = port.discover(args.ref, args.full, args.rebuild, args.minimum_preview_number)
        print(json.dumps(plan, indent=2), flush=True)
        if args.plan:
            return
        journal = publish(port, plan, {})
        journal["deployment"] = json.loads((state / "current.json").read_text())
        port.record(journal)


if __name__ == "__main__":
    try:
        main()
    except (Blocked, KeyboardInterrupt) as error:
        print("publish-dev blocked: " + str(error), file=sys.stderr)
        sys.exit(1)

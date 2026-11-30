#!/usr/bin/env bash
set -euo pipefail

if (( $# != 2 )); then
  printf 'Usage: %s VERSION OUTPUT_DIRECTORY\n' "$0" >&2
  exit 1
fi

version=$1
output_directory=$(realpath -m -- "$2")
repository=$(pwd -P)
node_directory="$repository/apps/aegis-node"
target=x86_64-unknown-linux-gnu
filename=Aegis-Fedora-x86_64.rpm

if [[ $(uname -s) != Linux || $(uname -m) != x86_64 ]]; then
  printf 'The Fedora RPM requires a native Linux x86_64 build.\n' >&2
  exit 1
fi
if [[ $version =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-unstable\.([1-9][0-9]*))?$ ]]; then
  package_version="${BASH_REMATCH[1]}.${BASH_REMATCH[2]}.${BASH_REMATCH[3]}"
  sequence=${BASH_REMATCH[5]}
  package_release=1
  if [[ -n $sequence ]]; then
    package_release="0.unstable.$sequence"
  fi
else
  printf 'Expected a canonical stable or unstable version, received %s.\n' "$version" >&2
  exit 1
fi

export CARGO_TARGET_DIR
CARGO_TARGET_DIR=$(realpath -m -- "${CARGO_TARGET_DIR:-$node_directory/src-tauri/target}")

# Candidate source is compiled without access to a package or updater key.
unset TAURI_SIGNING_RPM_KEY TAURI_SIGNING_RPM_KEY_PASSPHRASE
unset TAURI_SIGNING_PRIVATE_KEY TAURI_SIGNING_PRIVATE_KEY_PASSWORD

export AEGIS_SOURCE_COMMIT AEGIS_SOURCE_VERSION
AEGIS_SOURCE_COMMIT=${AEGIS_SOURCE_COMMIT:-$(git rev-parse HEAD)}
AEGIS_SOURCE_VERSION=${AEGIS_SOURCE_VERSION:-$(node --print 'require(process.argv[1]).version' "$node_directory/package.json")}

node --input-type=module - "$node_directory" "$version" <<'JS'
import { readFileSync, writeFileSync } from 'node:fs';
import { pathToFileURL } from 'node:url';

const [, , directory, version] = process.argv;
const path = `${directory}/package.json`;
const { allocateVersionCode, synchronize } = await import(pathToFileURL(`${directory}/scripts/version.mjs`));
// Synchronize source manifests for compilation without reserving an Android release.
const versionCode = allocateVersionCode(version);
const manifest = JSON.parse(readFileSync(path, 'utf8'));
manifest.version = version;
writeFileSync(path, `${JSON.stringify(manifest, null, 2)}\n`);
synchronize(true, { versionCode });
JS
npm ci --prefix "$repository/packages/aegis-client"
npm ci --prefix "$node_directory"

# The application embeds its full SemVer. RPM must keep the base version so a
# published preview sorts after 0.10.0-0.test.*, and below the stable release.
npm --prefix "$node_directory" run tauri -- build --ci --no-bundle --target "$target" -- --locked
configuration=$(printf '{"version":"%s","bundle":{"createUpdaterArtifacts":false,"linux":{"rpm":{"release":"%s"}}}}' \
  "$package_version" "$package_release")
npm --prefix "$node_directory" run tauri -- bundle --ci --no-sign --target "$target" --bundles rpm --config "$configuration"

shopt -s nullglob
packages=("$CARGO_TARGET_DIR/$target/release/bundle/rpm/"*-"$package_version"-"$package_release".x86_64.rpm)
if (( ${#packages[@]} != 1 )); then
  printf 'Expected exactly one RPM matching version %s and release %s.\n' "$package_version" "$package_release" >&2
  exit 1
fi

package=${packages[0]}
rpm --checksig "$package"
metadata=$(rpm -qp --queryformat '%{NAME} %{EPOCHNUM} %{VERSION} %{RELEASE} %{ARCH}' "$package")
if [[ $metadata != "aegis 0 $package_version $package_release x86_64" ]]; then
  printf 'Unexpected RPM metadata: %s\n' "$metadata" >&2
  exit 1
fi

mkdir -p -- "$output_directory"
cp -- "$package" "$output_directory/$filename"
(cd -- "$output_directory" && sha256sum -- "$filename" > SHA256SUMS)
printf 'Built %s\n' "$output_directory/$filename"

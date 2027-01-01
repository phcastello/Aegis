#!/usr/bin/env bash
# Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.
set -euo pipefail

repository=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)
node_directory="$repository/apps/aegis-node"
output_directory=$(realpath -m -- "${1:-$repository/artifacts/fedora-rpm}")
package_release=${AEGIS_RPM_TEST_RELEASE:-0.test}
target=x86_64-unknown-linux-gnu

if [[ $(uname -s) != Linux || $(uname -m) != x86_64 ]]; then
  printf 'The Fedora test RPM requires a native Linux x86_64 build.\n' >&2
  exit 1
fi
if [[ ! $package_release =~ ^0\.test(\.[0-9]+)*$ ]]; then
  printf 'AEGIS_RPM_TEST_RELEASE must be 0.test or 0.test followed by numeric components.\n' >&2
  exit 1
fi

export CARGO_TARGET_DIR
CARGO_TARGET_DIR=$(realpath -m -- "${CARGO_TARGET_DIR:-$node_directory/src-tauri/target}")
version=$(cd -- "$node_directory" && node --print "require('./package.json').version")
configuration=$(printf '{"bundle":{"createUpdaterArtifacts":false,"linux":{"rpm":{"release":"%s"}}}}' "$package_release")

# Test builds must never consume package or production updater signing keys.
unset TAURI_SIGNING_RPM_KEY TAURI_SIGNING_RPM_KEY_PASSPHRASE
unset TAURI_SIGNING_PRIVATE_KEY TAURI_SIGNING_PRIVATE_KEY_PASSWORD
npm --prefix "$node_directory" run tauri -- build --target "$target" --bundles rpm --config "$configuration" -- --locked

shopt -s nullglob
packages=("$CARGO_TARGET_DIR/$target/release/bundle/rpm/"*-"$version"-"$package_release".x86_64.rpm)
if (( ${#packages[@]} != 1 )); then
  printf 'Expected exactly one RPM matching version %s and release %s.\n' "$version" "$package_release" >&2
  exit 1
fi

package=${packages[0]}
rpm --checksig "$package"
metadata=$(rpm -qp --queryformat '%{NAME} %{VERSION} %{RELEASE} %{ARCH}' "$package")
if [[ $metadata != "aegis $version $package_release x86_64" ]]; then
  printf 'Unexpected RPM metadata: %s\n' "$metadata" >&2
  exit 1
fi

mkdir -p -- "$output_directory"
filename=${package##*/}
cp -- "$package" "$output_directory/$filename"
(cd -- "$output_directory" && sha256sum -- "$filename" > SHA256SUMS)
printf 'Built %s\n' "$output_directory/$filename"

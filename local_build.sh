#!/usr/bin/env bash
# Run cargo with the local sas-parser, sas-ui and xnb-rs checkouts instead of the pushed versions.
# Usage: ./local_build.sh [cargo arguments]   Without arguments it runs "build".
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
[ $# -gt 0 ] || set -- build

PATCHES=()
for crate in sas-parser:.. sas-ui:.. xnb-rs:../..; do
    name="${crate%%:*}"
    path="$(cd "${crate#*:}" && pwd)/$name"
    [ -f "$path/Cargo.toml" ] || { echo "$name was not found at $path" >&2; exit 1; }
    package="${name%-rs}"
    [ "$name" = xnb-rs ] || package="$name"
    PATCHES+=(--config "patch.\"https://github.com/xamionex/$name.git\".$package.path=\"$path\"")
done
cargo "${PATCHES[@]}" "$@"

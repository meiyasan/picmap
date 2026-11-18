#!/usr/bin/env bash
# Builds root-bridge against whichever ROOT is discovered, into a directory keyed by that ROOT's
# version, so two ROOT installs give two bridges side by side and switching ROOT never reuses a
# stale binary.
#
#   build.sh [--root-config /path/to/root-config] [--var /path/to/var] [--test]
#
# ROOT is found, in order: --root-config, $ROOTVIEW_ROOT_CONFIG, root-config on PATH,
# $ROOTSYS/bin/root-config. The Unity editor passes --root-config and --var explicitly because a
# Hub-launched editor inherits neither PATH additions nor ROOTSYS.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root_config="${ROOTVIEW_ROOT_CONFIG:-}"
var_dir="${ROOTVIEW_VAR:-}"
run_tests=0

while [[ $# -gt 0 ]]; do
  case "$1" in
    --root-config) root_config="$2"; shift 2 ;;
    --var)         var_dir="$2"; shift 2 ;;
    --test)        run_tests=1; shift ;;
    *) echo "build.sh: unknown argument $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$root_config" ]]; then
  if command -v root-config >/dev/null 2>&1; then
    root_config="$(command -v root-config)"
  elif [[ -n "${ROOTSYS:-}" && -x "$ROOTSYS/bin/root-config" ]]; then
    root_config="$ROOTSYS/bin/root-config"
  else
    echo "build.sh: no ROOT found. Put root-config on PATH, set ROOTSYS, or pass --root-config." >&2
    exit 3
  fi
fi

root_version="$("$root_config" --version | tr '/' '.')"
root_prefix="$("$root_config" --prefix)"

# Default output: <unity project>/var when the package is embedded in a project, else next to it.
if [[ -z "$var_dir" ]]; then
  project="$(cd "$here/../../.." && pwd)"
  if [[ -d "$project/ProjectSettings" ]]; then
    var_dir="$project/var"
  else
    var_dir="$here/var"
  fi
fi

build_dir="$var_dir/build/root-$root_version"
install_dir="$var_dir/install/root-$root_version"

generator=()
if command -v ninja >/dev/null 2>&1; then generator=(-G Ninja); fi

echo "build.sh: ROOT $root_version at $root_prefix"
echo "build.sh: building in $build_dir"
cmake -S "$here" -B "$build_dir" "${generator[@]}" \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_PREFIX_PATH="$root_prefix" \
  -DCMAKE_INSTALL_PREFIX="$install_dir" >&2
cmake --build "$build_dir" --parallel >&2
cmake --install "$build_dir" >&2

if [[ "$run_tests" -eq 1 ]]; then
  ctest --test-dir "$build_dir" --output-on-failure >&2
fi

# The one line on stdout: where the bridge is. Callers parse this.
echo "$install_dir/bin/root-bridge"

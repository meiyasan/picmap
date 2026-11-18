#!/usr/bin/env bash
# Builds g4-bridge against whichever Geant4 is discovered, into a directory keyed by that Geant4's
# version, so two installs give two bridges side by side.
#
#   build.sh [--geant4-config /path/to/geant4-config] [--var /path/to/var]
#
# Geant4 is found, in order: --geant4-config, $ROOTVIEW_GEANT4_CONFIG, geant4-config on PATH.
# It must have been built with GDML. A Geant4 from conda is built with the compilers of its own
# environment, which are used if they are there.
#
# Beside the executable a file g4-bridge.env is written: the data sets this Geant4 needs, as
# geant4-config names them, so that the bridge finds them when launched with no environment.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
g4_config="${ROOTVIEW_GEANT4_CONFIG:-}"
var_dir="${ROOTVIEW_VAR:-}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --geant4-config) g4_config="$2"; shift 2 ;;
    --var)           var_dir="$2"; shift 2 ;;
    *) echo "build.sh: unknown argument $1" >&2; exit 2 ;;
  esac
done

if [[ -z "$g4_config" ]]; then
  if command -v geant4-config >/dev/null 2>&1; then
    g4_config="$(command -v geant4-config)"
  else
    echo "build.sh: no Geant4 found. Put geant4-config on PATH or pass --geant4-config." >&2
    exit 3
  fi
fi

g4_version="$("$g4_config" --version)"
g4_prefix="$(cd "$("$g4_config" --prefix)" && pwd)"
if [[ "$("$g4_config" --has-feature gdml)" != "yes" ]]; then
  echo "build.sh: Geant4 $g4_version at $g4_prefix was built without GDML and cannot read a geometry file." >&2
  exit 4
fi

if [[ -z "$var_dir" ]]; then
  project="$(cd "$here/../../../.." && pwd)"
  if [[ -d "$project/ProjectSettings" ]]; then var_dir="$project/var"; else var_dir="$here/var"; fi
fi
build_dir="$var_dir/build/geant4-$g4_version"
install_dir="$var_dir/install/geant4-$g4_version"

# A Geant4 from conda: its own environment's tools and compilers, set up as activating it would.
if [[ -d "$g4_prefix/conda-meta" ]]; then
  echo "build.sh: Geant4 is in a conda environment; using that environment's compilers" >&2
  export CONDA_PREFIX="$g4_prefix"
  export PATH="$g4_prefix/bin:$PATH"
  set +u
  for script in "$g4_prefix"/etc/conda/activate.d/*.sh; do
    # shellcheck disable=SC1090
    [[ -f "$script" ]] && source "$script"
  done
  set -u
fi

generator=()
if command -v ninja >/dev/null 2>&1; then generator=(-G Ninja); fi

# What Geant4 depends on is looked for where Geant4 is before anywhere else: left to itself CMake
# pairs the environment's libexpat with the header of the older expat in the macOS SDK, and then
# refuses the pair for its version.
hints=()
if [[ -f "$g4_prefix/include/expat.h" ]]; then
  hints+=(-DEXPAT_ROOT="$g4_prefix" -DEXPAT_INCLUDE_DIR="$g4_prefix/include")
  for candidate in "$g4_prefix"/lib/libexpat.dylib "$g4_prefix"/lib/libexpat.so; do
    [[ -e "$candidate" ]] && hints+=(-DEXPAT_LIBRARY="$candidate")
  done
fi
[[ -f "$g4_prefix/include/zlib.h" ]] && hints+=(-DZLIB_ROOT="$g4_prefix")
[[ -d "$g4_prefix/include/freetype2" ]] && hints+=(-DFREETYPE_DIR="$g4_prefix" -DFreetype_ROOT="$g4_prefix")
# A conda environment is complete in itself: nothing is taken from Homebrew or /usr/local, where a
# library of the same name and another version would be found first and refused, or worse, used.
if [[ -d "$g4_prefix/conda-meta" ]]; then
  hints+=(-DCMAKE_IGNORE_PREFIX_PATH="/opt/homebrew;/usr/local")
fi

echo "build.sh: Geant4 $g4_version at $g4_prefix" >&2
echo "build.sh: building in $build_dir" >&2
cmake -S "$here" -B "$build_dir" "${generator[@]}" \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_PREFIX_PATH="$g4_prefix" \
  "${hints[@]}" \
  -DCMAKE_INSTALL_PREFIX="$install_dir" >&2
cmake --build "$build_dir" --parallel >&2
cmake --install "$build_dir" >&2

# The data sets: "ENVVAR=path", one a line. geant4-config says which variables there are; where
# each data set is comes from the environment if it says (a conda environment's activation does,
# and keeps them under other directory names than geant4-config reports), else from geant4-config.
env_file="$install_dir/bin/g4-bridge.env"
: > "$env_file"
missing=0
while read -r name variable path; do
  [[ -z "$variable" ]] && continue
  set +u
  value="${!variable}"
  set -u
  if [[ -n "$value" && -d "$value" ]]; then
    echo "$variable=$value" >> "$env_file"
  elif [[ -d "$path" ]]; then
    echo "$variable=$path" >> "$env_file"
  else
    echo "build.sh: data set $name ($variable) was not found at $path" >&2
    missing=$((missing + 1))
  fi
done < <("$g4_config" --datasets)
echo "build.sh: $(wc -l < "$env_file" | tr -d ' ') data sets found, $missing missing" >&2

echo "$install_dir/bin/g4-bridge"

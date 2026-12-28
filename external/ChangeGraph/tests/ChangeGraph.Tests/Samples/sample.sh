#!/usr/bin/env bash
# Deploy script
set -euo pipefail

VERSION="1.0"
export TARGET=${TARGET:-prod}
readonly MAX=10

# Print usage.
usage() {
  echo "usage: $0 [env] { not a block"
  echo "args: $# ${#VERSION}"
}

function build {
  local dir=$1
  cat <<EOF2
  generated { config }
EOF2
  if [ -n "$dir" ]; then
    make -C "$dir"
  fi
}

deploy() {
  case "$1" in
    prod) echo prod ;;
    *) echo other ;;
  esac
}

main() {
  usage
  build "$@"
}

main "$@"

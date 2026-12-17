#!/usr/bin/env bash
set -euo pipefail

usage() {
  echo "Usage: scripts/build-node-image.sh [--platform linux/amd64|linux/arm64] [--tag <name>]" >&2
  exit 2
}

platform=""
tag="kubelab/node:dev"
while [[ $# -gt 0 ]]; do
  case "$1" in
    --platform) [[ $# -ge 2 ]] || usage; platform=$2; shift 2 ;;
    --tag) [[ $# -ge 2 ]] || usage; tag=$2; shift 2 ;;
    *) usage ;;
  esac
done

root=$(cd "$(dirname "$0")/.." && pwd)
args=(--tag "$tag" --load)
if [[ -n $platform ]]; then
  args+=(--platform "$platform")
fi

docker buildx build "${args[@]}" "$root/images/node"

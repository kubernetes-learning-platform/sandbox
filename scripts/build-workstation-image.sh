#!/usr/bin/env bash
set -euo pipefail

usage() {
  echo "Usage: scripts/build-workstation-image.sh [--platform linux/amd64|linux/arm64] [--tag <name>] [--version <X.Y.Z>]" >&2
  exit 2
}

platform=""
tag="kubelab/workstation:dev"
version=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --platform) [[ $# -ge 2 ]] || usage; platform=$2; shift 2 ;;
    --tag) [[ $# -ge 2 ]] || usage; tag=$2; shift 2 ;;
    --version) [[ $# -ge 2 ]] || usage; version=$2; shift 2 ;;
    *) usage ;;
  esac
done

if [[ -z ${GITHUB_PACKAGES_TOKEN:-} ]]; then
  echo "Set GITHUB_PACKAGES_TOKEN first, as the README's Packages section shows." >&2
  exit 2
fi

root=$(cd "$(dirname "$0")/.." && pwd)
args=(--tag "$tag" --load --file "$root/images/workstation/Dockerfile" --secret "id=github-packages-token,env=GITHUB_PACKAGES_TOKEN")
if [[ -n $platform ]]; then
  args+=(--platform "$platform")
fi
if [[ -n $version ]]; then
  args+=(--build-arg "VERSION=$version")
fi

docker buildx build "${args[@]}" "$root"

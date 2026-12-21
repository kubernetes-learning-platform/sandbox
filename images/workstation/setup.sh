#!/usr/bin/env bash
set -euo pipefail

kubectl_version=v1.37.4
files=$(cd "$(dirname "$0")/files" && pwd)

arch=$(dpkg --print-architecture)
case "$arch" in
  amd64) kubectl_sha256=dbb78632a3ce9f64c5dbe98bf4200d3063ef67f806745cdf95caf0e1497f4ca8 ;;
  arm64) kubectl_sha256=266da77a984d697e61062c7e37ddfee81b95804913ea7e564a9188a04784d871 ;;
  *) echo "No kubectl for $arch" >&2; exit 1 ;;
esac

export DEBIAN_FRONTEND=noninteractive
apt-get update
apt-get install -y --no-install-recommends \
  bash-completion ca-certificates curl dbus iproute2 less libpam-systemd nano openssh-client sudo systemd systemd-sysv
rm -rf /var/lib/apt/lists/*

kubectl=$(mktemp)
curl -fsSL --retry 3 -o "$kubectl" "https://dl.k8s.io/release/$kubectl_version/bin/linux/$arch/kubectl"
echo "$kubectl_sha256  $kubectl" | sha256sum -c -
install -m 0755 "$kubectl" /usr/local/bin/kubectl
rm -f "$kubectl"
kubectl completion bash > /usr/share/bash-completion/completions/kubectl

useradd --create-home --shell /bin/bash --uid 1000 learner
useradd --create-home --shell /bin/bash --uid 1001 harness

install -d -m 0755 /etc/kubelab /etc/kubelab/ssh /etc/kubernetes-learning
install -D -m 0644 "$files/ssh.conf" /etc/ssh/ssh_config.d/kubelab.conf
install -D -m 0440 "$files/learner-shell.sudoers" /etc/sudoers.d/learner-shell
visudo --check --quiet
install -D -m 0644 "$files/learner.slice.conf" /etc/systemd/system/user-1000.slice.d/kubelab.conf
install -m 0644 "$files/harness.service" "$files/kubeconfig@.service" /etc/systemd/system/
install -D -m 0755 "$files/fetch-kubeconfig" /usr/local/libexec/kubelab/fetch-kubeconfig

systemctl enable harness.service kubeconfig@learner.service kubeconfig@harness.service

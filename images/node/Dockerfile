# syntax=docker/dockerfile:1
FROM ubuntu:24.04@sha256:b70dd3c4c01054b2d52f59986b17a9b070612a0a8eee1bc8a8dde885bd120e18 AS k3s

ARG TARGETARCH
ARG K3S_VERSION=v1.37.4+k3s1
ARG K3S_SHA256_AMD64=ad6b0a993104a25431e33689048daa021c446e0dbe084da22ab3efe4cea65107
ARG K3S_SHA256_ARM64=01b36617b995c4f796072a711c52eb82631cb7340e0de07884b80ff6125118f0
ARG K3S_IMAGES_SHA256_AMD64=9bd1081c012605c23abab108706f6b6e6a21901018c7525ae189893dbfe7dc08
ARG K3S_IMAGES_SHA256_ARM64=4aa44e292d7f1cc3b55d9f1973dee4112302915a43f65c336ed9ae3ca021120a

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends ca-certificates curl \
 && rm -rf /var/lib/apt/lists/*

WORKDIR /k3s
RUN set -eu; \
    case "$TARGETARCH" in \
      amd64) binary=k3s; binary_sha256=$K3S_SHA256_AMD64; images_sha256=$K3S_IMAGES_SHA256_AMD64 ;; \
      arm64) binary=k3s-arm64; binary_sha256=$K3S_SHA256_ARM64; images_sha256=$K3S_IMAGES_SHA256_ARM64 ;; \
      *) echo "No k3s for $TARGETARCH" >&2; exit 1 ;; \
    esac; \
    base="https://github.com/k3s-io/k3s/releases/download/$(printf '%s' "$K3S_VERSION" | sed 's/+/%2B/')"; \
    curl -fsSL --retry 3 -o k3s "$base/$binary"; \
    curl -fsSL --retry 3 -o k3s-airgap-images.tar.zst "$base/k3s-airgap-images-$TARGETARCH.tar.zst"; \
    printf '%s  k3s\n%s  k3s-airgap-images.tar.zst\n' "$binary_sha256" "$images_sha256" | sha256sum -c -; \
    chmod 0755 k3s

FROM ubuntu:24.04@sha256:b70dd3c4c01054b2d52f59986b17a9b070612a0a8eee1bc8a8dde885bd120e18

ENV container=docker

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      dbus iproute2 iptables openssh-server sudo systemd systemd-sysv \
 && rm -rf /var/lib/apt/lists/* /etc/ssh/ssh_host_* \
 && userdel --remove ubuntu \
 && useradd --create-home --shell /bin/bash --uid 1000 learner \
 && useradd --create-home --shell /bin/bash --uid 1001 harness \
 && systemctl mask \
      console-getty.service getty.target kmod-static-nodes.service \
      sys-kernel-config.mount sys-kernel-debug.mount sys-kernel-tracing.mount \
      systemd-modules-load.service systemd-udevd.service \
      systemd-udevd-control.socket systemd-udevd-kernel.socket \
 && systemctl disable ssh.socket \
 && systemctl enable ssh.service

COPY --from=k3s /k3s/k3s /usr/local/bin/k3s
COPY --from=k3s /k3s/k3s-airgap-images.tar.zst /opt/kubelab/k3s-airgap-images.tar.zst
COPY --chmod=0644 files/k3s.service files/k3s-agent.service /etc/systemd/system/
COPY --chmod=0644 files/ssh-host-keys.conf /etc/systemd/system/ssh.service.d/kubelab.conf
COPY --chmod=0644 files/sshd.conf /etc/ssh/sshd_config.d/kubelab.conf
COPY --chmod=0440 files/sudoers /etc/sudoers.d/kubelab

RUN systemctl enable k3s.service k3s-agent.service

STOPSIGNAL SIGRTMIN+3
CMD ["/sbin/init"]

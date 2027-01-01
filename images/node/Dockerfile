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

FROM ubuntu:24.04@sha256:b70dd3c4c01054b2d52f59986b17a9b070612a0a8eee1bc8a8dde885bd120e18 AS images

ARG TARGETARCH
ARG NGINX_1_30=sha256:3365b0811db5367912f2591c660ec6b4ec3795f3a9e02f675104d1bd25bbb652
ARG NGINX_1_31=sha256:d7651a0bea498cc758e97b83fd83bfd43971169f4a5ef8009ccda1cec48813e7
ARG BUSYBOX_1_38=sha256:850f8d5ddea5167d5818f023fbbf809d9dcffc9d3c844e597e26b27b401ab7d5

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends ca-certificates jq skopeo zstd \
 && rm -rf /var/lib/apt/lists/*

COPY --from=k3s /k3s/k3s-airgap-images.tar.zst /k3s/
COPY files/kubelab-traefik.yaml /k3s/
RUN set -eu; \
    zstd -dq --rm /k3s/k3s-airgap-images.tar.zst; \
    tar -xOf /k3s/k3s-airgap-images.tar manifest.json | jq -r '.[].RepoTags[]' | grep -v klipper-helm > /k3s/images; \
    grep -qxF "$(sed -nE 's/^ +image: //p' /k3s/kubelab-traefik.yaml)" /k3s/images \
      || { echo "kubelab-traefik.yaml needs the Traefik version that comes with k3s:" >&2; grep traefik /k3s/images >&2; exit 1; }; \
    while read -r image; do \
      skopeo copy --quiet --insecure-policy "docker-archive:/k3s/k3s-airgap-images.tar:$image" "oci:/images:docker.io/$image"; \
    done < /k3s/images

RUN set -eu; \
    add() { \
      skopeo copy --quiet --insecure-policy --retry-times 3 --override-os linux --override-arch "$TARGETARCH" \
        "docker://docker.io/library/$1@$3" "oci:/images:docker.io/library/$1:$2"; \
    }; \
    add nginx 1.30 "$NGINX_1_30"; \
    add nginx 1.31 "$NGINX_1_31"; \
    add nginx latest "$NGINX_1_31"; \
    add busybox 1.38 "$BUSYBOX_1_38"; \
    add busybox latest "$BUSYBOX_1_38"; \
    tar -C /images -cf /images.tar .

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
COPY --from=images /images.tar /opt/kubelab/images.tar
COPY --chmod=0644 files/kubelab-local-images.yaml files/kubelab-traefik.yaml /opt/kubelab/manifests/
COPY --chmod=0644 files/k3s.service files/k3s-agent.service /etc/systemd/system/
COPY --chmod=0644 files/ssh-host-keys.conf /etc/systemd/system/ssh.service.d/kubelab.conf
COPY --chmod=0644 files/sshd.conf /etc/ssh/sshd_config.d/kubelab.conf
COPY --chmod=0440 files/sudoers /etc/sudoers.d/kubelab

RUN systemctl enable k3s.service k3s-agent.service

STOPSIGNAL SIGRTMIN+3
CMD ["/sbin/init"]

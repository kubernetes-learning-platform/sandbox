# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:10.0-noble-aot AS harness

ARG VERSION=0.0.0-dev

WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props nuget.config .editorconfig ./
COPY src/Shared/ src/Shared/
COPY src/KubernetesLearning.Harness/ src/KubernetesLearning.Harness/
RUN --mount=type=secret,id=github-packages-token,env=GITHUB_PACKAGES_TOKEN \
    dotnet publish src/KubernetesLearning.Harness --configuration Release --use-current-runtime \
      -p:Version="$VERSION" --output /out

FROM ubuntu:24.04@sha256:b70dd3c4c01054b2d52f59986b17a9b070612a0a8eee1bc8a8dde885bd120e18

ENV container=docker

RUN --mount=type=bind,source=images/workstation,target=/setup \
    userdel --remove ubuntu \
 && /setup/setup.sh \
 && systemctl mask \
      console-getty.service getty.target kmod-static-nodes.service \
      sys-kernel-config.mount sys-kernel-debug.mount sys-kernel-tracing.mount \
      systemd-modules-load.service systemd-udevd.service \
      systemd-udevd-control.socket systemd-udevd-kernel.socket

COPY --from=harness /out/harness /usr/local/bin/harness

STOPSIGNAL SIGRTMIN+3
CMD ["/sbin/init"]

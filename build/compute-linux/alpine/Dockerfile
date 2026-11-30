# syntax=docker/dockerfile:1
FROM ubuntu:24.04@sha256:561618e2c15bf2397621dd04f96926663a3b5616c189cf7e38db7e82f5c538ea AS disk-tools
# Microsoft UEFI CA trusts this signed boot chain. The installed guest userspace is Alpine.
RUN apt-get update -o Acquire::Retries=3 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
    linux-image-virtual initramfs-tools busybox-initramfs shim-signed grub-efi-amd64-signed \
    dosfstools e2fsprogs mtools gdisk qemu-utils sbsigntool zstd
RUN printf '%s\n' hv_vmbus hv_storvsc hv_sock ext4 >> /etc/initramfs-tools/modules && \
    update-initramfs -u -k all

FROM mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine@sha256:52a2a345be27cc05c35f20bdcb4fa7cdfe9dac0ee7d8b8cd9114d2a44a96b7f5 AS alpine
RUN apk add --no-cache alpine-base openrc python3 bash coreutils docker docker-openrc kmod e2fsprogs && \
    mkdir -p /var/lib/csweet-compute/work /etc/csweet /etc/network && \
    ln -s /bin/cat /usr/bin/cat && test -x /usr/bin/cat && \
    printf '%s\n' 'auto lo' 'iface lo inet loopback' >/etc/network/interfaces && \
    ifquery lo >/dev/null && \
    printf '%s\n' 'rc_cgroup_mode="unified"' >> /etc/rc.conf && \
    printf '%s\n' 'LABEL=CSWEETROOT / ext4 defaults 0 1' > /etc/fstab && \
    for service in devfs procfs sysfs; do rc-update add "$service" sysinit; done && \
    for service in modules bootmisc localmount cgroups; do rc-update add "$service" boot; done && \
    rc-update add docker default && passwd -l root
COPY --from=guest / /opt/csweet/compute-guest/
COPY --chmod=0755 supervise-command.py /opt/csweet/compute-guest/
COPY --chmod=0755 csweet-compute.init /etc/init.d/csweet-compute
RUN chmod 0755 /opt/csweet/compute-guest/CSweet.Compute.Guest && rc-update add csweet-compute default

FROM disk-tools AS disk
COPY --from=alpine / /guest/
COPY --from=workloads / /guest/var/lib/csweet-image/
COPY make-disk.sh /tmp/make-disk.sh
RUN bash /tmp/make-disk.sh

FROM scratch
COPY --from=disk /output/alpine-compute.vhdx /

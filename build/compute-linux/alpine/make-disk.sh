#!/usr/bin/env bash
# This build stage creates regular files. It never mounts a host disk or uses a loop device.
set -euo pipefail
shopt -s nullglob
kernels=(/boot/vmlinuz-*)
[[ ${#kernels[@]} == 1 ]]
kernel=${kernels[0]#/boot/vmlinuz-}
shim=/usr/lib/shim/shimx64.efi.signed.latest
grub=/usr/lib/grub/x86_64-efi-signed/grubx64.efi.signed
for image in "$shim" "$grub" "${kernels[0]}"; do sbverify --list "$image" | grep -q 'signature 1'; done
mkdir -p /guest/boot/grub /guest/lib/modules /output
cp -a "/lib/modules/$kernel" /guest/lib/modules/
cp "${kernels[0]}" /guest/boot/vmlinuz
cp "/boot/initrd.img-$kernel" /guest/boot/initrd
printf '%s\n' 'set timeout=0' 'menuentry Alpine {' ' search --no-floppy --label CSWEETROOT --set=root' \
    ' linux /boot/vmlinuz root=LABEL=CSWEETROOT ro rootwait' ' initrd /boot/initrd' '}' >/guest/boot/grub/grub.cfg
if [[ -s /guest/var/lib/csweet-image/workloads.tar ]]; then
    printf '%s\n' docker-apps-v1 browser-testing-v1 >/guest/etc/csweet/compute-profile
fi
truncate -s 64M /tmp/efi.img
mkfs.fat -F 32 /tmp/efi.img
mmd -i /tmp/efi.img ::/EFI ::/EFI/BOOT ::/EFI/ubuntu
mcopy -i /tmp/efi.img "$shim" ::/EFI/BOOT/BOOTX64.EFI
mcopy -i /tmp/efi.img "$grub" ::/EFI/BOOT/grubx64.efi
printf '%s\n' 'search --no-floppy --label CSWEETROOT --set=root' 'set prefix=($root)/boot/grub' 'configfile $prefix/grub.cfg' >/tmp/grub.cfg
for dir in BOOT ubuntu; do mcopy -i /tmp/efi.img /tmp/grub.cfg "::/EFI/$dir/grub.cfg"; done
root_mib=8124
if [[ -s /guest/var/lib/csweet-image/workloads.tar ]]; then root_mib=16252; fi
truncate -s "${root_mib}M" /tmp/root.img
mkfs.ext4 -q -F -L CSWEETROOT -d /guest /tmp/root.img
truncate -s "$((root_mib+68))M" /tmp/guest.raw
sgdisk -n 1:2048:+64M -t 1:ef00 -n 2:133120:+"${root_mib}M" -t 2:8300 /tmp/guest.raw
dd if=/tmp/efi.img of=/tmp/guest.raw bs=1M seek=1 conv=notrunc,sparse status=none
dd if=/tmp/root.img of=/tmp/guest.raw bs=1M seek=65 conv=notrunc,sparse status=none
qemu-img convert -f raw -O vhdx -o subformat=dynamic,block_size=1048576 /tmp/guest.raw /output/alpine-compute.vhdx

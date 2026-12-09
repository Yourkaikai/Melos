#!/usr/bin/env bash
set -euo pipefail
if [[ "$GITHUB_ACTIONS" != true || "$RUNNER_ENVIRONMENT" != github-hosted || "$(uname -m)" != x86_64 || ! -e /dev/kvm ]]; then
  echo 'This exact check needs the separately verified, disposable hosted Linux x64/KVM runtime.' >&2
  exit 2
fi
evidence="$1"
repo="$PWD"
qa="$repo/qa/win10-release-package-startup"
compare="$repo/qa/win10-runtime-signed-compare"
lab="$(mktemp -d "$RUNNER_TEMP/own-melos-win10-eval-XXXXXXXX")"
mkdir -p "$evidence" "$lab/media" "$lab/mount"
fetch() {
    local uri="$1" dest="$2" sha="$3"
    curl --proto '=https' --tlsv1.2 --fail --location --retry 2 --silent --show-error --max-time 420 -o "$dest" "$uri"
    echo "$sha  $dest" | sha256sum -c
}
shutdown_vm() {
    if [[ -S "$lab/qa.qmp" ]]; then python3 "$qa/qmp.py" "$lab/qa.qmp" finish-owned-vm || true; fi
}
cleanup() {
    set +e
    shutdown_vm
    if [[ -f "$lab/guest-serial.log" ]]; then cp "$lab/guest-serial.log" "$evidence/guest-serial.log"; fi
    if [[ -f "$lab/qemu.log" ]]; then cp "$lab/qemu.log" "$evidence/qemu.log"; fi
    if [[ -f "$lab/last-guest-screen.ppm" ]]; then
      python3 "$qa/render-last.py" "$lab/last-guest-screen.ppm" "$evidence/last-guest-screen.png" || true
    fi
    if [[ -f "$lab/evidence.fat" ]]; then
      if sudo -n mount -o loop,ro,nosuid,nodev,noexec "$lab/evidence.fat" "$lab/mount"; then
        if [[ -f "$lab/mount/WIN10.ndjson" ]]; then sudo -n cp "$lab/mount/WIN10.ndjson" "$evidence/WIN10.ndjson"; fi
        sudo -n umount "$lab/mount"
      fi
    fi
    rm -rf "$lab"
}
trap cleanup EXIT
sudo -n apt-get update -qq
sudo -n apt-get install -y --no-install-recommends qemu-system-x86 qemu-utils genisoimage dosfstools python3-pil
sudo -n python3 - <<'PY'
import fcntl
with open('/dev/kvm','r+b',buffering=0) as f:
    assert fcntl.ioctl(f,0xAE00,0)==12, 'native KVM required'
PY
sudo -n chgrp "$(id -gn)" /dev/kvm
sudo -n chmod g+rw /dev/kvm
iso='https://software-static.download.prss.microsoft.com/dbazure/988969d5-f34g-4e03-ac9d-1f9786c66750/19045.2006.220908-0225.22h2_release_svc_refresh_CLIENTENTERPRISEEVAL_OEMRET_x64FRE_en-us.iso'
iso_sha='ef7312733a9f5d7d51cfa04ac497671995674ca5e1058d5164d6028f0938d668'
echo "Microsoft official Enterprise 22H2 Evaluation EN-US x64 SHA256 $iso_sha (catalogue archived via independent read)"
fetch "$iso" "$lab/windows-eval.iso" "$iso_sha" & iso_pid=$!
base='https://github.com/Yourkaikai/Melos/releases/download'
fetch "$base/V1.4.2/Melos-Setup-V1.4.2.exe" "$lab/media/Melos-Setup-V1.4.2.exe" '5a702d404d0a52b92c833f502c80c3fa4452a7b2ba741b3e1ad749b3dc0f5bc1'
fetch "$base/V1.4.2/Melos-V1.4.2-win-x64.zip" "$lab/media/Melos-V1.4.2-win-x64.zip" '61088a49a1dbb9d8907cc0ccf94961fa50f4c0c0455996efd6dc8a6bcc9a20b2'
fetch "$base/V1.4.1/Melos-Setup-V1.4.1.exe" "$lab/media/Melos-Setup-V1.4.1.exe" '710a1d7ec636f698f2057b63c9ed2a736ba9c79efeda61c37c729e23f71aea0a'
fetch 'https://download.visualstudio.microsoft.com/download/pr/78d061c5-9ef3-42ab-98ed-3309d1095dc4/9C02C9ED120F671B900E6B9471D890E3B2414117A7E53F4AE2E855466FA2B7C9/VC_redist.x64.exe' "$lab/media/VC_redist.x64.exe" '9c02c9ed120f671b900e6b9471d890e3b2414117a7e53f4ae2e855466fa2b7c9'
fetch 'https://msedge.sf.dl.delivery.mp.microsoft.com/filestreamingservice/files/58f85fae-b5f5-4443-9b8d-6d4cf627d6f6/MicrosoftEdgeWebView2RuntimeInstallerX64.exe' "$lab/media/MicrosoftEdgeWebView2RuntimeInstallerX64.exe" '45769d66809a9652050f8a91ab5329881b65cc4123fe7c733841deefbef91bf6'
wait "$iso_pid"
python3 "$qa/prepare-guest.py" "$lab/media"
python3 "$compare/prepare-runtime-guest.py" "$lab/media"
cp "$compare/AdminRuntime.ps1" "$lab/media/AdminRuntime.ps1"
python3 - "$compare/GuestRuntime.ps1" "$lab/media/Guest.ps1" <<'PY'
from pathlib import Path
import sys
Path(sys.argv[2]).write_bytes(Path(sys.argv[1]).read_text(encoding='utf-8').replace('\n','\r\n').encode('utf-8-sig'))
PY
genisoimage -quiet -J -r -V MELOSQA -o "$lab/fixture.iso" "$lab/media"
qemu-img create -f qcow2 "$lab/windows.qcow2" 45G >/dev/null
truncate -s 16M "$lab/evidence.fat"
mkfs.vfat -n QAOUT "$lab/evidence.fat" >/dev/null
qemu-system-x86_64 \
  -machine pc,accel=kvm -cpu host -m 7500 -smp 4 \
  -display none -nic none -no-hpet -vga std -boot once=d,order=c \
  -qmp "unix:$lab/qa.qmp,server=on,wait=off" \
  -serial "file:$lab/guest-serial.log" \
  -drive "file=$lab/windows.qcow2,format=qcow2,if=ide,index=0" \
  -drive "file=$lab/windows-eval.iso,format=raw,media=cdrom,index=2,readonly=on" \
  -drive "file=$lab/fixture.iso,format=raw,media=cdrom,index=3,readonly=on" \
  -device qemu-xhci -drive "if=none,id=outdrive,format=raw,file=$lab/evidence.fat,cache=directsync" -device usb-storage,drive=outdrive \
  >"$lab/qemu.log" 2>&1 &
qemu_pid=$!
for i in $(seq 1 30); do
  [[ -S "$lab/qa.qmp" ]] && break
  kill -0 "$qemu_pid" 2>/dev/null || { cat "$lab/qemu.log"; exit 2; }
  sleep .4
done
sleep 2
python3 "$qa/qmp.py" "$lab/qa.qmp" initial-install-media-key || true
echo 'Native QEMU guest launched from pinned Microsoft evaluation image, real CPU virtualization, no guest network'
for step in $(seq 1 185); do
    kill -0 "$qemu_pid" 2>/dev/null || { cat "$lab/qemu.log"; exit 2; }
    if [[ -f "$lab/guest-serial.log" ]] && grep -q '"key":"MELOSQA_DONE"' "$lab/guest-serial.log"; then
        echo 'Serial guest proof (not implicit green; each result parsed separately):'
        grep '^MELOS_WIN10_QA ' "$lab/guest-serial.log"
        python3 "$qa/qmp.py" "$lab/qa.qmp" snapshot || true
        if grep -q '"key":"harness_inconclusive"' "$lab/guest-serial.log" || ! grep -q '"key":"complete"' "$lab/guest-serial.log"; then
          exit 3
        fi
        exit 0
    fi
    if ((step%3==0)); then python3 "$qa/qmp.py" "$lab/qa.qmp" snapshot || true; fi
    if ((step%12==0)); then
      count=0
      if [[ -f "$lab/guest-serial.log" ]]; then count="$(wc -l < "$lab/guest-serial.log")"; fi
      echo "Guest checkpoints after $((step*10))s: $count serial rows"
    fi
    sleep 10
done
echo 'Guest did not report completion over serial; final display capture and read-only FAT log retained for diagnosis, not a pass.' >&2
exit 3

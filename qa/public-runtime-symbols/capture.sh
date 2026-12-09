#!/usr/bin/env bash
set -euo pipefail
if [[ "$GITHUB_ACTIONS" != true || "$RUNNER_ENVIRONMENT" != github-hosted || "$GITHUB_REF" != "refs/heads/qa/melos-release-runtime-fingerprint-20261209" ]]; then exit 2; fi
root="$(mktemp -d "$RUNNER_TEMP/official-dotnet-symbols-XXXXXXXX")"
out="$1"
mkdir -p "$out"
expected='690f5372-7dfa-4690-b860-cd30040125f7'
readargs() { printf 'IMAGE_AND_SYMBOLS_OFFICIAL %s\n' "$1"; }
curl --proto '=https' --tlsv1.2 --fail --location --silent --show-error --max-time 80 \
  -o "$root/hostpack.zip" 'https://builds.dotnet.microsoft.com/dotnet/Runtime/10.0.16/dotnet-apphost-pack-10.0.16-win-x64.zip'
echo 'fbf4ee9717fbad39cd5da8c6ba2fe13279fb1df0c726e24b596a4ec3bc9a9019d30d3fa9809f0eb70610670b0a94d8378a4d4a5b679e988b9eaf806244fb88e5  '"$root/hostpack.zip" | sha512sum -c
unzip -q "$root/hostpack.zip" -d "$root/hostpack"
host="$(find "$root/hostpack" -iname singlefilehost.exe -print -quit)"
test -n "$host"
python3 qa/runtime-provenance/pe-metadata.py "$host" > "$out/verified-host-image.json"
python3 qa/runtime-provenance/msvc-function-ranges.py "$host" "$out/executed-function-ranges.json"
curl --proto '=https' --tlsv1.2 --fail --location --silent --show-error --max-time 65 \
  -o "$root/singlefilehost.pdb" "https://msdl.microsoft.com/download/symbols/singlefilehost.pdb/690F53727DFA4690B860CD30040125F71/singlefilehost.pdb" || {
    readargs 'Microsoft public symbol store did not serve the exact PDB. Original executable range evidence only.'
    exit 0
}
tool=''
for name in llvm-pdbutil llvm-pdbutil-19 llvm-pdbutil-18 llvm-pdbutil-17 llvm-pdbutil-16; do
   if command -v "$name" >/dev/null; then tool="$(command -v "$name")"; break; fi
done
if [[ -z "$tool" ]]; then
   sudo -n apt-get update -qq
   sudo -n apt-get install -y --no-install-recommends llvm-18
   tool="$(command -v llvm-pdbutil-18)"
fi
"$tool" dump --summary "$root/singlefilehost.pdb" | tee "$out/pdb-identity.txt"
if ! grep -iq "$expected" "$out/pdb-identity.txt" || ! grep -Eiq 'Age:[[:space:]]+1[[:space:]]*$' "$out/pdb-identity.txt"; then
   readargs 'Publisher symbol file identity does not match CodeView record. Do not use it.'
   exit 3
fi
"$tool" dump --publics "$root/singlefilehost.pdb" >"$out/llvm-public-symbols.txt"
"$tool" dump --symbols "$root/singlefilehost.pdb" >"$out/llvm-private-symbols.txt"
readargs 'Exact Microsoft public PDB GUID+age matches .NET 10.0.16 Windows x64 singlefilehost image.'

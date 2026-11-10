#!/usr/bin/env sh
#
# Stages the plugin folder that is signed and zipped.
#
# Usage: scripts/package.sh <output-dir>
#
# The folder holds exactly six things: the plugin assembly, plugin.json, CHANGELOG.md, assets/icon.svg (the icon plugin.json names), the licence and
# screenshots/ (the cover image the marketplace shows, read from the package). Never
# copy the build output wholesale. That folder also holds Hostpanel.Sdk.dll, Polly.Core.dll and the
# Microsoft.Extensions.* assemblies; the host refuses a package that carries an assembly it already
# provides (PLUGIN_HOST_ASSEMBLY_REFUSED), and a second copy of the SDK would give the process two
# distinct IPaymentPlugin types after which every cast in the host fails.
#
# Run it after `dotnet build src/Innovayse.Hostpanel.Plugins.Inecobank -c Release`. It never signs: the signature is added by
# the release workflow, which is the only place the private key exists.
set -eu

if [ "$#" -ne 1 ]; then
  echo "usage: $0 <output-dir>" >&2
  exit 2
fi

out="$1"
build="src/Innovayse.Hostpanel.Plugins.Inecobank/bin/Release/net8.0"

if [ ! -f "$build/Innovayse.Hostpanel.Plugins.Inecobank.dll" ]; then
  echo "$build/Innovayse.Hostpanel.Plugins.Inecobank.dll is missing: build src/Innovayse.Hostpanel.Plugins.Inecobank in Release first." >&2
  exit 1
fi

# The folder must be new: a stale file left from an earlier run would be signed along with the rest.
# The script never deletes anything, so an existing folder is a reason to stop, not to clean up.
if [ -e "$out" ]; then
  echo "$out already exists: remove it yourself or choose another folder." >&2
  exit 1
fi
mkdir -p -- "$out"
cp -- "$build/Innovayse.Hostpanel.Plugins.Inecobank.dll" "$out/"
cp -- plugin.json "$out/"
cp -- CHANGELOG.md "$out/"
mkdir -p -- "$out/assets"
cp -- assets/icon.svg "$out/assets/"
cp -- LICENSE "$out/"
mkdir -p -- "$out/screenshots"
cp -- screenshots/*.webp "$out/screenshots/"

echo "Staged $out:"
ls -1 "$out"

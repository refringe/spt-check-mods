#!/usr/bin/env bash
# Start the published Linux build in a clean container for each .NET runtime version and fail if it cannot start.
# Usage: scripts/smoke-test.sh <directory holding CheckMods-linux-x64> <runtime version>...
set -u

publish_dir="$(cd "$1" && (pwd -W 2>/dev/null || pwd))"
shift

failed=0
for version in "$@"; do
    image="mcr.microsoft.com/dotnet/runtime:${version}"
    output="$(MSYS_NO_PATHCONV=1 docker run --rm -v "${publish_dir}:/app:ro" -w /tmp "${image}" \
        sh -c 'dotnet --list-runtimes; /app/CheckMods-linux-x64 < /dev/null 2>&1')"

    runtime="$(printf '%s\n' "${output}" | grep -m1 'Microsoft.NETCore.App' | cut -d' ' -f2)"
    if printf '%s\n' "${output}" | grep -q 'Validating SPT installation' \
        && ! printf '%s\n' "${output}" | grep -q 'Could not load file or assembly'; then
        echo "PASS .NET ${version} (runtime ${runtime})"
    else
        echo "FAIL .NET ${version} (runtime ${runtime})"
        printf '%s\n' "${output}" | tail -n 25
        failed=1
    fi
done

exit "${failed}"

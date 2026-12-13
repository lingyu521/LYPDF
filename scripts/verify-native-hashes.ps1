#Requires -Version 7.4
# SPDX-License-Identifier: GPL-3.0-only
# Verify the hashes actually used to populate the three native consumers.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][System.Collections.IDictionary]$NativeHashes,
    [Parameter(Mandatory)][string]$LockSha256
)
$ErrorActionPreference = 'Stop'
$lockPath = Join-Path (Split-Path -Parent $PSScriptRoot) 'build-inputs.lock.json'
$bytes = [IO.File]::ReadAllBytes($lockPath)
if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ne $LockSha256) {
    throw 'The candidate and the repository use different build input locks.'
}
$expected = ([Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xfeff) |
    ConvertFrom-Json -AsHashtable).native.sha256
if (!$expected.Count -or $NativeHashes.Count -ne $expected.Count) { throw 'Unexpected native file set.' }
foreach ($item in $expected.GetEnumerator()) {
    if ($NativeHashes[$item.Key] -ne $item.Value) { throw "Native lock mismatch: $($item.Key)" }
}

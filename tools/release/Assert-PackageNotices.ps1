<#
.SYNOPSIS
    Proves, from the entries of a built MSIX, that the package carries the MIT licence and the
    third-party notices, each exactly once and byte for byte as the repository holds them.

.DESCRIPTION
    The MIT licence asks that its notice ship with every copy of the software, and the third-party
    licences (SSH.NET, Bouncy Castle, SQLitePCLRaw, Hugeicons, ...) ask the same of theirs. The
    packaged profile of ServerMonitor.App.csproj puts both files under Notices/ in the package:

      * Notices/LICENSE.txt            <- LICENSE
      * Notices/THIRD-PARTY-NOTICES.md <- THIRD-PARTY-NOTICES.md

    A green source tree does not prove what the packaging step wrote, so this reads the package:

      * each entry is present, exactly once (a second copy under another case or slash is refused,
        and so is the only copy under another spelling);
      * its bytes equal the repository file the package was built from (an edited, truncated,
        swapped or empty notice fails);
      * LICENSE itself is still the MIT licence.

    Fail-closed: a missing package or source file is a failure, never a skip. Nothing here touches
    a real install, the network or Partner Center.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PackagePath,
    [string] $Root = (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Package entry -> source file, relative to the repository root.
$notices = [ordered]@{
    'Notices/LICENSE.txt'            = 'LICENSE'
    'Notices/THIRD-PARTY-NOTICES.md' = 'THIRD-PARTY-NOTICES.md'
}

function Read-EntryBytes($Entry) {
    $stream = $Entry.Open()
    try {
        $memory = [IO.MemoryStream]::new()
        $stream.CopyTo($memory)
        return , $memory.ToArray()
    }
    finally { $stream.Dispose() }
}

if (-not (Test-Path -LiteralPath $PackagePath -PathType Leaf)) { throw "NOTICES: no package at $PackagePath." }
foreach ($source in $notices.Values) {
    if (-not (Test-Path -LiteralPath (Join-Path $Root $source) -PathType Leaf)) { throw "NOTICES: the repository has no $source." }
}
$licence = [IO.File]::ReadAllText((Join-Path $Root 'LICENSE'))
if (-not $licence.Contains('MIT License', [StringComparison]::Ordinal) -or
    -not $licence.Contains('Permission is hereby granted', [StringComparison]::Ordinal)) {
    throw 'NOTICES: LICENSE is not the MIT licence.'
}

$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PackagePath).Path)
try {
    foreach ($item in $notices.GetEnumerator()) {
        # Case-insensitive and slash-insensitive match, then an ordinal check of the one found.
        $matching = @($zip.Entries | Where-Object { $_.FullName.Replace('\', '/') -ieq $item.Key })
        if ($matching.Count -eq 0) { throw "NOTICES: the package has no $($item.Key)." }
        if ($matching.Count -ne 1 -or $matching[0].FullName -cne $item.Key) {
            throw "NOTICES: the package holds $($item.Key) more than once or under another spelling."
        }
        $expected = [IO.File]::ReadAllBytes((Join-Path $Root $item.Value))
        if ($expected.Length -eq 0) { throw "NOTICES: $($item.Value) is empty." }
        $actual = Read-EntryBytes $matching[0]
        if (-not [Linq.Enumerable]::SequenceEqual([byte[]] $actual, [byte[]] $expected)) {
            throw "NOTICES: $($item.Key) in the package is not byte-identical to $($item.Value)."
        }
    }
}
finally { $zip.Dispose() }

Write-Output "PASS NOTICES ($($notices.Count) files byte-identical to their sources) $PackagePath"

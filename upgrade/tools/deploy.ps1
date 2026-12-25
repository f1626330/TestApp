<#
    deploy.ps1 - file deployment helper for the TestApp upgrade package
    ---------------------------------------------------------------------------
    Both modes are long-path (>260 chars) safe.

    -Mode Sync
        Copy <Source> onto <Target>; only files that really differ (size,
        timestamp, SHA-256) are touched.
            unchanged -> skipped
            changed   -> old file saved to <BackupDir>\<RelativeRoot>\<rel>,
                         then overwritten                          (manifest: MOD)
            missing   -> copied                                       (manifest: NEW)

    -Mode Restore
        Put the files listed in <BackupDir>\_manifest.txt back:
            MOD -> copied back to <Target>\<rel>
            NEW -> kept as-is, deleted only with -RemoveNewFiles
        Without a manifest every file of the backup folder is restored.

    Exit codes: 0 = ok, 2 = input missing, 3 = one or more files failed
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Sync', 'Restore')][string]$Mode,
    [string]$Source,
    [Parameter(Mandatory)][string]$Target,
    [Parameter(Mandatory)][string]$BackupDir,
    [string]$RelativeRoot,
    [string]$Manifest,
    [switch]$RemoveNewFiles
)

$ErrorActionPreference = 'Continue'

function Get-LongPath {
    param([string]$Path)
    if ($Path.StartsWith('\\?\')) { return $Path }
    if ($Path.StartsWith('\\')) { return '\\?\UNC\' + $Path.Substring(2) }
    return '\\?\' + $Path
}

function Get-FileSha256 {
    param([string]$Path)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $fs = $null
    try {
        $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read, [System.IO.FileShare]::ReadWrite)
        return [System.BitConverter]::ToString($sha.ComputeHash($fs)).Replace('-', '')
    }
    finally {
        if ($fs) { $fs.Dispose() }
        $sha.Dispose()
    }
}

function Ensure-Directory {
    param([string]$Path)
    if (-not [System.IO.Directory]::Exists($Path)) {
        [void][System.IO.Directory]::CreateDirectory($Path)
    }
}

function Invoke-Sync {
    if (-not $Source -or -not $RelativeRoot -or -not $Manifest) {
        Write-Host '[ERROR] -Mode Sync requires -Source, -RelativeRoot and -Manifest'
        exit 2
    }
    if (-not (Test-Path -LiteralPath $Source -PathType Container)) {
        Write-Host "[SKIP] source folder not found: $Source"
        exit 2
    }

    $srcRoot = (Resolve-Path -LiteralPath $Source).Path.TrimEnd('\')
    $srcLong = Get-LongPath $srcRoot
    $tgtFull = [System.IO.Path]::GetFullPath($Target).TrimEnd('\')
    $dstLong = Get-LongPath $tgtFull
    $bakLong = Get-LongPath (Join-Path $BackupDir $RelativeRoot)

    Write-Host ("Source : " + $srcRoot)
    Write-Host ("Target : " + $tgtFull)

    $updated = 0; $added = 0; $same = 0; $failed = 0
    $lines = New-Object System.Collections.Generic.List[string]
    $failList = New-Object System.Collections.Generic.List[string]

    foreach ($srcPathLong in [System.IO.Directory]::EnumerateFiles($srcLong, '*', [System.IO.SearchOption]::AllDirectories)) {
        $rel = $srcPathLong.Substring($srcLong.Length + 1)
        $dstPathLong = $dstLong + '\' + $rel
        try {
            $srcInfo = New-Object System.IO.FileInfo($srcPathLong)
            $dstInfo = $null
            if (-not [System.IO.File]::Exists($dstPathLong)) {
                $state = 'NEW'
            }
            else {
                $dstInfo = New-Object System.IO.FileInfo($dstPathLong)
                if ($dstInfo.Length -ne $srcInfo.Length) { $state = 'MOD' }
                elseif ($dstInfo.LastWriteTimeUtc -eq $srcInfo.LastWriteTimeUtc) { $state = 'SAME' }
                elseif ((Get-FileSha256 $srcPathLong) -eq (Get-FileSha256 $dstPathLong)) { $state = 'SAME' }
                else { $state = 'MOD' }
            }

            if ($state -eq 'SAME') { $same++; continue }

            Ensure-Directory ([System.IO.Path]::GetDirectoryName($dstPathLong))
            if ($state -eq 'MOD') {
                $bakPathLong = $bakLong + '\' + $rel
                Ensure-Directory ([System.IO.Path]::GetDirectoryName($bakPathLong))
                [System.IO.File]::Copy($dstPathLong, $bakPathLong, $true)
                [System.IO.File]::SetLastWriteTimeUtc($bakPathLong, $dstInfo.LastWriteTimeUtc)
                $updated++
                $lines.Add("MOD`t$RelativeRoot\$rel")
            }
            else {
                $added++
                $lines.Add("NEW`t$RelativeRoot\$rel")
            }

            [System.IO.File]::Copy($srcPathLong, $dstPathLong, $true)
            [System.IO.File]::SetLastWriteTimeUtc($dstPathLong, $srcInfo.LastWriteTimeUtc)
        }
        catch {
            $failed++
            $failList.Add($rel + "  ->  " + $_.Exception.Message)
        }
    }

    Ensure-Directory ([System.IO.Path]::GetDirectoryName([System.IO.Path]::GetFullPath($Manifest)))
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    foreach ($line in $lines) { [System.IO.File]::AppendAllText($Manifest, $line + "`r`n", $utf8) }

    Write-Host ("Result : updated=$updated  added=$added  unchanged=$same  failed=$failed")
    if ($failed -gt 0) {
        Write-Host '[ERROR] files failed to update (still running / access denied?):'
        foreach ($x in $failList) { Write-Host ("   - " + $x) }
        exit 3
    }
    exit 0
}

function Invoke-Restore {
    if (-not (Test-Path -LiteralPath $BackupDir -PathType Container)) {
        Write-Host "[ERROR] backup folder not found: $BackupDir"
        exit 2
    }

    $bakRoot = (Resolve-Path -LiteralPath $BackupDir).Path.TrimEnd('\')
    $bakLong = Get-LongPath $bakRoot
    $tgtRoot = [System.IO.Path]::GetFullPath($Target).TrimEnd('\')
    $tgtLong = Get-LongPath $tgtRoot
    $manifest = Join-Path $bakRoot '_manifest.txt'

    Write-Host ("Backup : " + $bakRoot)
    Write-Host ("Target : " + $tgtRoot)

    $restored = 0; $deleted = 0; $failed = 0
    $newList = New-Object System.Collections.Generic.List[string]
    $failList = New-Object System.Collections.Generic.List[string]

    function Restore-OneFile {
        param([string]$Rel)
        $srcLong = $bakLong + '\' + $Rel
        $dstLong = $tgtLong + '\' + $Rel
        if (-not [System.IO.File]::Exists($srcLong)) { throw "backup file missing: $Rel" }
        Ensure-Directory ([System.IO.Path]::GetDirectoryName($dstLong))
        [System.IO.File]::Copy($srcLong, $dstLong, $true)
    }

    if ([System.IO.File]::Exists($manifest)) {
        foreach ($line in [System.IO.File]::ReadAllLines($manifest, [System.Text.Encoding]::UTF8)) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            if ($line.TrimStart().StartsWith('#')) { continue }

            $parts = $line.Split("`t")
            if ($parts.Count -lt 2) { continue }
            $kind = $parts[0].Trim()
            $rel = $parts[1].Trim()

            try {
                if ($kind -eq 'MOD') {
                    Restore-OneFile -Rel $rel
                    $restored++
                    Write-Host ("  [restore] " + $rel)
                }
                elseif ($kind -eq 'NEW') {
                    if ($RemoveNewFiles) {
                        $dstLong = $tgtLong + '\' + $rel
                        if ([System.IO.File]::Exists($dstLong)) {
                            [System.IO.File]::Delete($dstLong)
                            $deleted++
                            Write-Host ("  [delete-new] " + $rel)
                        }
                    }
                    else {
                        $newList.Add($rel)
                    }
                }
            }
            catch {
                $failed++
                $failList.Add($rel + "  ->  " + $_.Exception.Message)
            }
        }
    }
    else {
        Write-Host '[WARN] _manifest.txt not found, restoring every file of the backup folder'
        foreach ($f in [System.IO.Directory]::EnumerateFiles($bakLong, '*', [System.IO.SearchOption]::AllDirectories)) {
            $rel = $f.Substring($bakLong.Length + 1)
            if ($rel -notmatch '\\' -and $rel.StartsWith('_')) { continue }
            try {
                Restore-OneFile -Rel $rel
                $restored++
                Write-Host ("  [restore] " + $rel)
            }
            catch {
                $failed++
                $failList.Add($rel + "  ->  " + $_.Exception.Message)
            }
        }
    }

    Write-Host ("Result : restored=$restored  deleted-new=$deleted  failed=$failed")

    if ($newList.Count -gt 0) {
        Write-Host ''
        Write-Host '[NOTE] the following files were ADDED by that upgrade and are kept as-is.'
        Write-Host '       Run rollback.bat /remove-new to delete them as well:'
        foreach ($x in $newList) { Write-Host ("   - " + $x) }
    }

    if ($failed -gt 0) {
        Write-Host '[ERROR] files failed to restore:'
        foreach ($x in $failList) { Write-Host ("   - " + $x) }
        exit 3
    }

    if ($restored -eq 0 -and $deleted -eq 0) {
        Write-Host '[WARN] nothing restored from this backup'
    }
    exit 0
}

switch ($Mode) {
    'Sync' { Invoke-Sync }
    'Restore' { Invoke-Restore }
}

param(
    [string]$SourceRoot = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src'),
    [string[]]$SubPaths = @()
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $SourceRoot)) {
    Write-Error "Source root not found: '$SourceRoot'"
    exit 1
}

$resolvedSourceRoot = (Resolve-Path -LiteralPath $SourceRoot).Path.TrimEnd('\', '/')

function Strip-CommentsAndStrings {
    param([string]$Line, [ref]$InBlockComment)

    $sb = [System.Text.StringBuilder]::new()
    $i = 0
    $len = $Line.Length
    while ($i -lt $len) {
        if ($InBlockComment.Value) {
            if ($i + 1 -lt $len -and $Line[$i] -eq '*' -and $Line[$i + 1] -eq '/') {
                $InBlockComment.Value = $false
                $i += 2
                continue
            }
            $i++
            continue
        }

        if ($i + 1 -lt $len -and $Line[$i] -eq '/' -and $Line[$i + 1] -eq '*') {
            $InBlockComment.Value = $true
            $i += 2
            continue
        }

        if ($i + 1 -lt $len -and $Line[$i] -eq '/' -and $Line[$i + 1] -eq '/') {
            break
        }

        if ($Line[$i] -eq '"') {
            $i++
            while ($i -lt $len) {
                if ($Line[$i] -eq '\' -and $i + 1 -lt $len) {
                    $i += 2
                    continue
                }
                if ($Line[$i] -eq '"') {
                    $i++
                    break
                }
                $i++
            }
            [void]$sb.Append('""')
            continue
        }

        [void]$sb.Append($Line[$i])
        $i++
    }

    return $sb.ToString()
}

function Get-ExpectedNamespace {
    param([string]$FilePath)

    $dir = Split-Path -Parent $FilePath
    if ($dir.Length -le $resolvedSourceRoot.Length) {
        return 'yggdrasilKernel'
    }

    $relativeDir = $dir.Substring($resolvedSourceRoot.Length).TrimStart('\', '/')
    if ([string]::IsNullOrWhiteSpace($relativeDir)) {
        return 'yggdrasilKernel'
    }

    $segments = $relativeDir -split '[\\/]'
    return 'yggdrasilKernel.' + ($segments -join '.')
}

function Get-LayerKey {
    param([string]$RelativePath)

    $normalized = $RelativePath.Replace('\', '/')
    $parts = $normalized -split '/'
    if ($parts.Length -le 1) {
        return 'Boot'
    }

    $top = $parts[0]
    if ($top -eq 'UI') {
        if ($parts.Length -ge 2) {
            return "UI.$($parts[1])"
        }
        return 'UI'
    }
    if ($top -eq 'Apps') {
        if ($parts.Length -ge 2) {
            return "Apps.$($parts[1])"
        }
        return 'Apps'
    }

    return $top
}

function Test-AllowedYggdrasilTarget {
    param(
        [string]$SourceLayer,
        [string]$TargetNamespace
    )

    if ($TargetNamespace -eq 'yggdrasilKernel') {
        return $SourceLayer -eq 'Boot'
    }

    if (-not $TargetNamespace.StartsWith('yggdrasilKernel.', [System.StringComparison]::Ordinal)) {
        return $true
    }

    $sub = $TargetNamespace.Substring('yggdrasilKernel.'.Length)
    $parts = $sub -split '\.'
    $targetTop = $parts[0]
    $targetUiSub = if ($targetTop -eq 'UI' -and $parts.Length -ge 2) { "UI.$($parts[1])" } else { $targetTop }
    $targetAppSub = if ($targetTop -eq 'Apps' -and $parts.Length -ge 2) { "Apps.$($parts[1])" } else { $targetTop }

    switch ($SourceLayer) {
        'Contracts' {
            return $false
        }
        'Kernel' {
            return $targetTop -eq 'Contracts' -or $targetTop -eq 'Kernel'
        }
        'PreOs' {
            return $targetTop -eq 'Contracts' -or $targetTop -eq 'Kernel' -or $targetTop -eq 'PreOs'
        }
        'OS' {
            return $targetTop -eq 'Contracts' -or $targetTop -eq 'Kernel' -or $targetTop -eq 'OS'
        }
        'UI.Core' {
            return $targetTop -eq 'Contracts' -or $targetTop -eq 'Kernel' -or $targetUiSub -eq 'UI.Core'
        }
        'UI.LockScreen' {
            return $targetTop -eq 'Contracts' -or $targetUiSub -eq 'UI.Core' -or $targetUiSub -eq 'UI.LockScreen'
        }
        'UI.LoginScreen' {
            return $targetTop -eq 'Contracts' -or $targetUiSub -eq 'UI.Core' -or $targetUiSub -eq 'UI.LoginScreen'
        }
        'UI.Desktop' {
            return $targetTop -eq 'Contracts' -or $targetUiSub -eq 'UI.Core' -or $targetUiSub -eq 'UI.Desktop'
        }
        'UI.WindowManager' {
            return $targetTop -eq 'Contracts' -or $targetUiSub -eq 'UI.Core' -or $targetUiSub -eq 'UI.WindowManager'
        }
        'UI.BootMenu' {
            return $targetTop -eq 'Contracts' -or $targetUiSub -eq 'UI.Core' -or $targetUiSub -eq 'UI.BootMenu'
        }
        'UI.Host' {
            return $targetTop -eq 'Contracts' -or
                $targetUiSub -eq 'UI.Core' -or
                $targetUiSub -eq 'UI.LockScreen' -or
                $targetUiSub -eq 'UI.LoginScreen' -or
                $targetUiSub -eq 'UI.Desktop' -or
                $targetUiSub -eq 'UI.WindowManager' -or
                $targetUiSub -eq 'UI.BootMenu' -or
                $targetUiSub -eq 'UI.Host'
        }
        'Boot' {
            return $true
        }
        default {
            if ($SourceLayer.StartsWith('Apps.', [System.StringComparison]::Ordinal)) {
                return $targetTop -eq 'Contracts' -or $targetAppSub -eq $SourceLayer
            }
            return $false
        }
    }
}

$files = [System.Collections.Generic.List[System.IO.FileInfo]]::new()
$expandedSubPaths = [System.Collections.Generic.List[string]]::new()
if ($SubPaths -and $SubPaths.Count -gt 0) {
    foreach ($entry in $SubPaths) {
        foreach ($piece in ($entry -split ',')) {
            $trimmedPiece = $piece.Trim()
            if (-not [string]::IsNullOrWhiteSpace($trimmedPiece)) {
                $expandedSubPaths.Add($trimmedPiece)
            }
        }
    }
}

if ($expandedSubPaths.Count -gt 0) {
    foreach ($subPath in $expandedSubPaths) {
        $candidate = if ([System.IO.Path]::IsPathRooted($subPath)) {
            $subPath
        } else {
            Join-Path (Split-Path -Parent $resolvedSourceRoot) $subPath
        }
        if (-not (Test-Path -LiteralPath $candidate)) {
            Write-Error "SubPath not found: '$candidate'"
            exit 1
        }
        $item = Get-Item -LiteralPath $candidate
        if ($item.PSIsContainer) {
            foreach ($f in (Get-ChildItem -LiteralPath $item.FullName -Recurse -Filter '*.cs' -File)) {
                $files.Add($f)
            }
        } elseif ($item.Extension -eq '.cs') {
            $files.Add($item)
        }
    }
} else {
    foreach ($f in (Get-ChildItem -LiteralPath $resolvedSourceRoot -Recurse -Filter '*.cs' -File)) {
        $files.Add($f)
    }
}

$violations = [System.Collections.Generic.List[string]]::new()
$checkedCount = 0

foreach ($file in ($files | Sort-Object FullName -Unique)) {
    $checkedCount++
    $fullPath = $file.FullName
    if (-not $fullPath.StartsWith($resolvedSourceRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
        $violations.Add("${fullPath}:1: File is outside '$resolvedSourceRoot'.")
        continue
    }

    $relativePath = $fullPath.Substring($resolvedSourceRoot.Length).TrimStart('\', '/')
    $expectedNs = Get-ExpectedNamespace -FilePath $fullPath
    $sourceLayer = Get-LayerKey -RelativePath $relativePath

    $rawLines = Get-Content -LiteralPath $fullPath
    $inBlockComment = $false
    $foundNamespace = $false
    $namespaceCount = 0

    for ($idx = 0; $idx -lt $rawLines.Count; $idx++) {
        $lineNumber = $idx + 1
        $codeLine = Strip-CommentsAndStrings -Line $rawLines[$idx] -InBlockComment ([ref]$inBlockComment)
        $trimmed = $codeLine.Trim()
        if ([string]::IsNullOrWhiteSpace($trimmed)) {
            continue
        }

        if ($trimmed -match '^(?:global\s+)?using\s+(?:static\s+)?(?:[A-Za-z_][A-Za-z0-9_]*\s*=\s*)?(?:global::)?([A-Za-z_][A-Za-z0-9_.]*)\s*;') {
            $imported = $Matches[1]
            if ($sourceLayer -eq 'Contracts' -and ($imported -ceq 'Cosmos' -or $imported.StartsWith('Cosmos.', [System.StringComparison]::Ordinal))) {
                $violations.Add("${fullPath}:${lineNumber}: [DAG] Layer 'Contracts' must not import Cosmos namespace '$imported'.")
            }
            if ($imported -ceq 'yggdrasilKernel' -or $imported.StartsWith('yggdrasilKernel.', [System.StringComparison]::Ordinal)) {
                if (-not (Test-AllowedYggdrasilTarget -SourceLayer $sourceLayer -TargetNamespace $imported)) {
                    $violations.Add("${fullPath}:${lineNumber}: [DAG] Layer '$sourceLayer' cannot import '$imported'.")
                }
            }
            continue
        }

        if ($trimmed -match '^namespace\s+([A-Za-z_][A-Za-z0-9_.]*)\s*(;|{)?') {
            $declaredNs = $Matches[1]
            $delimiter = $Matches[2]
            $foundNamespace = $true
            $namespaceCount++
            if ($delimiter -ne ';') {
                $violations.Add("${fullPath}:${lineNumber}: [Namespace] Must use file-scoped namespace 'namespace $expectedNs;'.")
            }
            if ($declaredNs -cne $expectedNs) {
                $violations.Add("${fullPath}:${lineNumber}: [Namespace] Expected 'namespace $expectedNs;' but found 'namespace $declaredNs'.")
            }
            continue
        }

        $qualifiedMatches = [regex]::Matches($codeLine, '\b(?:global::)?((?:yggdrasilKernel|Cosmos)\.[A-Za-z_][A-Za-z0-9_.]*)')
        foreach ($m in $qualifiedMatches) {
            $qualified = $m.Groups[1].Value
            if ($sourceLayer -eq 'Contracts' -and $qualified.StartsWith('Cosmos.', [System.StringComparison]::Ordinal)) {
                $violations.Add("${fullPath}:${lineNumber}: [DAG] Layer 'Contracts' must not reference Cosmos symbol '$qualified'.")
            } elseif ($qualified.StartsWith('yggdrasilKernel.', [System.StringComparison]::Ordinal)) {
                $nsCandidate = $qualified
                $parts = $nsCandidate -split '\.'
                if ($parts.Length -ge 3) {
                    $nsPrefix = "$($parts[0]).$($parts[1]).$($parts[2])"
                    if (-not (Test-AllowedYggdrasilTarget -SourceLayer $sourceLayer -TargetNamespace $nsPrefix)) {
                        $violations.Add("${fullPath}:${lineNumber}: [DAG] Layer '$sourceLayer' cannot reference '$qualified'.")
                    }
                } elseif ($parts.Length -ge 2) {
                    $nsPrefix = "$($parts[0]).$($parts[1])"
                    if (-not (Test-AllowedYggdrasilTarget -SourceLayer $sourceLayer -TargetNamespace $nsPrefix)) {
                        $violations.Add("${fullPath}:${lineNumber}: [DAG] Layer '$sourceLayer' cannot reference '$qualified'.")
                    }
                }
            }
        }
    }

    if (-not $foundNamespace) {
        $violations.Add("${fullPath}:1: [Namespace] Missing file-scoped namespace declaration 'namespace $expectedNs;'.")
    } elseif ($namespaceCount -gt 1) {
        $violations.Add("${fullPath}:1: [Namespace] Multiple namespace declarations found ($namespaceCount).")
    }
}

if ($violations.Count -gt 0) {
    foreach ($v in $violations) {
        Write-Error $v
    }
    Write-Host "Architecture verification failed: $($violations.Count) violation(s) across $checkedCount file(s)." -ForegroundColor Red
    exit 1
}

Write-Host "Architecture verification passed ($checkedCount file(s) checked, 0 violations)." -ForegroundColor Green
exit 0

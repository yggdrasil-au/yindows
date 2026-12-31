#Requires -Version 7.0
$ErrorActionPreference = 'Stop'

$samplesDir = $PSScriptRoot
$binDir = Join-Path $samplesDir 'bin'
New-Item -ItemType Directory -Force -Path $binDir | Out-Null

$rustc = (Get-Command rustc -ErrorAction Stop).Source
$sysroot = (& $rustc --print sysroot).Trim()
$lldLink = Join-Path $sysroot 'lib\rustlib\x86_64-pc-windows-msvc\bin\rust-lld.exe'

if (-not (Test-Path -LiteralPath $lldLink)) {
    throw "Bundled lld-link.exe not found at '$lldLink'."
}

Write-Host "[WinSamples] rustc   : $rustc"
Write-Host "[WinSamples] lld-link: $lldLink"

$targets = @(
    @{ Source = 'hello_win.rs';   Output = 'hello_win.exe';   Subsystem = 'CONSOLE' },
    @{ Source = 'sandbox_io.rs';  Output = 'sandbox_io.exe';  Subsystem = 'CONSOLE' },
    @{ Source = 'msgbox_win.rs';  Output = 'msgbox_win.exe';  Subsystem = 'WINDOWS' },
    @{ Source = 'win_sysinfo.rs'; Output = 'win_sysinfo.exe'; Subsystem = 'CONSOLE' },
    @{ Source = 'win_canvas.rs';  Output = 'win_canvas.exe';  Subsystem = 'WINDOWS' },
    @{ Source = 'win_extras.rs';  Output = 'win_extras.exe';  Subsystem = 'CONSOLE' },
    @{ Source = 'win_nt_crt.rs';      Output = 'win_nt_crt.exe';      Subsystem = 'CONSOLE' },
    @{ Source = 'win_crt_filemap.rs'; Output = 'win_crt_filemap.exe'; Subsystem = 'CONSOLE' }
)

foreach ($t in $targets) {
    $srcPath = Join-Path $samplesDir $t.Source
    $outPath = Join-Path $binDir $t.Output
    Write-Host "[WinSamples] Building $($t.Output) ($($t.Subsystem))..."

    & $rustc `
        --edition 2021 `
        --target x86_64-pc-windows-msvc `
        -C opt-level=s `
        -C panic=abort `
        -C codegen-units=1 `
        -C target-feature=-avx,-avx2 `
        -C "linker=$lldLink" `
        -C "link-arg=/ENTRY:mainCRTStartup" `
        -C "link-arg=/SUBSYSTEM:$($t.Subsystem)" `
        -C "link-arg=/NODEFAULTLIB" `
        -C "link-arg=/FIXED:NO" `
        -C "link-arg=/DEBUG:NONE" `
        -o $outPath `
        $srcPath

    if ($LASTEXITCODE -ne 0) {
        throw "Failed compiling $($t.Source) (exit $LASTEXITCODE)."
    }

    $size = (Get-Item -LiteralPath $outPath).Length
    Write-Host "[WinSamples]   -> $outPath ($size bytes)"
}

Write-Host "[WinSamples] Done! Run Tools/AssetSeeder to stage into YggdrasilOS." -ForegroundColor Green

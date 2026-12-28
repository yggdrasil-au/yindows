param(
    [int]$Width = 0,
    [int]$Height = 0,
    [switch]$NoWhpx
)

& "$PSScriptRoot\build.ps1"
if ($LASTEXITCODE -eq 0) {
    $qemuRoot = Join-Path $env:LOCALAPPDATA 'Cosmos\Tools\qemu'
    $qemuExe = Join-Path $qemuRoot 'bin\qemu-system-x86_64.exe'
    $qemuShare = Join-Path $qemuRoot 'share\qemu'
    $isoCandidates = @(
        (Join-Path $PSScriptRoot 'Build\output-x64\yggdrasilKernel.iso'),
        (Join-Path $PSScriptRoot 'output-x64\yggdrasilKernel.iso'),
        (Join-Path $PSScriptRoot 'Build\bin\Debug\net10.0\linux-x64\cosmos\yggdrasilKernel.iso')
    )
    $isoPath = $isoCandidates |
        Where-Object { Test-Path -LiteralPath $_ } |
        ForEach-Object { Get-Item -LiteralPath $_ } |
        Sort-Object LastWriteTimeUtc -Descending |
        Select-Object -First 1 -ExpandProperty FullName

    if (-not $isoPath) {
        throw "Boot ISO not found in any expected location: $($isoCandidates -join ', ')."
    }

    $diskAExists = Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Drives\Fat.A.img')
    $diskCExists = Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Drives\Fat.C.img')
    $diskDExists = Test-Path -LiteralPath (Join-Path $PSScriptRoot 'Drives\Fat.D.img')

    $diskAPath = Join-Path $PSScriptRoot 'Drives\Fat.A.img'
    $diskCPath = Join-Path $PSScriptRoot 'Drives\Fat.C.img'
    $diskDPath = Join-Path $PSScriptRoot 'Drives\Fat.D.img'
    $seedImgPath = Join-Path $PSScriptRoot 'Build\assets.seed.img'

    if (-not (Test-Path -LiteralPath $qemuExe)) {
        throw "QEMU binary not found at '$qemuExe'."
    }

    $targetWidth = $Width
    $targetHeight = $Height
    if ($targetWidth -le 0 -or $targetHeight -le 0) {
        $targetWidth = 1920
        $targetHeight = 1080
        try {
            Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
            $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
            if ($bounds.Width -gt 0 -and $bounds.Height -gt 0) {
                $targetWidth = $bounds.Width
                $targetHeight = $bounds.Height
            }
        } catch {
            # Keep default 1920x1080 if Windows Forms screen query is unavailable.
        }
    }

    $targetWidth = [Math]::Clamp($targetWidth, 800, 3840)
    $targetHeight = [Math]::Clamp($targetHeight, 600, 2160)

    $qemuArgs = @(
        '-L', $qemuShare,
        '-M', 'q35',
        '-cpu', 'qemu64',
        '-m', '512M'
    )

    if ($NoWhpx) {
        $qemuArgs += @('-accel', 'tcg,thread=multi')
    } else {
        $qemuArgs += @('-accel', 'whpx', '-accel', 'tcg,thread=multi')
    }

    $qemuArgs += @(
        '-drive', "file=$isoPath,if=none,id=cosmoscd,format=raw,readonly=on",
        '-device', 'ide-cd,drive=cosmoscd,bootindex=0',
        '-boot', 'd',
        '-no-reboot',
        '-no-shutdown',

        # Advertise target display resolution via VGA EDID with 64 MiB VRAM.
        '-vga', 'none',
        '-device', "VGA,vgamem_mb=64,edid=on,xres=$targetWidth,yres=$targetHeight",

        # Display UI: Use SDL for native window handling.
        '-display', 'sdl',

        '-device', 'ich9-ahci,id=ahci0'
    )

    if ($diskCExists) {
        $qemuArgs += @(
            '-drive', "file=$diskCPath,if=none,id=ahcidisk0,format=raw",
            '-device', 'ide-hd,drive=ahcidisk0,bus=ahci0.0'
        )
    }

    if ($diskDExists) {
        $qemuArgs += @(
            '-drive', "file=$diskDPath,if=none,id=ahcidisk1,format=raw",
            '-device', 'ide-hd,drive=ahcidisk1,bus=ahci0.1'
        )
    }

    if ($diskAExists) {
        $qemuArgs += @(
            '-drive', "file=$diskAPath,if=none,id=ahcidiskA,format=raw",
            '-device', 'ide-hd,drive=ahcidiskA,bus=ahci0.2'
        )
    }

    if (Test-Path -LiteralPath $seedImgPath) {
        $qemuArgs += @(
            '-drive', "file=$seedImgPath,if=none,id=ahcidisk2,format=raw,snapshot=on",
            '-device', 'ide-hd,drive=ahcidisk2,bus=ahci0.3'
        )
    }

    $qemuArgs += @('-serial', 'stdio')

    & $qemuExe @qemuArgs
}

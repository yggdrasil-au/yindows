param(
    [int]$Width = 0,
    [int]$Height = 0,
    [switch]$NoWhpx,
    [switch]$WithIso,
    [switch]$DiskOnly,
    [string]$DiskPath = '',
    [switch]$NoBuild,
    [ValidateSet('bios', 'uefi')]
    [string]$Firmware = 'bios',
    [switch]$Headless,
    [switch]$NoNetwork,
    [ValidateSet('e1000e', 'virtio-net')]
    [string]$NicModel = 'e1000e'
)

if ($WithIso -and $DiskOnly) {
    throw 'Cannot specify both -WithIso and -DiskOnly.'
}

$useDiskOnly = $false
if ($DiskOnly) {
    $useDiskOnly = $true
} elseif ($WithIso) {
    $useDiskOnly = $false
} else {
    if ([Console]::IsInputRedirected) {
        Write-Host 'Non-interactive input detected; defaulting to Live ISO + attached disks.'
        $useDiskOnly = $false
    } else {
        Write-Host ''
        Write-Host 'Select QEMU boot mode:'
        Write-Host '  [1] Live ISO + attached disks (default)'
        Write-Host '  [2] Disk only (no ISO - boot installed disk)'
        $choice = Read-Host 'Choice [1/2]'
        $useDiskOnly = ($choice.Trim() -eq '2')
    }
}

$shouldBuild = (-not $NoBuild) -and (-not $useDiskOnly)
if ($shouldBuild) {
    & "$PSScriptRoot\build.ps1"
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
} elseif ($useDiskOnly) {
    Write-Host 'Disk-only mode: skipping ISO build.'
}

$qemuRoot = Join-Path $env:LOCALAPPDATA 'Cosmos\Tools\qemu'
$qemuExe = Join-Path $qemuRoot 'bin\qemu-system-x86_64.exe'
$qemuShare = Join-Path $qemuRoot 'share\qemu'

if (-not (Test-Path -LiteralPath $qemuExe)) {
    throw "QEMU binary not found at '$qemuExe'."
}

$isoPath = $null
if (-not $useDiskOnly) {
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
}

$diskAPath = Join-Path $PSScriptRoot 'Drives\Fat.A.img'
$diskCPath = if ([string]::IsNullOrWhiteSpace($DiskPath)) {
    Join-Path $PSScriptRoot 'Drives\Fat.C.img'
} else {
    $DiskPath
}
$diskDPath = Join-Path $PSScriptRoot 'Drives\Fat.D.img'
$seedImgPath = Join-Path $PSScriptRoot 'Build\assets.seed.img'

$diskAExists = Test-Path -LiteralPath $diskAPath
$diskCExists = Test-Path -LiteralPath $diskCPath
$diskDExists = Test-Path -LiteralPath $diskDPath

if ($useDiskOnly -and -not $diskCExists) {
    throw "Disk-only mode requires a disk image at '$diskCPath'."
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

if ($Firmware -eq 'uefi') {
    $ovmfCandidates = @(
        (Join-Path $qemuShare 'edk2-x86_64-code.fd'),
        (Join-Path $qemuShare 'OVMF_CODE.fd'),
        (Join-Path $qemuRoot 'edk2-x86_64-code.fd')
    )
    $ovmfPath = $ovmfCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $ovmfPath) {
        throw "UEFI firmware image not found. Checked: $($ovmfCandidates -join ', ')."
    }
    $qemuArgs += @('-drive', "if=pflash,format=raw,readonly=on,file=$ovmfPath")
}

if (-not $useDiskOnly) {
    $qemuArgs += @(
        '-drive', "file=$isoPath,if=none,id=cosmoscd,format=raw,readonly=on",
        '-device', 'ide-cd,drive=cosmoscd,bootindex=0',
        '-boot', 'd'
    )
} else {
    $qemuArgs += @('-boot', 'c')
}

$qemuArgs += @(
    '-no-reboot',
    '-no-shutdown',

    # Advertise target display resolution via VGA EDID with 64 MiB VRAM.
    '-vga', 'none',
    '-device', "VGA,vgamem_mb=64,edid=on,xres=$targetWidth,yres=$targetHeight",

    # Display UI: Use SDL for native window handling (or headless when requested).
    '-display', $(if ($Headless) { 'none' } else { 'sdl' }),

    '-device', 'ich9-ahci,id=ahci0'
)

if ($diskCExists) {
    $qemuArgs += @(
        '-drive', "file=$diskCPath,if=none,id=ahcidisk0,format=raw",
        '-device', $(if ($useDiskOnly) { 'ide-hd,drive=ahcidisk0,bus=ahci0.0,bootindex=0' } else { 'ide-hd,drive=ahcidisk0,bus=ahci0.0' })
    )
}

if ($diskDExists -and [string]::IsNullOrWhiteSpace($DiskPath)) {
    $qemuArgs += @(
        '-drive', "file=$diskDPath,if=none,id=ahcidisk1,format=raw",
        '-device', 'ide-hd,drive=ahcidisk1,bus=ahci0.1'
    )
}

if ($diskAExists -and [string]::IsNullOrWhiteSpace($DiskPath)) {
    $qemuArgs += @(
        '-drive', "file=$diskAPath,if=none,id=ahcidiskA,format=raw",
        '-device', 'ide-hd,drive=ahcidiskA,bus=ahci0.2'
    )
}

if (-not $useDiskOnly -and (Test-Path -LiteralPath $seedImgPath)) {
    $qemuArgs += @(
        '-drive', "file=$seedImgPath,if=none,id=ahcidisk2,format=raw,snapshot=on",
        '-device', 'ide-hd,drive=ahcidisk2,bus=ahci0.3'
    )
}

if (-not $NoNetwork) {
    $nicDevice = if ($NicModel -eq 'virtio-net') { 'virtio-net-pci,netdev=net0' } else { 'e1000e,netdev=net0' }
    $qemuArgs += @(
        '-netdev', 'user,id=net0',
        '-device', $nicDevice
    )
}

$qemuArgs += @('-serial', 'stdio')

& $qemuExe @qemuArgs

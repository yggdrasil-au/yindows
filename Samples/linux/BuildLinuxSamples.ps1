#Requires -Version 7.0
$ErrorActionPreference = 'Stop'

$samplesDir = $PSScriptRoot
$binDir = Join-Path $samplesDir 'bin'
New-Item -ItemType Directory -Force -Path $binDir | Out-Null

$llvmCandidates = @(
    'B:\Installed_Apps\AppData_Local_Programs\Cosmos\Tools\llvm-tools\bin',
    (Join-Path $env:LOCALAPPDATA 'Cosmos\Tools\llvm-tools\bin')
)

$clang = (Get-Command clang -ErrorAction SilentlyContinue)?.Source
$lld = (Get-Command ld.lld -ErrorAction SilentlyContinue)?.Source

foreach ($dir in $llvmCandidates) {
    if (-not $clang -and (Test-Path -LiteralPath (Join-Path $dir 'clang.exe'))) {
        $clang = Join-Path $dir 'clang.exe'
    }
    if (-not $lld -and (Test-Path -LiteralPath (Join-Path $dir 'ld.lld.exe'))) {
        $lld = Join-Path $dir 'ld.lld.exe'
    }
}

if (-not $clang -or -not $lld) {
    throw "Could not find clang.exe / ld.lld.exe in PATH or Cosmos llvm-tools."
}

Write-Host "[LinuxSamples] clang : $clang"
Write-Host "[LinuxSamples] ld.lld: $lld"

$targets = @(
    @{ Source = 'hello_linux.c';     Output = 'hello_linux.elf';     Pie = $false },
    @{ Source = 'linux_fs.c';        Output = 'linux_fs.elf';        Pie = $false },
    @{ Source = 'linux_mem.c';       Output = 'linux_mem.elf';       Pie = $false },
    @{ Source = 'linux_sys_ext.c';   Output = 'linux_sys_ext.elf';   Pie = $false },
    @{ Source = 'linux_pipe_copy.c'; Output = 'linux_pipe_copy.elf'; Pie = $false },
    @{ Source = 'linux_pie_args.c';  Output = 'linux_pie_args.elf';  Pie = $true }
)

foreach ($t in $targets) {
    $srcPath = Join-Path $samplesDir $t.Source
    $objPath = Join-Path $binDir ($t.Output + '.o')
    $outPath = Join-Path $binDir $t.Output
    Write-Host "[LinuxSamples] Building $($t.Output) (PIE=$($t.Pie))..."

    $clangArgs = @(
        '--target=x86_64-unknown-linux-gnu',
        '-c',
        '-nostdlib',
        '-ffreestanding',
        '-fno-builtin',
        '-fno-stack-protector',
        '-fno-asynchronous-unwind-tables',
        '-mno-avx',
        '-mno-avx2',
        '-O2'
    )
    if ($t.Pie) {
        $clangArgs += '-fPIE'
    }
    $clangArgs += @('-o', $objPath, $srcPath)

    & $clang @clangArgs

    if ($LASTEXITCODE -ne 0) {
        throw "Failed compiling $($t.Source) (exit $LASTEXITCODE)."
    }

    $lldArgs = if ($t.Pie) {
        @('-pie', '-nostdlib', '--gc-sections', '-e', '_start', '-o', $outPath, $objPath)
    } else {
        @('-static', '-nostdlib', '--gc-sections', '-e', '_start', '-o', $outPath, $objPath)
    }

    & $lld @lldArgs

    if ($LASTEXITCODE -ne 0) {
        throw "Failed linking $($t.Output) (exit $LASTEXITCODE)."
    }

    Remove-Item -LiteralPath $objPath -Force -ErrorAction SilentlyContinue
    $size = (Get-Item -LiteralPath $outPath).Length
    Write-Host "[LinuxSamples]   -> $outPath ($size bytes)"
}

Write-Host "[LinuxSamples] Done! Run Tools/AssetSeeder to stage into YggdrasilOS." -ForegroundColor Green

# Linux ELF64 (`x86-64`) Sandbox Samples

Real static freestanding `x86-64` Linux ELF64 binaries compiled using the bundled Cosmos LLVM toolchain (`clang.exe --target=x86_64-unknown-linux-gnu` + `ld.lld.exe`) with zero Linux sysroot required.

## Samples

| File | Description |
| --- | --- |
| `hello_linux.c` -> `bin/hello_linux.elf` | Tests `uname`, `getpid`, `clock_gettime`, `getrandom`, `write`, `exit_group`, and prime counting. |
| `linux_fs.c` -> `bin/linux_fs.elf` | Tests `getcwd`, virtual `/etc/hostname` & `/proc/cpuinfo`, `mkdir`, `openat`, `write`, `fstat`, `lseek`, `read`, `getdents64`, and rootfs containment of `/../../../Windows/win_escape.txt`. |
| `linux_mem.c` -> `bin/linux_mem.elf` | Tests `brk`, `mmap`/`munmap`, `arch_prctl(ARCH_SET_FS/ARCH_GET_FS)` + `%fs:8` TLS reads, `writev`, `pipe`, `sysinfo`, and scalar SSE2 double math. |

## Build

```pwsh
.\Samples\linux\BuildLinuxSamples.ps1
.\tools\StageAssets.ps1
```

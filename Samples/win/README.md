# Windows PE32+ (`.exe`) Sandbox Samples

This folder contains minimal `#![no_std]` Rust programs compiled into **genuine Windows x86-64 PE32+ (`.exe`) binaries** using your local `rustc` and its bundled `lld-link.exe` (no Visual Studio or Windows SDK `.lib` files required).

## Samples

| File | Subsystem | Description |
| --- | --- | --- |
| `hello_win.rs` → `bin/hello_win.exe` | `CONSOLE` | Calls `kernel32.dll` (`GetStdHandle`, `WriteFile`, `ExitProcess`) and computes `1+2+...+10 = 55`. |
| `sandbox_io.rs` → `bin/sandbox_io.exe` | `CONSOLE` | Writes & reads `C:\Windows\win_test.txt` and prints `GetTickCount64()`. Inside YggdrasilOS, writes are transparently sandboxed to `C:\Yindows\Compat\Windows\sandbox_io\drive_c\Windows\win_test.txt`. |
| `msgbox_win.rs` → `bin/msgbox_win.exe` | `WINDOWS` | Calls `user32.dll!MessageBoxA` to display a native Windows GUI dialog inside YggdrasilOS. |

## Building

```pwsh
.\Samples\win\BuildWinSamples.ps1
dotnet run --project .\tools\AssetSeeder\AssetSeeder.csproj --no-restore
cosmos build
```

Because `hello_win.exe` and `sandbox_io.exe` are real Windows executables, you can also run `.\Samples\win\bin\hello_win.exe` directly on Windows 10/11 to compare output!

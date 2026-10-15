
./build.ps1
if ($LASTEXITCODE -eq 0) {
	#cosmos run --disk .\Fat.C.img --disk .\Fat.D.img
	# run manually
	$qemuArgs = @(
		'-L', 'C:\Users\samki\AppData\Local\Cosmos\Tools\qemu\share\qemu',
		'-M', 'q35',
		'-cpu', 'max',
		'-m', '512M',
		'-drive', 'file=A:\ReactOs\yggdrasilOS\output-x64\yggdrasilKernel.iso,if=none,id=cosmoscd,format=raw,readonly=on',
		'-device', 'ide-cd,drive=cosmoscd,bootindex=0',
		'-boot', 'd',
		'-no-reboot',
		'-no-shutdown',

		# 1. Emulated Hardware: Keep 'std' for Cosmos Canvas compatibility
		'-vga', 'std',

		# 2. Display UI: Use SDL or GTK for better window management.
		'-display', 'sdl',

		'-device', 'ich9-ahci,id=ahci0',
		'-drive', 'file=A:\ReactOs\yggdrasilOS\Fat.C.img,if=none,id=ahcidisk0,format=raw',
		'-device', 'ide-hd,drive=ahcidisk0,bus=ahci0.0',
		'-drive', 'file=A:\ReactOs\yggdrasilOS\Fat.D.img,if=none,id=ahcidisk1,format=raw',
		'-device', 'ide-hd,drive=ahcidisk1,bus=ahci0.1',
		'-serial', 'stdio'
	)
	& 'C:\Users\samki\AppData\Local\Cosmos\Tools\qemu\bin\qemu-system-x86_64.exe' @qemuArgs

}


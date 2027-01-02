using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Yggdrasil.AssetSeeder;

/// <summary>
/// Extracts host Windows 10 visual assets into a standalone 64 MiB FAT32 seed disk image.
/// </summary>
internal static class Program {
    /* :: :: Constants :: START :: */

    private const int WallpaperWidth = 1920;
    private const int WallpaperHeight = 1080;
    private const int IconSize = 32;
    private const int StartLogoSize = 64;
    private const string ManifestFileName = ".yggdrasil-seed-manifest.txt";

    private const uint ImageCursor = 2;
    private const uint LoadFromFile = 0x0010;
    private const uint DrawNormal = 0x0003;

    /* :: :: Constants :: END :: */
    // //
    /* :: :: Entry Point :: START :: */

    private static int Main(string[] args) {
        string windowsDir = ResolveWindowsDirectory();
        string outputPath = ResolveOutputPath(args);

        for (int index = 0; index < args.Length - 1; index++) {
            if (string.Equals(args[index], "--windir", StringComparison.OrdinalIgnoreCase)) {
                windowsDir = args[index + 1];
            }
        }

        Console.WriteLine($"[AssetSeeder] Windows directory: {windowsDir}");
        Console.WriteLine($"[AssetSeeder] Output seed image: {outputPath}");

        Fat32ImageBuilder builder = new();
        List<string> stagedPaths = new();

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "Fonts", "segoeui.ttf"),
            @"Windows\Fonts\segoeui.ttf",
            File.ReadAllBytes
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "Boot", "Fonts", "segoe_slboot.ttf"),
            @"Windows\Boot\Fonts\segoe_slboot.ttf",
            File.ReadAllBytes
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "Web", "Wallpaper", "Windows", "img0.jpg"),
            @"Windows\Web\Wallpaper\Windows\img0.png",
            path => RenderCoverPng(path, WallpaperWidth, WallpaperHeight)
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "Web", "Screen", "img100.jpg"),
            @"Windows\Web\Screen\img100.png",
            path => RenderCoverPng(path, WallpaperWidth, WallpaperHeight)
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "Cursors", "aero_arrow.cur"),
            @"Windows\Cursors\aero_arrow.png",
            path => RenderCursorPng(path, IconSize)
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "System32", "@WLOGO_96x96.png"),
            @"Windows\System32\start_logo.png",
            path => RenderScaledPng(path, StartLogoSize, StartLogoSize)
        );

        TryStageAsset(
            builder,
            stagedPaths,
            Path.Combine(windowsDir, "System32", "diskmgmt.msc"),
            @"Windows\System32\diskmgmt.msc",
            File.ReadAllBytes
        );

        StageGeneratedAsset(builder, stagedPaths, @"Yindows\Samples\hello.wasm", WasmSampleBuilder.BuildHelloWasm());
        StageGeneratedAsset(builder, stagedPaths, @"Yindows\Samples\sysinfo.wasm", WasmSampleBuilder.BuildSysInfoWasm());
        StageGeneratedAsset(builder, stagedPaths, @"Yindows\Samples\bounce.wasm", WasmSampleBuilder.BuildBounceGuiWasm());

        string winSamplesBin = ResolveSamplesBinDirectory("win");
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "hello_win.exe"), @"Yindows\Samples\Win\hello_win.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "sandbox_io.exe"), @"Yindows\Samples\Win\sandbox_io.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "msgbox_win.exe"), @"Yindows\Samples\Win\msgbox_win.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "win_sysinfo.exe"), @"Yindows\Samples\Win\win_sysinfo.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "win_canvas.exe"), @"Yindows\Samples\Win\win_canvas.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "win_extras.exe"), @"Yindows\Samples\Win\win_extras.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "win_nt_crt.exe"), @"Yindows\Samples\Win\win_nt_crt.exe", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(winSamplesBin, "win_crt_filemap.exe"), @"Yindows\Samples\Win\win_crt_filemap.exe", File.ReadAllBytes);

        string linuxSamplesBin = ResolveSamplesBinDirectory("linux");
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "hello_linux.elf"), @"Yindows\Samples\Linux\hello_linux.elf", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "linux_fs.elf"), @"Yindows\Samples\Linux\linux_fs.elf", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "linux_mem.elf"), @"Yindows\Samples\Linux\linux_mem.elf", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "linux_sys_ext.elf"), @"Yindows\Samples\Linux\linux_sys_ext.elf", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "linux_pipe_copy.elf"), @"Yindows\Samples\Linux\linux_pipe_copy.elf", File.ReadAllBytes);
        TryStageAsset(builder, stagedPaths, Path.Combine(linuxSamplesBin, "linux_pie_args.elf"), @"Yindows\Samples\Linux\linux_pie_args.elf", File.ReadAllBytes);

        string manifestContent = stagedPaths.Count == 0
            ? string.Empty
            : string.Join("\n", stagedPaths) + "\n";
        byte[] manifestBytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(manifestContent);
        builder.AddFile(ManifestFileName, manifestBytes);

        builder.WriteToFile(outputPath);

        string buildDir = Path.GetDirectoryName(outputPath) ?? Directory.GetCurrentDirectory();
        string liveAssetsDir = Path.Combine(buildDir, "LiveAssets");
        MirrorLiveAssetsDirectory(builder, stagedPaths, windowsDir, manifestBytes, liveAssetsDir);

        long imageBytes = new FileInfo(outputPath).Length;
        Console.WriteLine($"[AssetSeeder] Wrote {outputPath} ({imageBytes:N0} bytes, {stagedPaths.Count} staged assets).");
        return 0;
    }

    private static void MirrorLiveAssetsDirectory(
        Fat32ImageBuilder builder,
        IReadOnlyList<string> stagedPaths,
        string windowsDir,
        byte[] manifestBytes,
        string liveAssetsDir
    ) {
        if (Directory.Exists(liveAssetsDir)) {
            Directory.Delete(liveAssetsDir, recursive: true);
        }
        Directory.CreateDirectory(liveAssetsDir);
        File.WriteAllBytes(Path.Combine(liveAssetsDir, ManifestFileName), manifestBytes);

        void CopyLive(string srcPath, string relPath, Func<string, byte[]> converter) {
            if (!File.Exists(srcPath)) {
                return;
            }
            try {
                byte[] payload = converter(srcPath);
                string dest = Path.Combine(liveAssetsDir, relPath);
                string? dir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(dir)) {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllBytes(dest, payload);
            } catch (Exception ex) {
                Console.WriteLine($"[AssetSeeder][WARN] Failed mirroring live asset '{relPath}': {ex.Message}");
            }
        }

        CopyLive(Path.Combine(windowsDir, "Fonts", "segoeui.ttf"), @"Windows\Fonts\segoeui.ttf", File.ReadAllBytes);
        CopyLive(Path.Combine(windowsDir, "Boot", "Fonts", "segoe_slboot.ttf"), @"Windows\Boot\Fonts\segoe_slboot.ttf", File.ReadAllBytes);
        CopyLive(Path.Combine(windowsDir, "Web", "Wallpaper", "Windows", "img0.jpg"), @"Windows\Web\Wallpaper\Windows\img0.png", path => RenderCoverPng(path, WallpaperWidth, WallpaperHeight));
        CopyLive(Path.Combine(windowsDir, "Web", "Screen", "img100.jpg"), @"Windows\Web\Screen\img100.png", path => RenderCoverPng(path, WallpaperWidth, WallpaperHeight));
        CopyLive(Path.Combine(windowsDir, "Cursors", "aero_arrow.cur"), @"Windows\Cursors\aero_arrow.png", path => RenderCursorPng(path, IconSize));
        CopyLive(Path.Combine(windowsDir, "System32", "@WLOGO_96x96.png"), @"Windows\System32\start_logo.png", path => RenderScaledPng(path, StartLogoSize, StartLogoSize));
        CopyLive(Path.Combine(windowsDir, "System32", "diskmgmt.msc"), @"Windows\System32\diskmgmt.msc", File.ReadAllBytes);

        void WriteLiveGenerated(string relPath, byte[] payload) {
            string dest = Path.Combine(liveAssetsDir, relPath);
            string? dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllBytes(dest, payload);
        }

        WriteLiveGenerated(@"Yindows\Samples\hello.wasm", WasmSampleBuilder.BuildHelloWasm());
        WriteLiveGenerated(@"Yindows\Samples\sysinfo.wasm", WasmSampleBuilder.BuildSysInfoWasm());
        WriteLiveGenerated(@"Yindows\Samples\bounce.wasm", WasmSampleBuilder.BuildBounceGuiWasm());

        string winSamplesBin = ResolveSamplesBinDirectory("win");
        CopyLive(Path.Combine(winSamplesBin, "hello_win.exe"), @"Yindows\Samples\Win\hello_win.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "sandbox_io.exe"), @"Yindows\Samples\Win\sandbox_io.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "msgbox_win.exe"), @"Yindows\Samples\Win\msgbox_win.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "win_sysinfo.exe"), @"Yindows\Samples\Win\win_sysinfo.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "win_canvas.exe"), @"Yindows\Samples\Win\win_canvas.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "win_extras.exe"), @"Yindows\Samples\Win\win_extras.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "win_nt_crt.exe"), @"Yindows\Samples\Win\win_nt_crt.exe", File.ReadAllBytes);
        CopyLive(Path.Combine(winSamplesBin, "win_crt_filemap.exe"), @"Yindows\Samples\Win\win_crt_filemap.exe", File.ReadAllBytes);

        string linuxSamplesBin = ResolveSamplesBinDirectory("linux");
        CopyLive(Path.Combine(linuxSamplesBin, "hello_linux.elf"), @"Yindows\Samples\Linux\hello_linux.elf", File.ReadAllBytes);
        CopyLive(Path.Combine(linuxSamplesBin, "linux_fs.elf"), @"Yindows\Samples\Linux\linux_fs.elf", File.ReadAllBytes);
        CopyLive(Path.Combine(linuxSamplesBin, "linux_mem.elf"), @"Yindows\Samples\Linux\linux_mem.elf", File.ReadAllBytes);
        CopyLive(Path.Combine(linuxSamplesBin, "linux_sys_ext.elf"), @"Yindows\Samples\Linux\linux_sys_ext.elf", File.ReadAllBytes);
        CopyLive(Path.Combine(linuxSamplesBin, "linux_pipe_copy.elf"), @"Yindows\Samples\Linux\linux_pipe_copy.elf", File.ReadAllBytes);
        CopyLive(Path.Combine(linuxSamplesBin, "linux_pie_args.elf"), @"Yindows\Samples\Linux\linux_pie_args.elf", File.ReadAllBytes);

        Console.WriteLine($"[AssetSeeder] Mirrored {stagedPaths.Count} live backup asset(s) to {liveAssetsDir}");
    }

    /* :: :: Entry Point :: END :: */
    // //
    /* :: :: Asset Staging Helpers :: START :: */

    private static void StageGeneratedAsset(
        Fat32ImageBuilder builder,
        List<string> stagedPaths,
        string targetRelativePath,
        byte[] payload
    ) {
        builder.AddFile(targetRelativePath, payload);
        stagedPaths.Add(targetRelativePath);
        Console.WriteLine($"[AssetSeeder] Generated {targetRelativePath} ({payload.Length:N0} bytes)");
    }

    private static void TryStageAsset(
        Fat32ImageBuilder builder,
        List<string> stagedPaths,
        string sourcePath,
        string targetRelativePath,
        Func<string, byte[]> converter
    ) {
        if (!File.Exists(sourcePath)) {
            Console.WriteLine($"[AssetSeeder][WARN] Missing host asset '{sourcePath}'; skipping '{targetRelativePath}'.");
            return;
        }

        try {
            byte[] payload = converter(sourcePath);
            builder.AddFile(targetRelativePath, payload);
            stagedPaths.Add(targetRelativePath);
            Console.WriteLine($"[AssetSeeder] Staged {sourcePath} -> {targetRelativePath} ({payload.Length:N0} bytes)");
        } catch (IOException ex) {
            Console.WriteLine($"[AssetSeeder][WARN] I/O error reading '{sourcePath}': {ex.Message}");
        } catch (UnauthorizedAccessException ex) {
            Console.WriteLine($"[AssetSeeder][WARN] Access denied reading '{sourcePath}': {ex.Message}");
        } catch (ArgumentException ex) {
            Console.WriteLine($"[AssetSeeder][WARN] Invalid asset '{sourcePath}': {ex.Message}");
        } catch (Win32Exception ex) {
            Console.WriteLine($"[AssetSeeder][WARN] Win32 error rendering '{sourcePath}': {ex.Message}");
        } catch (ExternalException ex) {
            Console.WriteLine($"[AssetSeeder][WARN] GDI+ error encoding '{sourcePath}': {ex.Message}");
        } catch (InvalidOperationException ex) {
            Console.WriteLine($"[AssetSeeder][WARN] Failed staging '{sourcePath}': {ex.Message}");
        }
    }

    private static byte[] RenderCoverPng(string inputPath, int targetWidth, int targetHeight) {
        using Image source = Image.FromFile(inputPath);
        double sourceAspect = source.Width / (double)source.Height;
        double targetAspect = targetWidth / (double)targetHeight;

        int cropWidth;
        int cropHeight;
        int cropX;
        int cropY;

        if (sourceAspect > targetAspect) {
            cropHeight = source.Height;
            cropWidth = Math.Clamp((int)Math.Round(source.Height * targetAspect), 1, source.Width);
            cropX = (source.Width - cropWidth) / 2;
            cropY = 0;
        } else {
            cropWidth = source.Width;
            cropHeight = Math.Clamp((int)Math.Round(source.Width / targetAspect), 1, source.Height);
            cropX = 0;
            cropY = (source.Height - cropHeight) / 2;
        }

        using Bitmap output = new(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(output);
        ConfigureHighQualityGraphics(graphics, clearTransparent: false);

        using ImageAttributes wrapAttributes = new();
        wrapAttributes.SetWrapMode(WrapMode.TileFlipXY);

        Rectangle destinationRect = new(0, 0, targetWidth, targetHeight);
        graphics.DrawImage(
            source,
            destinationRect,
            cropX,
            cropY,
            cropWidth,
            cropHeight,
            GraphicsUnit.Pixel,
            wrapAttributes
        );

        return EncodePng(output);
    }

    private static byte[] RenderScaledPng(string inputPath, int targetWidth, int targetHeight) {
        using Image source = Image.FromFile(inputPath);
        using Bitmap output = new(targetWidth, targetHeight, PixelFormat.Format32bppArgb);
        using Graphics graphics = Graphics.FromImage(output);
        ConfigureHighQualityGraphics(graphics, clearTransparent: true);

        using ImageAttributes wrapAttributes = new();
        wrapAttributes.SetWrapMode(WrapMode.TileFlipXY);

        Rectangle destinationRect = new(0, 0, targetWidth, targetHeight);
        graphics.DrawImage(
            source,
            destinationRect,
            0,
            0,
            source.Width,
            source.Height,
            GraphicsUnit.Pixel,
            wrapAttributes
        );

        return EncodePng(output);
    }

    private static byte[] RenderCursorPng(string inputPath, int size) {
        nint cursorHandle = NativeMethods.LoadImage(nint.Zero, inputPath, ImageCursor, size, size, LoadFromFile);
        if (cursorHandle == nint.Zero) {
            int errorCode = Marshal.GetLastWin32Error();
            throw new Win32Exception(errorCode, $"LoadImage failed for '{inputPath}'.");
        }

        try {
            using Bitmap output = new(size, size, PixelFormat.Format32bppArgb);
            using Graphics graphics = Graphics.FromImage(output);
            graphics.Clear(Color.Transparent);

            nint hdc = graphics.GetHdc();
            try {
                if (!NativeMethods.DrawIconEx(hdc, 0, 0, cursorHandle, size, size, 0, nint.Zero, DrawNormal)) {
                    int errorCode = Marshal.GetLastWin32Error();
                    throw new Win32Exception(errorCode, $"DrawIconEx failed for '{inputPath}'.");
                }
            } finally {
                graphics.ReleaseHdc(hdc);
            }

            return EncodePng(output);
        } finally {
            NativeMethods.DestroyCursor(cursorHandle);
        }
    }

    private static void ConfigureHighQualityGraphics(Graphics graphics, bool clearTransparent) {
        if (clearTransparent) {
            graphics.Clear(Color.Transparent);
        }

        graphics.CompositingMode = CompositingMode.SourceCopy;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.SmoothingMode = SmoothingMode.HighQuality;
    }

    private static byte[] EncodePng(Bitmap bitmap) {
        using MemoryStream stream = new();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static string ResolveSamplesBinDirectory(string subFolder) {
        string? searchDir = Directory.GetCurrentDirectory();
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(searchDir); depth++) {
            string candidate = Path.Combine(searchDir, "Samples", subFolder, "bin");
            if (Directory.Exists(candidate)) {
                return candidate;
            }
            searchDir = Path.GetDirectoryName(searchDir);
        }
        return Path.Combine(Directory.GetCurrentDirectory(), "Samples", subFolder, "bin");
    }

    private static string ResolveWindowsDirectory() {
        string? windir = Environment.GetEnvironmentVariable("WINDIR");
        if (!string.IsNullOrWhiteSpace(windir) && Directory.Exists(windir)) {
            return windir;
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    }

    private static string ResolveOutputPath(string[] args) {
        for (int index = 0; index < args.Length - 1; index++) {
            if (string.Equals(args[index], "--output", StringComparison.OrdinalIgnoreCase)) {
                return Path.GetFullPath(args[index + 1]);
            }
        }

        string? searchDir = Directory.GetCurrentDirectory();
        for (int depth = 0; depth < 6 && !string.IsNullOrEmpty(searchDir); depth++) {
            if (File.Exists(Path.Combine(searchDir, "yggdrasilKernel.csproj"))) {
                return Path.Combine(searchDir, "Build", "assets.seed.img");
            }
            searchDir = Path.GetDirectoryName(searchDir);
        }

        return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "Build", "assets.seed.img"));
    }

    /* :: :: Asset Staging Helpers :: END :: */
    // //
    /* :: :: Native Interop :: START :: */

    private static class NativeMethods {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern nint LoadImage(
            nint instance,
            string name,
            uint type,
            int width,
            int height,
            uint loadFlags
        );

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool DrawIconEx(
            nint hdc,
            int xLeft,
            int yTop,
            nint icon,
            int width,
            int height,
            uint stepIfAniCur,
            nint hbrFlickerFreeDraw,
            uint flags
        );

        [DllImport("user32.dll", SetLastError = true)]
        internal static extern bool DestroyCursor(nint cursor);
    }

    /* :: :: Native Interop :: END :: */
}

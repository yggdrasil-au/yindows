#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Xunit;
using yggdrasilKernel.Contracts.Boot;
using yggdrasilKernel.Contracts.Kernel;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.OS.Execution;
using yggdrasilKernel.UI.Core;

namespace Yggdrasil.Core.Tests;

public sealed class ExecutionAndLayoutTests {
    /* :: :: BinaryHeaderDetector Tests :: START :: */

    [Fact]
    public void BinaryHeaderDetector_IdentifiesValidPe32AndPe32PlusHeaders() {
        BinaryHeaderDetector detector = new();

        byte[] pe32 = BuildPeHeader(machine: 0x014C, optionalMagic: 0x010B, subsystem: 2);
        ExecutableProbeInfo pe32Info = detector.InspectHeader(@"C:\app32.exe", pe32);
        Assert.Equal(ExecutableFormat.Pe32, pe32Info.Format);
        Assert.True(pe32Info.IsValidHeader);
        Assert.Equal("x86", pe32Info.TargetArchitecture);
        Assert.Equal("Windows GUI", pe32Info.SubsystemHint);

        byte[] pe64 = BuildPeHeader(machine: 0x8664, optionalMagic: 0x020B, subsystem: 3);
        ExecutableProbeInfo pe64Info = detector.InspectHeader(@"C:\app64.exe", pe64);
        Assert.Equal(ExecutableFormat.Pe32Plus, pe64Info.Format);
        Assert.True(pe64Info.IsValidHeader);
        Assert.Equal("x86-64", pe64Info.TargetArchitecture);
        Assert.Equal("Windows CUI", pe64Info.SubsystemHint);
    }

    [Fact]
    public void BinaryHeaderDetector_IdentifiesValidElf32AndElf64Headers() {
        BinaryHeaderDetector detector = new();

        byte[] elf32 = BuildElfHeader(eiClass: 1, elfType: 2, machine: 0x03);
        ExecutableProbeInfo elf32Info = detector.InspectHeader("/bin/app32", elf32);
        Assert.Equal(ExecutableFormat.Elf32, elf32Info.Format);
        Assert.True(elf32Info.IsValidHeader);
        Assert.Equal("x86", elf32Info.TargetArchitecture);
        Assert.Equal("ELF Executable", elf32Info.SubsystemHint);

        byte[] elf64 = BuildElfHeader(eiClass: 2, elfType: 3, machine: 0x3E);
        ExecutableProbeInfo elf64Info = detector.InspectHeader("/bin/app64", elf64);
        Assert.Equal(ExecutableFormat.Elf64, elf64Info.Format);
        Assert.True(elf64Info.IsValidHeader);
        Assert.Equal("x86-64", elf64Info.TargetArchitecture);
        Assert.Equal("ELF Shared Object", elf64Info.SubsystemHint);
    }

    [Fact]
    public void BinaryHeaderDetector_IdentifiesYappManifestWithOrWithoutBom() {
        BinaryHeaderDetector detector = new();

        byte[] yapp = Encoding.UTF8.GetBytes("# YAPP-MANIFEST\narch=ARM64\nsubsystem=Yggdrasil Console\n");
        ExecutableProbeInfo info = detector.InspectHeader(@"C:\apps\hello.yapp", yapp);
        Assert.Equal(ExecutableFormat.YggdrasilNativeManifest, info.Format);
        Assert.True(info.IsValidHeader);
        Assert.Equal("ARM64", info.TargetArchitecture);
        Assert.Equal("Yggdrasil Console", info.SubsystemHint);

        byte[] bomPrefix = new byte[] { 0xEF, 0xBB, 0xBF };
        byte[] body = Encoding.UTF8.GetBytes("# YAPP-MANIFEST\n");
        byte[] withBom = new byte[bomPrefix.Length + body.Length];
        Array.Copy(bomPrefix, 0, withBom, 0, bomPrefix.Length);
        Array.Copy(body, 0, withBom, bomPrefix.Length, body.Length);

        ExecutableProbeInfo bomInfo = detector.InspectHeader(@"C:\apps\default.yapp", withBom);
        Assert.Equal(ExecutableFormat.YggdrasilNativeManifest, bomInfo.Format);
        Assert.True(bomInfo.IsValidHeader);
        Assert.Equal("Neutral", bomInfo.TargetArchitecture);
    }

    [Fact]
    public void BinaryHeaderDetector_HandlesUnknownZeroByteTruncatedAndOverflowElfanewWithoutThrowing() {
        BinaryHeaderDetector detector = new();

        ExecutableProbeInfo emptyInfo = detector.InspectHeader("empty.bin", Array.Empty<byte>());
        Assert.Equal(ExecutableFormat.Unknown, emptyInfo.Format);
        Assert.False(emptyInfo.IsValidHeader);

        ExecutableProbeInfo unknownText = detector.InspectHeader("readme.txt", Encoding.UTF8.GetBytes("Plain text file"));
        Assert.Equal(ExecutableFormat.Unknown, unknownText.Format);
        Assert.False(unknownText.IsValidHeader);

        ExecutableProbeInfo tinyMz = detector.InspectHeader("tiny.exe", new byte[] { (byte)'M', (byte)'Z', 0x00 });
        Assert.Equal(ExecutableFormat.Unknown, tinyMz.Format);
        Assert.False(tinyMz.IsValidHeader);

        ExecutableProbeInfo tinyElf = detector.InspectHeader("tiny.elf", new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2 });
        Assert.Equal(ExecutableFormat.Unknown, tinyElf.Format);
        Assert.False(tinyElf.IsValidHeader);

        ExecutableProbeInfo truncatedElf64 = detector.InspectHeader("trunc64.elf", new byte[] {
            0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0,
            0, 0, 0, 0, 0, 0, 0, 0,
            2, 0, 0x3E, 0,
        });
        Assert.Equal(ExecutableFormat.Elf64, truncatedElf64.Format);
        Assert.False(truncatedElf64.IsValidHeader);
        Assert.Equal("x86-64", truncatedElf64.TargetArchitecture);

        byte[] overflowElfanew = new byte[128];
        overflowElfanew[0] = (byte)'M';
        overflowElfanew[1] = (byte)'Z';
        WriteUInt32Le(overflowElfanew, 0x3C, 0xFFFFFFFFu);
        ExecutableProbeInfo overflowInfo = detector.InspectHeader("overflow.exe", overflowElfanew);
        Assert.Equal(ExecutableFormat.Unknown, overflowInfo.Format);
        Assert.False(overflowInfo.IsValidHeader);

        byte[] lowElfanew = new byte[128];
        lowElfanew[0] = (byte)'M';
        lowElfanew[1] = (byte)'Z';
        WriteUInt32Le(lowElfanew, 0x3C, 16u);
        ExecutableProbeInfo lowInfo = detector.InspectHeader("low.exe", lowElfanew);
        Assert.Equal(ExecutableFormat.Unknown, lowInfo.Format);
        Assert.False(lowInfo.IsValidHeader);
    }

    /* :: :: BinaryHeaderDetector Tests :: END :: */
    // //
    /* :: :: ExecutableDispatcher Tests :: START :: */

    [Fact]
    public void ExecutableDispatcher_DispatchesSupportedFormatsToExpectedPersonalities() {
        InMemoryHeaderFs fs = new();
        fs.Files[@"C:\pe32.exe"] = BuildPeHeader(0x014C, 0x010B, 2);
        fs.Files[@"C:\pe64.exe"] = BuildPeHeader(0x8664, 0x020B, 3);
        fs.Files[@"C:\elf32"] = BuildElfHeader(1, 2, 0x03);
        fs.Files[@"C:\elf64"] = BuildElfHeader(2, 2, 0x3E);
        fs.Files[@"C:\app.yapp"] = Encoding.UTF8.GetBytes("# YAPP-MANIFEST\narch=x86-64\n");
        fs.Files[@"C:\notes.txt"] = Encoding.UTF8.GetBytes("hello");
        fs.Files[@"C:\bad.elf"] = new byte[] { 0x7F, (byte)'E', (byte)'L', (byte)'F', 2, 1, 1, 0, 0, 0 };

        BinaryHeaderDetector detector = new(fs);
        ExecutableDispatcher dispatcher = new(detector);

        ExecutionDispatchResult pe32Result = dispatcher.Dispatch(@"C:\pe32.exe");
        Assert.True(pe32Result.Handled);
        Assert.Equal("Windows PE", pe32Result.PersonalityName);
        Assert.Equal(ExecutionStatus.NotExecutedInPhase1, pe32Result.Status);

        ExecutionDispatchResult pe64Result = dispatcher.Dispatch(@"C:\pe64.exe");
        Assert.True(pe64Result.Handled);
        Assert.Equal("Windows PE", pe64Result.PersonalityName);
        Assert.Equal(ExecutionStatus.NotExecutedInPhase1, pe64Result.Status);

        ExecutionDispatchResult elf32Result = dispatcher.Dispatch(@"C:\elf32");
        Assert.True(elf32Result.Handled);
        Assert.Equal("Linux ELF", elf32Result.PersonalityName);
        Assert.Equal(ExecutionStatus.NotExecutedInPhase1, elf32Result.Status);

        ExecutionDispatchResult elf64Result = dispatcher.Dispatch(@"C:\elf64");
        Assert.True(elf64Result.Handled);
        Assert.Equal("Linux ELF", elf64Result.PersonalityName);
        Assert.Equal(ExecutionStatus.NotExecutedInPhase1, elf64Result.Status);

        ExecutionDispatchResult yappResult = dispatcher.Dispatch(@"C:\app.yapp");
        Assert.True(yappResult.Handled);
        Assert.Equal("Yggdrasil Native", yappResult.PersonalityName);
        Assert.Equal(ExecutionStatus.NotExecutedInPhase1, yappResult.Status);

        ExecutionDispatchResult unknownResult = dispatcher.Dispatch(@"C:\notes.txt");
        Assert.False(unknownResult.Handled);
        Assert.Equal("None", unknownResult.PersonalityName);
        Assert.Equal(ExecutionStatus.UnsupportedFormat, unknownResult.Status);

        ExecutionDispatchResult badElfResult = dispatcher.Dispatch(@"C:\bad.elf");
        Assert.True(badElfResult.Handled);
        Assert.Equal("Linux ELF", badElfResult.PersonalityName);
        Assert.Equal(ExecutionStatus.InvalidImage, badElfResult.Status);
    }

    /* :: :: ExecutableDispatcher Tests :: END :: */
    // //
    /* :: :: LayoutPrimitives & FallbackAssets Tests :: START :: */

    [Theory]
    [InlineData(1280, 720, 100)]
    [InlineData(1920, 1080, 100)]
    [InlineData(2560, 1440, 125)]
    [InlineData(3840, 2160, 175)]
    public void UiScaling_And_LockScreenLayout_ScaleProportionallyWithoutOverlap(
        int width,
        int height,
        int expectedScale
    ) {
        Assert.Equal(expectedScale, UiScaling.ComputeScalePercent(width, height));

        LockScreenLayout layout = LockScreenLayout.Create(width, height);
        Assert.Equal(expectedScale, layout.ScalePercent);
        Assert.Equal(new UiRect(0, 0, width, height), layout.ScreenBounds);
        Assert.True(layout.ClockFontSize >= UiScaling.MinCrispFontPx);
        Assert.True(layout.DateFontSize >= UiScaling.MinCrispFontPx);
        Assert.True(layout.HintFontSize >= UiScaling.MinCrispFontPx);

        Assert.True(layout.ScreenBounds.Contains(layout.ClockRect.X, layout.ClockRect.Y));
        Assert.True(layout.ScreenBounds.Contains(layout.DateRect.X, layout.DateRect.Y));
        Assert.True(layout.ScreenBounds.Contains(layout.HintRect.X, layout.HintRect.Y));

        Assert.False(layout.ClockRect.Intersects(layout.DateRect));
        Assert.False(layout.DateRect.Intersects(layout.HintRect));

        Assert.True(layout.ClockAreaRect.Contains(layout.ClockRect.X, layout.ClockRect.Y));
        Assert.True(layout.ClockAreaRect.Contains(layout.DateRect.X, layout.DateRect.Bottom - 1));
        Assert.False(layout.ClockAreaRect.Contains(layout.ClockRect.X - 1, layout.ClockRect.Y));
        Assert.False(layout.ClockAreaRect.Contains(layout.ClockAreaRect.Right, layout.ClockRect.Y));
    }

    [Theory]
    [InlineData(1280, 720)]
    [InlineData(1920, 1080)]
    [InlineData(2560, 1440)]
    public void LoginScreenLayout_HitTesting_ValidatesScaledPositiveAndNegativeBoundaries(int width, int height) {
        LoginScreenLayout layout = LoginScreenLayout.Create(width, height, 3);
        Assert.Equal(3, layout.AccountItemRects.Length);
        Assert.True(layout.SmallFontSize >= UiScaling.MinCrispFontPx);
        Assert.True(layout.ControlFontSize >= UiScaling.MinCrispFontPx);

        for (int index = 0; index < layout.AccountItemRects.Length; index++) {
            UiRect item = layout.AccountItemRects[index];
            Assert.Equal(LoginHitTarget.AccountItem, layout.HitTest(item.X, item.Y, false, out int hitIdx));
            Assert.Equal(index, hitIdx);

            Assert.Equal(LoginHitTarget.AccountItem, layout.HitTest(item.Right - 1, item.Bottom - 1, true, out hitIdx));
            Assert.Equal(index, hitIdx);

            Assert.Equal(LoginHitTarget.None, layout.HitTest(item.Right, item.Y, false, out _));
            Assert.Equal(LoginHitTarget.None, layout.HitTest(item.X, item.Bottom, false, out _));
        }

        UiRect pwdInput = layout.PasswordInputRect;
        UiRect pwdSubmit = layout.PasswordSubmitRect;
        UiRect signIn = layout.SignInButtonRect;

        Assert.Equal(LoginHitTarget.PasswordBox, layout.HitTest(pwdInput.X, pwdInput.Y, hasPassword: true, out _));
        Assert.Equal(LoginHitTarget.SubmitPassword, layout.HitTest(pwdSubmit.X, pwdSubmit.Y, hasPassword: true, out _));
        Assert.Equal(LoginHitTarget.None, layout.HitTest(pwdSubmit.Right, pwdSubmit.Y, hasPassword: true, out _));

        Assert.Equal(LoginHitTarget.SignInButton, layout.HitTest(signIn.X, signIn.Y, hasPassword: false, out _));
        Assert.Equal(LoginHitTarget.None, layout.HitTest(signIn.Right, signIn.Y, hasPassword: false, out _));
        Assert.Equal(LoginHitTarget.None, layout.HitTest(pwdSubmit.X, pwdSubmit.Y, hasPassword: false, out _));

        UiRect retBtn = layout.ReturnToPreOsButtonRect;
        UiRect shutBtn = layout.ShutdownButtonRect;
        Assert.False(retBtn.Intersects(shutBtn));
        Assert.Equal(LoginHitTarget.ReturnToPreOs, layout.HitTest(retBtn.X, retBtn.Y, true, out _));
        Assert.Equal(LoginHitTarget.ReturnToPreOs, layout.HitTest(retBtn.Right - 1, retBtn.Bottom - 1, false, out _));
        Assert.Equal(LoginHitTarget.None, layout.HitTest(retBtn.X - 1, retBtn.Y, false, out _));

        Assert.Equal(LoginHitTarget.Shutdown, layout.HitTest(shutBtn.X, shutBtn.Y, true, out _));
        Assert.Equal(LoginHitTarget.Shutdown, layout.HitTest(shutBtn.Right - 1, shutBtn.Bottom - 1, false, out _));
        Assert.Equal(LoginHitTarget.None, layout.HitTest(shutBtn.Right, shutBtn.Y, false, out _));
    }

    [Fact]
    public void UiScaling_SupportsEdidPpiAndCustomScaleOverrides() {
        // 2560x1440 at 65x36 cm (~101 PPI) resolves to 100% Auto.
        Assert.Equal(100, UiScaling.ComputeAutoScalePercent(2560, 1440, 65, 36));
        // 3840x2160 at 60x34 cm (~162 PPI) resolves to 150% Auto.
        Assert.Equal(150, UiScaling.ComputeAutoScalePercent(3840, 2160, 60, 34));
        // Custom override takes precedence and clamps to [75..250].
        Assert.Equal(125, UiScaling.ResolveScalePercent(2560, 1440, 125, 65, 36));
        Assert.Equal(200, UiScaling.ResolveScalePercent(1920, 1080, 200));
        Assert.Equal(250, UiScaling.ResolveScalePercent(1920, 1080, 400));

        DesktopLayout desktop = DesktopLayout.Create(2560, 1440, scalePercentOverride: 150);
        Assert.Equal(150, desktop.ScalePercent);
        Assert.Equal(66, desktop.TaskbarHeight);
        Assert.Equal(72, desktop.StartButtonWidth);

        LockScreenLayout lockLayout = LockScreenLayout.Create(2560, 1440, scalePercentOverride: 150);
        Assert.Equal(150, lockLayout.ScalePercent);
    }

    [Theory]
    [InlineData(1280, 720, 44, 48)]
    [InlineData(1920, 1080, 44, 48)]
    [InlineData(2560, 1440, 55, 60)]
    public void DesktopLayout_HitTesting_ValidatesScaledTaskbarStartMenuAndBoundaries(
        int width,
        int height,
        int expectedTaskbarHeight,
        int expectedStartWidth
    ) {
        DesktopLayout layout = DesktopLayout.Create(width, height);

        Assert.Equal(expectedTaskbarHeight, layout.TaskbarHeight);
        Assert.Equal(expectedStartWidth, layout.StartButtonWidth);
        Assert.Equal(new UiRect(0, height - expectedTaskbarHeight, width, expectedTaskbarHeight), layout.TaskbarRect);
        Assert.Equal(new UiRect(0, height - expectedTaskbarHeight, expectedStartWidth, expectedTaskbarHeight), layout.StartButtonRect);
        Assert.Equal(height - expectedTaskbarHeight, layout.TrayClockRect.Y);
        Assert.Equal(width, layout.TrayClockRect.Right);
        Assert.Equal(expectedTaskbarHeight, layout.TrayClockRect.Height);
        Assert.True(layout.TrayTimeFontSize >= UiScaling.MinCrispFontPx);
        Assert.True(layout.TrayDateFontSize >= UiScaling.MinCrispFontPx);

        Assert.Equal(DesktopHitTarget.StartButton, layout.HitTest(0, layout.TaskbarRect.Y, isStartMenuOpen: false));
        Assert.Equal(DesktopHitTarget.StartButton, layout.HitTest(expectedStartWidth - 1, height - 1, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.None, layout.HitTest(expectedStartWidth, layout.TaskbarRect.Y, isStartMenuOpen: false));
        Assert.Equal(DesktopHitTarget.None, layout.HitTest(layout.LockButtonRect.X, layout.LockButtonRect.Y, isStartMenuOpen: false));

        Assert.Equal(DesktopHitTarget.LockAction, layout.HitTest(layout.LockButtonRect.X, layout.LockButtonRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.SignOutAction, layout.HitTest(layout.SignOutButtonRect.X, layout.SignOutButtonRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.BootMenuAction, layout.HitTest(layout.BootMenuButtonRect.X, layout.BootMenuButtonRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.ReturnToPreOsAction, layout.HitTest(layout.ReturnToPreOsButtonRect.X, layout.ReturnToPreOsButtonRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.RestartAction, layout.HitTest(layout.RestartButtonRect.X, layout.RestartButtonRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.ShutdownAction, layout.HitTest(layout.ShutdownButtonRect.X, layout.ShutdownButtonRect.Y, isStartMenuOpen: true));

        Assert.Equal(layout.StartMenuRect.Width, layout.AppsPlaceholderRect.Width);
        Assert.True(layout.StartMenuRect.Width >= UiScaling.Scale(500, layout.ScalePercent));
        Assert.True(layout.StartFooterRect.Y >= layout.AppsPlaceholderRect.Bottom);

        UiRect[] quickButtons = {
            layout.LockButtonRect,
            layout.SignOutButtonRect,
            layout.BootMenuButtonRect,
            layout.ReturnToPreOsButtonRect,
            layout.RestartButtonRect,
            layout.ShutdownButtonRect,
        };
        for (int i = 0; i < quickButtons.Length; i++) {
            UiRect btn = quickButtons[i];
            Assert.True(btn.X >= layout.StartFooterRect.X && btn.Right <= layout.StartFooterRect.Right);
            Assert.True(btn.Y >= layout.StartFooterRect.Y && btn.Bottom <= layout.StartFooterRect.Bottom);
            Assert.True(btn.X >= layout.StartMenuRect.X && btn.Right <= layout.StartMenuRect.Right);
            Assert.True(btn.Y >= layout.StartMenuRect.Y && btn.Bottom <= layout.StartMenuRect.Bottom);
            for (int j = i + 1; j < quickButtons.Length; j++) {
                Assert.False(btn.Intersects(quickButtons[j]));
            }
        }

        Assert.Equal(DesktopHitTarget.StartMenuBody, layout.HitTest(layout.AppsPlaceholderRect.X, layout.AppsPlaceholderRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.StartMenuBody, layout.HitTest(layout.UserBadgeRect.X, layout.UserBadgeRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.OutsideStartMenu, layout.HitTest(layout.StartMenuRect.Right, layout.StartMenuRect.Y, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.OutsideStartMenu, layout.HitTest(width / 2, height / 2, isStartMenuOpen: true));
        Assert.Equal(DesktopHitTarget.OutsideStartMenu, layout.HitTest(layout.TrayClockRect.X, layout.TrayClockRect.Y, isStartMenuOpen: true));
    }

    [Fact]
    public void SampleBilinearPremultiplied_PreservesWindowsBlueAndWhiteWithoutOverflow() {
        int windowsBlue = unchecked((int)0xFF0078D4u);
        int white = unchecked((int)0xFFFFFFFFu);
        int transparent = 0x00000000;

        Assert.Equal(windowsBlue, FallbackAssets.SampleBilinearPremultiplied(windowsBlue, windowsBlue, windowsBlue, windowsBlue, 128, 128));
        Assert.Equal(windowsBlue, FallbackAssets.SampleBilinearPremultiplied(windowsBlue, windowsBlue, windowsBlue, windowsBlue, 64, 192));
        Assert.Equal(white, FallbackAssets.SampleBilinearPremultiplied(white, white, white, white, 128, 128));
        Assert.Equal(white, FallbackAssets.SampleBilinearPremultiplied(white, white, white, white, 200, 100));

        int blended = FallbackAssets.SampleBilinearPremultiplied(windowsBlue, transparent, windowsBlue, transparent, 128, 0);
        int outA = blended >>> 24;
        int outR = (blended >> 16) & 0xFF;
        int outG = (blended >> 8) & 0xFF;
        int outB = blended & 0xFF;
        Assert.InRange(outA, 126, 130);
        Assert.Equal(0, outR);
        Assert.Equal(120, outG);
        Assert.Equal(212, outB);
    }

    [Fact]
    public void FallbackAssets_ProvidesValidIconsAndInvariantFormatting() {
        Assert.Equal(FallbackAssets.CursorWidth * FallbackAssets.CursorHeight, FallbackAssets.CursorPixels.Length);
        Assert.Equal(FallbackAssets.StartLogoWidth * FallbackAssets.StartLogoHeight, FallbackAssets.StartLogoPixels.Length);

        DateTime sampleMorning = new(2026, 12, 12, 9, 5, 0, DateTimeKind.Unspecified);
        DateTime sampleAfternoon = new(2026, 12, 12, 13, 45, 0, DateTimeKind.Unspecified);
        DateTime sampleMidnight = new(2026, 12, 12, 0, 0, 0, DateTimeKind.Unspecified);
        DateTime sampleTray = new(2026, 12, 17, 13, 5, 9, DateTimeKind.Unspecified);
        Assert.Equal("9:05 AM", FallbackAssets.FormatTimeHm(sampleMorning));
        Assert.Equal("1:45 PM", FallbackAssets.FormatTimeHm(sampleAfternoon));
        Assert.Equal("12:00 AM", FallbackAssets.FormatTimeHm(sampleMidnight));
        Assert.Equal("09:05", FallbackAssets.FormatTimeHm(sampleMorning, use24Hour: true));
        Assert.Equal("09:05:00 AM", FallbackAssets.FormatTimeHms(sampleMorning));
        Assert.Equal("01:45:00 PM", FallbackAssets.FormatTimeHms(sampleAfternoon));
        Assert.Equal("12:00:00 AM", FallbackAssets.FormatTimeHms(sampleMidnight));
        Assert.Equal("13:05:09", FallbackAssets.FormatTimeHms(sampleTray, use24Hour: true));
        Assert.Equal("Saturday, December 12", FallbackAssets.FormatLockDate(sampleMorning));
        Assert.Equal("17/12/2026", FallbackAssets.FormatTrayDate(sampleTray));
    }

    [Theory]
    [InlineData("1920x1080", 1920, 1080)]
    [InlineData("2560X1440", 2560, 1440)]
    [InlineData(" 1280x720 ", 1280, 720)]
    [InlineData("640x480", 640, 480)]
    [InlineData("3840x2400", 3840, 2400)]
    public void DisplayResolution_TryParse_AcceptsValidDimensions(string input, int expectedWidth, int expectedHeight) {
        bool ok = DisplayResolution.TryParse(input, out int width, out int height);

        Assert.True(ok);
        Assert.Equal(expectedWidth, width);
        Assert.Equal(expectedHeight, height);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1920")]
    [InlineData("1920x")]
    [InlineData("x1080")]
    [InlineData("abcxdef")]
    [InlineData("320x200")]
    [InlineData("9999x9999")]
    public void DisplayResolution_TryParse_RejectsInvalidOrOutOfRange(string? input) {
        bool ok = DisplayResolution.TryParse(input, out int width, out int height);

        Assert.False(ok);
        Assert.Equal(0, width);
        Assert.Equal(0, height);
    }

    /* :: :: LayoutPrimitives & FallbackAssets Tests :: END :: */
    // //
    /* :: :: Binary Builders & Test Doubles :: START :: */

    private static byte[] BuildPeHeader(ushort machine, ushort optionalMagic, ushort subsystem) {
        byte[] bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        const int peOffset = 0x80;
        WriteUInt32Le(bytes, 0x3C, peOffset);

        bytes[peOffset] = (byte)'P';
        bytes[peOffset + 1] = (byte)'E';
        bytes[peOffset + 2] = 0;
        bytes[peOffset + 3] = 0;

        WriteUInt16Le(bytes, peOffset + 4, machine);
        WriteUInt16Le(bytes, peOffset + 20, 96);
        WriteUInt16Le(bytes, peOffset + 24, optionalMagic);
        WriteUInt16Le(bytes, peOffset + 24 + 68, subsystem);
        return bytes;
    }

    private static byte[] BuildElfHeader(byte eiClass, ushort elfType, ushort machine) {
        byte[] bytes = new byte[64];
        bytes[0] = 0x7F;
        bytes[1] = (byte)'E';
        bytes[2] = (byte)'L';
        bytes[3] = (byte)'F';
        bytes[4] = eiClass;
        bytes[5] = 1; // Little-endian
        bytes[6] = 1; // EV_CURRENT
        WriteUInt16Le(bytes, 16, elfType);
        WriteUInt16Le(bytes, 18, machine);
        return bytes;
    }

    private static void WriteUInt16Le(byte[] buffer, int offset, ushort value) {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
    }

    private static void WriteUInt32Le(byte[] buffer, int offset, uint value) {
        buffer[offset] = (byte)value;
        buffer[offset + 1] = (byte)(value >> 8);
        buffer[offset + 2] = (byte)(value >> 16);
        buffer[offset + 3] = (byte)(value >> 24);
    }

    private sealed class InMemoryHeaderFs : IFileSystemService {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool FileExists(string path) => Files.ContainsKey(path);
        public bool DirectoryExists(string path) => true;
        public void EnsureDirectory(string path) { }
        public long GetFileLength(string path) => Files.TryGetValue(path, out byte[]? data) ? data.Length : 0L;
        public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));
        public void WriteAllText(string path, string content) => Files[path] = Encoding.UTF8.GetBytes(content);

        public byte[] ReadAllBytes(string path) {
            if (!Files.TryGetValue(path, out byte[]? data)) {
                throw new FileNotFoundException("Not found", path);
            }
            return data;
        }

        public byte[] ReadHeaderBytes(string path, int maxBytes) {
            byte[] data = ReadAllBytes(path);
            int len = Math.Min(data.Length, maxBytes);
            byte[] result = new byte[len];
            Array.Copy(data, 0, result, 0, len);
            return result;
        }

        public void WriteAllBytes(string path, byte[] bytes) => Files[path] = bytes;
        public void CopyFile(string sourcePath, string destinationPath, bool overwrite = false) => Files[destinationPath] = ReadAllBytes(sourcePath);
        public void MoveFile(string sourcePath, string destinationPath, bool overwrite = false) { Files[destinationPath] = ReadAllBytes(sourcePath); Files.Remove(sourcePath); }
        public void DeleteFile(string path) => Files.Remove(path);
        public void DeleteDirectory(string path, bool recursive = false) { }
        public string[] GetFiles(string path, string searchPattern = "*") => Array.Empty<string>();
        public string[] GetDirectories(string path, string searchPattern = "*") => Array.Empty<string>();
    }

    /* :: :: Binary Builders & Test Doubles :: END :: */
}

#nullable enable
using System;
using System.Collections.Generic;
using Xunit;
using yggdrasilKernel.Contracts.Kernel;

namespace Yggdrasil.Core.Tests;

public sealed class DriveLetterAndBootloaderTests {
    [Fact]
    public void DriveLetterPolicy_AlwaysAssignsCToBootedOs_AndPreservesSecondarySelfTagWithBackupLetter() {
        const ulong secondaryKey = 0x1111222233334444UL;
        const ulong bootedOsKey = 0xAAAABBBBCCCCDDDDUL;

        // Secondary drive appears FIRST and claims SELF|C, booted OS appears SECOND.
        VolumeAssignmentInput[] inputs = new[] {
            new VolumeAssignmentInput(secondaryKey, 0x101, 2048, 209709056, SelfLetter: "C", IsReadOnly: false, IsOptical: false, IsBootedOs: false),
            new VolumeAssignmentInput(bootedOsKey, 0x202, 411648, 209301504, SelfLetter: "C", IsReadOnly: false, IsOptical: false, IsBootedOs: true),
            new VolumeAssignmentInput(0x5555666677778888UL, 0x303, 0, 10337, SelfLetter: null, IsReadOnly: true, IsOptical: true, IsBootedOs: false)
        };

        VolumeAssignmentResult firstBoot = DriveLetterPolicy.Resolve(inputs, Array.Empty<PersistedDriveMapping>());

        Assert.Equal("C", firstBoot.AssignedLetters[1]); // Booted OS MUST get C
        Assert.Equal("D", firstBoot.AssignedLetters[0]); // Secondary SELF|C gets backup D
        Assert.True(firstBoot.PreserveOriginalSelfTag[0]); // Secondary SELF|C on disk stays intact!
        Assert.False(firstBoot.PreserveOriginalSelfTag[1]);
        Assert.Equal("E", firstBoot.AssignedLetters[2]); // Optical ISO gets transient E

        // Optical volume must NOT pollute central persisted records.
        Assert.Equal(2, firstBoot.UpdatedCentralRecords.Count);
        Assert.Contains(firstBoot.UpdatedCentralRecords, r => r.VolumeKey == bootedOsKey && r.Letter == "C" && r.IsBootedOs);
        Assert.Contains(firstBoot.UpdatedCentralRecords, r => r.VolumeKey == secondaryKey && r.Letter == "D" && !r.IsBootedOs);

        // Second boot with persisted central records reuses exact backup letter D for the secondary volume.
        VolumeAssignmentResult secondBoot = DriveLetterPolicy.Resolve(inputs, firstBoot.UpdatedCentralRecords);
        Assert.Equal("C", secondBoot.AssignedLetters[1]);
        Assert.Equal("D", secondBoot.AssignedLetters[0]);
        Assert.True(secondBoot.PreserveOriginalSelfTag[0]);
    }

    [Fact]
    public void DriveLetterPolicy_ReservesLettersForOfflinePersistedEntries() {
        List<PersistedDriveMapping> central = new() {
            new PersistedDriveMapping(0xAAAABBBBCCCCDDDDUL, 411648, 209301504, "C", IsOnline: false, IsBootedOs: false),
            new PersistedDriveMapping(0x9999888877776666UL, 2048, 1000000, "D", IsOnline: false, IsBootedOs: false)
        };

        VolumeAssignmentInput[] inputs = new[] {
            new VolumeAssignmentInput(0xAAAABBBBCCCCDDDDUL, 0, 411648, 209301504, "C", false, false, IsBootedOs: true),
            new VolumeAssignmentInput(0x123456789ABCDEF0UL, 0, 2048, 500000, null, false, false, IsBootedOs: false)
        };

        VolumeAssignmentResult result = DriveLetterPolicy.Resolve(inputs, central);
        Assert.Equal("C", result.AssignedLetters[0]);
        Assert.Equal("E", result.AssignedLetters[1]); // D stayed reserved for offline drive!
        Assert.Equal(3, result.UpdatedCentralRecords.Count);
    }

    [Fact]
    public void LimineBiosBootPatcher_PreservesTimestampAndPartitionTable_AndWritesStage2Offset() {
        byte[] existingLba0 = new byte[512];
        for (int i = 0; i < 6; i++) {
            existingLba0[218 + i] = (byte)(0xA0 + i);
        }
        for (int i = 0; i < 70; i++) {
            existingLba0[440 + i] = (byte)(0x30 + (i % 10));
        }

        byte[] limineHdd = new byte[2048];
        limineHdd[0] = 0xEB;
        limineHdd[1] = 0x3C;
        limineHdd[3] = (byte)'L';
        limineHdd[4] = (byte)'I';
        limineHdd[5] = (byte)'M';

        const ulong stage2Offset = 206848UL * 512UL; // 0x06500000
        byte[] patched = LimineBiosBootPatcher.PatchLba0(existingLba0, limineHdd, stage2Offset);

        Assert.Equal(512, patched.Length);
        Assert.Equal(0xEB, patched[0]);
        Assert.Equal((byte)'L', patched[3]);
        Assert.Equal((byte)'I', patched[4]);
        Assert.Equal((byte)'M', patched[5]);

        // Verify timestamp preserved.
        for (int i = 0; i < 6; i++) {
            Assert.Equal(existingLba0[218 + i], patched[218 + i]);
        }

        // Verify MBR disk signature + partition table preserved.
        for (int i = 0; i < 70; i++) {
            Assert.Equal(existingLba0[440 + i], patched[440 + i]);
        }

        // Verify 64-bit little-endian stage2 offset at 0x1A4.
        ulong decoded = BitConverter.ToUInt64(patched, LimineBiosBootPatcher.Stage2OffsetField);
        Assert.Equal(stage2Offset, decoded);

        // Verify boot signature 0x55AA.
        Assert.Equal(0x55, patched[510]);
        Assert.Equal(0xAA, patched[511]);
    }
}

#nullable enable
using System;
using System.Text;

namespace yggdrasilKernel.OS.Accounts;

public static class ManagedCrypto {
    public static string ToHex(ReadOnlySpan<byte> data) {
        if (data.Length == 0) {
            return string.Empty;
        }

        const string hexAlphabet = "0123456789abcdef";
        char[] chars = new char[data.Length * 2];
        for (int index = 0; index < data.Length; index++) {
            byte b = data[index];
            chars[index * 2] = hexAlphabet[b >> 4];
            chars[(index * 2) + 1] = hexAlphabet[b & 0x0F];
        }
        return new string(chars);
    }

    public static bool TryFromHex(string? hex, out byte[] bytes) {
        if (hex is null) {
            bytes = Array.Empty<byte>();
            return false;
        }

        if (hex.Length == 0) {
            bytes = Array.Empty<byte>();
            return true;
        }

        if ((hex.Length & 1) != 0) {
            bytes = Array.Empty<byte>();
            return false;
        }

        byte[] result = new byte[hex.Length / 2];
        for (int index = 0; index < result.Length; index++) {
            int high = ParseHexNibble(hex[index * 2]);
            int low = ParseHexNibble(hex[(index * 2) + 1]);
            if (high < 0 || low < 0) {
                bytes = Array.Empty<byte>();
                return false;
            }
            result[index] = (byte)((high << 4) | low);
        }

        bytes = result;
        return true;
    }

    public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right) {
        int diff = left.Length ^ right.Length;
        int minLength = Math.Min(left.Length, right.Length);
        for (int index = 0; index < minLength; index++) {
            diff |= left[index] ^ right[index];
        }
        return diff == 0;
    }

    private static int ParseHexNibble(char ch) {
        if (ch >= '0' && ch <= '9') {
            return ch - '0';
        }
        if (ch >= 'a' && ch <= 'f') {
            return ch - 'a' + 10;
        }
        if (ch >= 'A' && ch <= 'F') {
            return ch - 'A' + 10;
        }
        return -1;
    }
}

public static class ManagedSha256 {
    public const int DigestSizeBytes = 32;
    public const int BlockSizeBytes = 64;

    private static readonly uint[] InitialHash = {
        0x6A09E667u, 0xBB67AE85u, 0x3C6EF372u, 0xA54FF53Au,
        0x510E527Fu, 0x9B05688Cu, 0x1F83D9ABu, 0x5BE0CD19u,
    };

    private static readonly uint[] RoundConstants = {
        0x428A2F98u, 0x71374491u, 0xB5C0FBCFu, 0xE9B5DBA5u, 0x3956C25Bu, 0x59F111F1u, 0x923F82A4u, 0xAB1C5ED5u,
        0xD807AA98u, 0x12835B01u, 0x243185BEu, 0x550C7DC3u, 0x72BE5D74u, 0x80DEB1FEu, 0x9BDC06A7u, 0xC19BF174u,
        0xE49B69C1u, 0xEFBE4786u, 0x0FC19DC6u, 0x240CA1CCu, 0x2DE92C6Fu, 0x4A7484AAu, 0x5CB0A9DCu, 0x76F988DAu,
        0x983E5152u, 0xA831C66Du, 0xB00327C8u, 0xBF597FC7u, 0xC6E00BF3u, 0xD5A79147u, 0x06CA6351u, 0x14292967u,
        0x27B70A85u, 0x2E1B2138u, 0x4D2C6DFCu, 0x53380D13u, 0x650A7354u, 0x766A0ABBu, 0x81C2C92Eu, 0x92722C85u,
        0xA2BFE8A1u, 0xA81A664Bu, 0xC24B8B70u, 0xC76C51A3u, 0xD192E819u, 0xD6990624u, 0xF40E3585u, 0x106AA070u,
        0x19A4C116u, 0x1E376C08u, 0x2748774Cu, 0x34B0BCB5u, 0x391C0CB3u, 0x4ED8AA4Au, 0x5B9CCA4Fu, 0x682E6FF3u,
        0x748F82EEu, 0x78A5636Fu, 0x84C87814u, 0x8CC70208u, 0x90BEFFFAu, 0xA4506CEBu, 0xBEF9A3F7u, 0xC67178F2u,
    };

    public static byte[] ComputeHash(byte[] data) {
        if (data is null) {
            throw new ArgumentNullException(nameof(data));
        }
        return ComputeHash((ReadOnlySpan<byte>)data);
    }

    public static byte[] ComputeHash(ReadOnlySpan<byte> data) {
        ulong totalBits = (ulong)data.Length * 8UL;
        int paddedLength = ((data.Length + 9 + 63) / 64) * 64;
        byte[] padded = new byte[paddedLength];
        data.CopyTo(padded);
        padded[data.Length] = 0x80;

        for (int index = 0; index < 8; index++) {
            padded[paddedLength - 1 - index] = (byte)(totalBits >> (index * 8));
        }

        uint[] state = new uint[8];
        Array.Copy(InitialHash, state, 8);
        uint[] schedule = new uint[64];

        for (int offset = 0; offset < paddedLength; offset += 64) {
            for (int wordIndex = 0; wordIndex < 16; wordIndex++) {
                int byteIndex = offset + (wordIndex * 4);
                schedule[wordIndex] = ((uint)padded[byteIndex] << 24)
                    | ((uint)padded[byteIndex + 1] << 16)
                    | ((uint)padded[byteIndex + 2] << 8)
                    | padded[byteIndex + 3];
            }

            for (int wordIndex = 16; wordIndex < 64; wordIndex++) {
                uint s0 = RotateRight(schedule[wordIndex - 15], 7)
                    ^ RotateRight(schedule[wordIndex - 15], 18)
                    ^ (schedule[wordIndex - 15] >> 3);
                uint s1 = RotateRight(schedule[wordIndex - 2], 17)
                    ^ RotateRight(schedule[wordIndex - 2], 19)
                    ^ (schedule[wordIndex - 2] >> 10);
                schedule[wordIndex] = schedule[wordIndex - 16] + s0 + schedule[wordIndex - 7] + s1;
            }

            uint a = state[0];
            uint b = state[1];
            uint c = state[2];
            uint d = state[3];
            uint e = state[4];
            uint f = state[5];
            uint g = state[6];
            uint h = state[7];

            for (int round = 0; round < 64; round++) {
                uint s1 = RotateRight(e, 6) ^ RotateRight(e, 11) ^ RotateRight(e, 25);
                uint ch = (e & f) ^ ((~e) & g);
                uint temp1 = h + s1 + ch + RoundConstants[round] + schedule[round];
                uint s0 = RotateRight(a, 2) ^ RotateRight(a, 13) ^ RotateRight(a, 22);
                uint maj = (a & b) ^ (a & c) ^ (b & c);
                uint temp2 = s0 + maj;

                h = g;
                g = f;
                f = e;
                e = d + temp1;
                d = c;
                c = b;
                b = a;
                a = temp1 + temp2;
            }

            state[0] += a;
            state[1] += b;
            state[2] += c;
            state[3] += d;
            state[4] += e;
            state[5] += f;
            state[6] += g;
            state[7] += h;
        }

        byte[] digest = new byte[DigestSizeBytes];
        for (int index = 0; index < 8; index++) {
            uint word = state[index];
            digest[index * 4] = (byte)(word >> 24);
            digest[(index * 4) + 1] = (byte)(word >> 16);
            digest[(index * 4) + 2] = (byte)(word >> 8);
            digest[(index * 4) + 3] = (byte)word;
        }
        return digest;
    }

    private static uint RotateRight(uint value, int bits) {
        return (value >> bits) | (value << (32 - bits));
    }
}

public static class ManagedHmacSha256 {
    public static byte[] ComputeHash(ReadOnlySpan<byte> key, ReadOnlySpan<byte> message) {
        byte[] normalizedKey = new byte[ManagedSha256.BlockSizeBytes];
        if (key.Length > ManagedSha256.BlockSizeBytes) {
            byte[] hashedKey = ManagedSha256.ComputeHash(key);
            Array.Copy(hashedKey, normalizedKey, hashedKey.Length);
        } else {
            key.CopyTo(normalizedKey);
        }

        byte[] innerInput = new byte[ManagedSha256.BlockSizeBytes + message.Length];
        byte[] outerInput = new byte[ManagedSha256.BlockSizeBytes + ManagedSha256.DigestSizeBytes];

        for (int index = 0; index < ManagedSha256.BlockSizeBytes; index++) {
            innerInput[index] = (byte)(normalizedKey[index] ^ 0x36);
            outerInput[index] = (byte)(normalizedKey[index] ^ 0x5C);
        }

        message.CopyTo(innerInput.AsSpan(ManagedSha256.BlockSizeBytes));
        byte[] innerHash = ManagedSha256.ComputeHash(innerInput);
        Array.Copy(innerHash, 0, outerInput, ManagedSha256.BlockSizeBytes, ManagedSha256.DigestSizeBytes);

        return ManagedSha256.ComputeHash(outerInput);
    }
}

public static class ManagedPbkdf2 {
    public const int DefaultIterations = 10000;
    public const int SaltSizeBytes = 16;
    public const int DerivedKeySizeBytes = 32;

    public static byte[] DeriveKey(
        string password,
        ReadOnlySpan<byte> salt,
        int iterations = DefaultIterations,
        int outputBytes = DerivedKeySizeBytes
    ) {
        if (password is null) {
            throw new ArgumentNullException(nameof(password));
        }
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        return DeriveKey(passwordBytes, salt, iterations, outputBytes);
    }

    public static byte[] DeriveKey(
        ReadOnlySpan<byte> passwordBytes,
        ReadOnlySpan<byte> salt,
        int iterations = DefaultIterations,
        int outputBytes = DerivedKeySizeBytes
    ) {
        if (iterations <= 0) {
            throw new ArgumentOutOfRangeException(nameof(iterations), "Iterations must be positive.");
        }
        if (outputBytes <= 0) {
            throw new ArgumentOutOfRangeException(nameof(outputBytes), "Output byte count must be positive.");
        }

        int blockCount = (outputBytes + ManagedSha256.DigestSizeBytes - 1) / ManagedSha256.DigestSizeBytes;
        byte[] derived = new byte[outputBytes];
        byte[] saltWithBlock = new byte[salt.Length + 4];
        salt.CopyTo(saltWithBlock);

        byte[] blockAccum = new byte[ManagedSha256.DigestSizeBytes];
        int outputOffset = 0;

        for (int blockIndex = 1; blockIndex <= blockCount; blockIndex++) {
            saltWithBlock[salt.Length] = (byte)(blockIndex >> 24);
            saltWithBlock[salt.Length + 1] = (byte)(blockIndex >> 16);
            saltWithBlock[salt.Length + 2] = (byte)(blockIndex >> 8);
            saltWithBlock[salt.Length + 3] = (byte)blockIndex;

            byte[] u = ManagedHmacSha256.ComputeHash(passwordBytes, saltWithBlock);
            Array.Copy(u, blockAccum, ManagedSha256.DigestSizeBytes);

            for (int iter = 2; iter <= iterations; iter++) {
                u = ManagedHmacSha256.ComputeHash(passwordBytes, u);
                for (int byteIndex = 0; byteIndex < ManagedSha256.DigestSizeBytes; byteIndex++) {
                    blockAccum[byteIndex] ^= u[byteIndex];
                }
            }

            int copyLen = Math.Min(ManagedSha256.DigestSizeBytes, outputBytes - outputOffset);
            Array.Copy(blockAccum, 0, derived, outputOffset, copyLen);
            outputOffset += copyLen;
        }

        return derived;
    }
}

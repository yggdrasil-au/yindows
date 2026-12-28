#nullable enable
using System;
using yggdrasilKernel.OS.Accounts;

namespace yggdrasilKernel.OS.Security;

/// <summary>
/// Pure managed HKDF-SHA256 (RFC 5869) using ManagedHmacSha256.
/// </summary>
public static class HkdfSha256 {
    public const int HashLength = ManagedSha256.DigestSizeBytes;

    public static byte[] Extract(ReadOnlySpan<byte> salt, ReadOnlySpan<byte> inputKeyMaterial) {
        byte[] effectiveSalt = salt.Length == 0 ? new byte[HashLength] : salt.ToArray();
        try {
            return ManagedHmacSha256.ComputeHash(effectiveSalt, inputKeyMaterial);
        } finally {
            Array.Clear(effectiveSalt, 0, effectiveSalt.Length);
        }
    }

    public static byte[] Expand(ReadOnlySpan<byte> prk, ReadOnlySpan<byte> info, int outputLength) {
        if (outputLength < 0 || outputLength > 255 * HashLength) {
            throw new ArgumentOutOfRangeException(nameof(outputLength));
        }
        if (outputLength == 0) {
            return Array.Empty<byte>();
        }

        byte[] okm = new byte[outputLength];
        byte[] previousT = Array.Empty<byte>();
        byte counter = 1;
        int offset = 0;

        try {
            while (offset < outputLength) {
                byte[] input = new byte[previousT.Length + info.Length + 1];
                if (previousT.Length > 0) {
                    Array.Copy(previousT, 0, input, 0, previousT.Length);
                }
                if (info.Length > 0) {
                    info.CopyTo(input.AsSpan(previousT.Length));
                }
                input[input.Length - 1] = counter;

                byte[] currentT = ManagedHmacSha256.ComputeHash(prk, input);
                Array.Clear(input, 0, input.Length);
                if (previousT.Length > 0) {
                    Array.Clear(previousT, 0, previousT.Length);
                }

                int take = Math.Min(currentT.Length, outputLength - offset);
                Array.Copy(currentT, 0, okm, offset, take);
                offset += take;
                previousT = currentT;
                counter++;
            }
            return okm;
        } finally {
            if (previousT.Length > 0) {
                Array.Clear(previousT, 0, previousT.Length);
            }
        }
    }
}

/// <summary>
/// Pure managed RFC 8439 ChaCha20-Poly1305 AEAD. Zero P/Invoke or BigInteger dependencies.
/// </summary>
public static class ChaCha20Poly1305 {
    public const int KeySize = 32;
    public const int NonceSize = 12;
    public const int TagSize = 16;

    public static void Encrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> aad,
        Span<byte> ciphertext,
        Span<byte> tag
    ) {
        ValidateParameters(key, nonce, plaintext.Length, ciphertext.Length, tag.Length);

        byte[] polyKey = new byte[32];
        byte[] block0 = new byte[64];
        try {
            ChaCha20Block(key, 0u, nonce, block0);
            Array.Copy(block0, 0, polyKey, 0, 32);

            ChaCha20Xor(key, 1u, nonce, plaintext, ciphertext);
            ComputeAeadTag(polyKey, aad, ciphertext, tag);
        } finally {
            Array.Clear(polyKey, 0, polyKey.Length);
            Array.Clear(block0, 0, block0.Length);
        }
    }

    public static bool TryDecrypt(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> ciphertext,
        ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> tag,
        Span<byte> plaintext
    ) {
        ValidateParameters(key, nonce, ciphertext.Length, plaintext.Length, tag.Length);

        byte[] polyKey = new byte[32];
        byte[] block0 = new byte[64];
        byte[] expectedTag = new byte[TagSize];
        try {
            ChaCha20Block(key, 0u, nonce, block0);
            Array.Copy(block0, 0, polyKey, 0, 32);

            ComputeAeadTag(polyKey, aad, ciphertext, expectedTag);
            if (!ManagedCrypto.FixedTimeEquals(expectedTag, tag)) {
                plaintext.Clear();
                return false;
            }

            ChaCha20Xor(key, 1u, nonce, ciphertext, plaintext);
            return true;
        } finally {
            Array.Clear(polyKey, 0, polyKey.Length);
            Array.Clear(block0, 0, block0.Length);
            Array.Clear(expectedTag, 0, expectedTag.Length);
        }
    }

    private static void ValidateParameters(
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> nonce,
        int inputLen,
        int outputLen,
        int tagLen
    ) {
        if (key.Length != KeySize) {
            throw new ArgumentException($"Key must be {KeySize} bytes.", nameof(key));
        }
        if (nonce.Length != NonceSize) {
            throw new ArgumentException($"Nonce must be {NonceSize} bytes.", nameof(nonce));
        }
        if (outputLen != inputLen) {
            throw new ArgumentException("Output buffer length must match input length.");
        }
        if (tagLen != TagSize) {
            throw new ArgumentException($"Tag must be {TagSize} bytes.");
        }
    }

    private static void ChaCha20Xor(
        ReadOnlySpan<byte> key,
        uint initialCounter,
        ReadOnlySpan<byte> nonce,
        ReadOnlySpan<byte> input,
        Span<byte> output
    ) {
        byte[] block = new byte[64];
        uint counter = initialCounter;
        int offset = 0;
        try {
            while (offset < input.Length) {
                ChaCha20Block(key, counter, nonce, block);
                int count = Math.Min(64, input.Length - offset);
                for (int i = 0; i < count; i++) {
                    output[offset + i] = (byte)(input[offset + i] ^ block[i]);
                }
                offset += count;
                counter++;
            }
        } finally {
            Array.Clear(block, 0, block.Length);
        }
    }

    private static void ChaCha20Block(
        ReadOnlySpan<byte> key,
        uint counter,
        ReadOnlySpan<byte> nonce,
        Span<byte> output
    ) {
        uint[] state = new uint[16];
        uint[] working = new uint[16];

        state[0] = 0x61707865u;
        state[1] = 0x3320646Eu;
        state[2] = 0x79622D32u;
        state[3] = 0x6B206574u;
        for (int i = 0; i < 8; i++) {
            state[4 + i] = ReadU32Le(key, i * 4);
        }
        state[12] = counter;
        state[13] = ReadU32Le(nonce, 0);
        state[14] = ReadU32Le(nonce, 4);
        state[15] = ReadU32Le(nonce, 8);

        Array.Copy(state, working, 16);

        for (int i = 0; i < 10; i++) {
            QuarterRound(working, 0, 4, 8, 12);
            QuarterRound(working, 1, 5, 9, 13);
            QuarterRound(working, 2, 6, 10, 14);
            QuarterRound(working, 3, 7, 11, 15);
            QuarterRound(working, 0, 5, 10, 15);
            QuarterRound(working, 1, 6, 11, 12);
            QuarterRound(working, 2, 7, 8, 13);
            QuarterRound(working, 3, 4, 9, 14);
        }

        for (int i = 0; i < 16; i++) {
            WriteU32Le(output, i * 4, working[i] + state[i]);
        }
    }

    private static void QuarterRound(uint[] x, int a, int b, int c, int d) {
        x[a] += x[b]; x[d] = RotL(x[d] ^ x[a], 16);
        x[c] += x[d]; x[b] = RotL(x[b] ^ x[c], 12);
        x[a] += x[b]; x[d] = RotL(x[d] ^ x[a], 8);
        x[c] += x[d]; x[b] = RotL(x[b] ^ x[c], 7);
    }

    private static void ComputeAeadTag(
        ReadOnlySpan<byte> polyKey,
        ReadOnlySpan<byte> aad,
        ReadOnlySpan<byte> ciphertext,
        Span<byte> tag
    ) {
        int aadPad = (16 - (aad.Length & 15)) & 15;
        int ctPad = (16 - (ciphertext.Length & 15)) & 15;
        byte[] macInput = new byte[aad.Length + aadPad + ciphertext.Length + ctPad + 16];

        int pos = 0;
        if (aad.Length > 0) {
            aad.CopyTo(macInput.AsSpan(pos));
            pos += aad.Length + aadPad;
        }
        if (ciphertext.Length > 0) {
            ciphertext.CopyTo(macInput.AsSpan(pos));
            pos += ciphertext.Length + ctPad;
        }
        WriteU64Le(macInput, pos, (ulong)aad.Length);
        WriteU64Le(macInput, pos + 8, (ulong)ciphertext.Length);

        Poly1305Mac(polyKey, macInput, tag);
    }

    // 26-bit limb Poly1305 (poly1305-donna formulation).
    private static void Poly1305Mac(ReadOnlySpan<byte> key, ReadOnlySpan<byte> message, Span<byte> tag) {
        uint r0 = ReadU32Le(key, 0) & 0x3FFFFFFu;
        uint r1 = (ReadU32Le(key, 3) >> 2) & 0x3FFFF03u;
        uint r2 = (ReadU32Le(key, 6) >> 4) & 0x3FFC0FFu;
        uint r3 = (ReadU32Le(key, 9) >> 6) & 0x3F03FFFu;
        uint r4 = (ReadU32Le(key, 12) >> 8) & 0x00FFFFFu;

        uint s1 = r1 * 5u;
        uint s2 = r2 * 5u;
        uint s3 = r3 * 5u;
        uint s4 = r4 * 5u;

        uint h0 = 0, h1 = 0, h2 = 0, h3 = 0, h4 = 0;
        byte[] block = new byte[17];

        int offset = 0;
        while (offset < message.Length) {
            int take = Math.Min(16, message.Length - offset);
            Array.Clear(block, 0, block.Length);
            message.Slice(offset, take).CopyTo(block.AsSpan(0, take));
            block[take] = 1;
            offset += take;

            h0 += ReadU32Le(block, 0) & 0x3FFFFFFu;
            h1 += (ReadU32Le(block, 3) >> 2) & 0x3FFFFFFu;
            h2 += (ReadU32Le(block, 6) >> 4) & 0x3FFFFFFu;
            h3 += (ReadU32Le(block, 9) >> 6) & 0x3FFFFFFu;
            h4 += (ReadU32Le(block, 12) >> 8) | ((uint)block[16] << 24);

            ulong d0 = (ulong)h0 * r0 + (ulong)h1 * s4 + (ulong)h2 * s3 + (ulong)h3 * s2 + (ulong)h4 * s1;
            ulong d1 = (ulong)h0 * r1 + (ulong)h1 * r0 + (ulong)h2 * s4 + (ulong)h3 * s3 + (ulong)h4 * s2;
            ulong d2 = (ulong)h0 * r2 + (ulong)h1 * r1 + (ulong)h2 * r0 + (ulong)h3 * s4 + (ulong)h4 * s3;
            ulong d3 = (ulong)h0 * r3 + (ulong)h1 * r2 + (ulong)h2 * r1 + (ulong)h3 * r0 + (ulong)h4 * s4;
            ulong d4 = (ulong)h0 * r4 + (ulong)h1 * r3 + (ulong)h2 * r2 + (ulong)h3 * r1 + (ulong)h4 * r0;

            ulong c;
            c = d0 >> 26; h0 = (uint)d0 & 0x3FFFFFFu; d1 += c;
            c = d1 >> 26; h1 = (uint)d1 & 0x3FFFFFFu; d2 += c;
            c = d2 >> 26; h2 = (uint)d2 & 0x3FFFFFFu; d3 += c;
            c = d3 >> 26; h3 = (uint)d3 & 0x3FFFFFFu; d4 += c;
            c = d4 >> 26; h4 = (uint)d4 & 0x3FFFFFFu; h0 += (uint)(c * 5UL);
            uint carry = h0 >> 26; h0 &= 0x3FFFFFFu; h1 += carry;
        }

        // Fully reduce mod (2^130 - 5).
        uint cc = h1 >> 26; h1 &= 0x3FFFFFFu;
        h2 += cc; cc = h2 >> 26; h2 &= 0x3FFFFFFu;
        h3 += cc; cc = h3 >> 26; h3 &= 0x3FFFFFFu;
        h4 += cc; cc = h4 >> 26; h4 &= 0x3FFFFFFu;
        h0 += cc * 5u; cc = h0 >> 26; h0 &= 0x3FFFFFFu;
        h1 += cc;

        uint g0 = h0 + 5u; cc = g0 >> 26; g0 &= 0x3FFFFFFu;
        uint g1 = h1 + cc; cc = g1 >> 26; g1 &= 0x3FFFFFFu;
        uint g2 = h2 + cc; cc = g2 >> 26; g2 &= 0x3FFFFFFu;
        uint g3 = h3 + cc; cc = g3 >> 26; g3 &= 0x3FFFFFFu;
        uint g4 = h4 + cc - (1u << 26);

        uint mask = (g4 >> 31) - 1u;
        g0 &= mask; g1 &= mask; g2 &= mask; g3 &= mask; g4 &= mask;
        uint invMask = ~mask;
        h0 = (h0 & invMask) | g0;
        h1 = (h1 & invMask) | g1;
        h2 = (h2 & invMask) | g2;
        h3 = (h3 & invMask) | g3;
        h4 = (h4 & invMask) | g4;

        h0 = (h0 | (h1 << 26)) & 0xFFFFFFFFu;
        h1 = ((h1 >> 6) | (h2 << 20)) & 0xFFFFFFFFu;
        h2 = ((h2 >> 12) | (h3 << 14)) & 0xFFFFFFFFu;
        h3 = ((h3 >> 18) | (h4 << 8)) & 0xFFFFFFFFu;

        ulong f;
        f = (ulong)h0 + ReadU32Le(key, 16); h0 = (uint)f;
        f = (ulong)h1 + ReadU32Le(key, 20) + (f >> 32); h1 = (uint)f;
        f = (ulong)h2 + ReadU32Le(key, 24) + (f >> 32); h2 = (uint)f;
        f = (ulong)h3 + ReadU32Le(key, 28) + (f >> 32); h3 = (uint)f;

        WriteU32Le(tag, 0, h0);
        WriteU32Le(tag, 4, h1);
        WriteU32Le(tag, 8, h2);
        WriteU32Le(tag, 12, h3);
    }

    private static uint RotL(uint v, int n) => (v << n) | (v >> (32 - n));

    private static uint ReadU32Le(ReadOnlySpan<byte> d, int off) {
        return d[off]
            | ((uint)d[off + 1] << 8)
            | ((uint)d[off + 2] << 16)
            | ((uint)d[off + 3] << 24);
    }

    private static void WriteU32Le(Span<byte> d, int off, uint v) {
        d[off] = (byte)(v & 0xFFu);
        d[off + 1] = (byte)((v >> 8) & 0xFFu);
        d[off + 2] = (byte)((v >> 16) & 0xFFu);
        d[off + 3] = (byte)((v >> 24) & 0xFFu);
    }

    private static void WriteU64Le(Span<byte> d, int off, ulong v) {
        for (int i = 0; i < 8; i++) {
            d[off + i] = (byte)(v >> (i * 8));
        }
    }
}

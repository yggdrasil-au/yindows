#nullable enable
using System;
using yggdrasilKernel.Contracts.Kernel;

namespace yggdrasilKernel.Kernel.HAL;

/// <summary>
/// Managed SHA-256 CTR-DRBG entropy provider.
/// Reports IsHardwareBacked = false until HAL RDRAND/RDSEED/virtio-rng is wired.
/// </summary>
public sealed class HardwareEntropyProvider : IEntropyProvider {
    private readonly IClock _clock;
    private readonly object _sync = new();
    private readonly byte[] _state = new byte[32];
    private ulong _counter;

    public HardwareEntropyProvider(IClock clock) {
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        long seedTicks = _clock.GetUtcNow().Ticks;
        MixLong(seedTicks);
        MixLong(Environment.TickCount64);
    }

    public bool IsHardwareBacked => false;

    public void StirEntropy(ulong sample) {
        lock (_sync) {
            MixLong(unchecked((long)sample));
            MixLong(_clock.GetUtcNow().Ticks);
        }
    }

    public void FillBytes(Span<byte> destination) {
        if (destination.Length == 0) {
            return;
        }

        lock (_sync) {
            int offset = 0;
            byte[] blockInput = new byte[48];
            while (offset < destination.Length) {
                _counter++;
                Array.Copy(_state, 0, blockInput, 0, 32);
                WriteU64Le(blockInput, 32, _counter);
                WriteU64Le(blockInput, 40, unchecked((ulong)_clock.GetUtcNow().Ticks));

                byte[] block = ComputeSha256(blockInput);
                int copy = Math.Min(block.Length, destination.Length - offset);
                block.AsSpan(0, copy).CopyTo(destination.Slice(offset, copy));
                offset += copy;

                // Ratchet internal state forward (backtracking resistance).
                for (int i = 0; i < 32; i++) {
                    _state[i] ^= block[i];
                }
                Array.Clear(block, 0, block.Length);
            }
            Array.Clear(blockInput, 0, blockInput.Length);
        }
    }

    private void MixLong(long value) {
        _counter++;
        byte[] input = new byte[48];
        Array.Copy(_state, 0, input, 0, 32);
        WriteU64Le(input, 32, unchecked((ulong)value));
        WriteU64Le(input, 40, _counter);
        byte[] hash = ComputeSha256(input);
        Array.Copy(hash, 0, _state, 0, 32);
        Array.Clear(hash, 0, hash.Length);
        Array.Clear(input, 0, input.Length);
    }

    private static void WriteU64Le(byte[] dst, int offset, ulong v) {
        for (int i = 0; i < 8; i++) {
            dst[offset + i] = (byte)(v >> (i * 8));
        }
    }

    // Minimal self-contained SHA-256 so Layer 1 Kernel does not depend on Layer 2 OS.
    private static readonly uint[] Sha256K = {
        0x428A2F98u, 0x71374491u, 0xB5C0FBCFu, 0xE9B5DBA5u, 0x3956C25Bu, 0x59F111F1u, 0x923F82A4u, 0xAB1C5ED5u,
        0xD807AA98u, 0x12835B01u, 0x243185BEu, 0x550C7DC3u, 0x72BE5D74u, 0x80DEB1FEu, 0x9BDC06A7u, 0xC19BF174u,
        0xE49B69C1u, 0xEFBE4786u, 0x0FC19DC6u, 0x240CA1CCu, 0x2DE92C6Fu, 0x4A7484AAu, 0x5CB0A9DCu, 0x76F988DAu,
        0x983E5152u, 0xA831C66Du, 0xB00327C8u, 0xBF597FC7u, 0xC6E00BF3u, 0xD5A79147u, 0x06CA6351u, 0x14292967u,
        0x27B70A85u, 0x2E1B2138u, 0x4D2C6DFCu, 0x53380D13u, 0x650A7354u, 0x766A0ABBu, 0x81C2C92Eu, 0x92722C85u,
        0xA2BFE8A1u, 0xA81A664Bu, 0xC24B8B70u, 0xC76C51A3u, 0xD192E819u, 0xD6990624u, 0xF40E3585u, 0x106AA070u,
        0x19A4C116u, 0x1E376C08u, 0x2748774Cu, 0x34B0BCB5u, 0x391C0CB3u, 0x4ED8AA4Au, 0x5B9CCA4Fu, 0x682E6FF3u,
        0x748F82EEu, 0x78A5636Fu, 0x84C87814u, 0x8CC70208u, 0x90BEFFFAu, 0xA4506CEBu, 0xBEF9A3F7u, 0xC67178F2u,
    };

    private static byte[] ComputeSha256(byte[] data) {
        ulong totalBits = (ulong)data.Length * 8UL;
        int paddedLen = ((data.Length + 9 + 63) / 64) * 64;
        byte[] padded = new byte[paddedLen];
        Array.Copy(data, padded, data.Length);
        padded[data.Length] = 0x80;
        for (int i = 0; i < 8; i++) {
            padded[paddedLen - 1 - i] = (byte)(totalBits >> (i * 8));
        }

        uint h0 = 0x6A09E667u, h1 = 0xBB67AE85u, h2 = 0x3C6EF372u, h3 = 0xA54FF53Au;
        uint h4 = 0x510E527Fu, h5 = 0x9B05688Cu, h6 = 0x1F83D9ABu, h7 = 0x5BE0CD19u;
        uint[] w = new uint[64];

        for (int off = 0; off < paddedLen; off += 64) {
            for (int i = 0; i < 16; i++) {
                int bi = off + i * 4;
                w[i] = ((uint)padded[bi] << 24) | ((uint)padded[bi + 1] << 16) | ((uint)padded[bi + 2] << 8) | padded[bi + 3];
            }
            for (int i = 16; i < 64; i++) {
                uint s0 = RotR(w[i - 15], 7) ^ RotR(w[i - 15], 18) ^ (w[i - 15] >> 3);
                uint s1 = RotR(w[i - 2], 17) ^ RotR(w[i - 2], 19) ^ (w[i - 2] >> 10);
                w[i] = w[i - 16] + s0 + w[i - 7] + s1;
            }
            uint a = h0, b = h1, c = h2, d = h3, e = h4, f = h5, g = h6, h = h7;
            for (int i = 0; i < 64; i++) {
                uint s1 = RotR(e, 6) ^ RotR(e, 11) ^ RotR(e, 25);
                uint ch = (e & f) ^ ((~e) & g);
                uint t1 = h + s1 + ch + Sha256K[i] + w[i];
                uint s0 = RotR(a, 2) ^ RotR(a, 13) ^ RotR(a, 22);
                uint maj = (a & b) ^ (a & c) ^ (b & c);
                uint t2 = s0 + maj;
                h = g; g = f; f = e; e = d + t1;
                d = c; c = b; b = a; a = t1 + t2;
            }
            h0 += a; h1 += b; h2 += c; h3 += d;
            h4 += e; h5 += f; h6 += g; h7 += h;
        }

        byte[] digest = new byte[32];
        uint[] hs = { h0, h1, h2, h3, h4, h5, h6, h7 };
        for (int i = 0; i < 8; i++) {
            digest[i * 4] = (byte)(hs[i] >> 24);
            digest[i * 4 + 1] = (byte)(hs[i] >> 16);
            digest[i * 4 + 2] = (byte)(hs[i] >> 8);
            digest[i * 4 + 3] = (byte)hs[i];
        }
        return digest;
    }

    private static uint RotR(uint v, int n) => (v >> n) | (v << (32 - n));
}

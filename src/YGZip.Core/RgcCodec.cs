using System;
using System.IO;

namespace YGZip.Core
{
    /// <summary>
    /// Recursive Group Coding (RGC / RCGS) 纯 C# 实现。
    /// 逐行移植自 Mykola Ponomarenko 的 MIT 许可 C 实现（v0.1.2, 2009-2026）。
    /// 参考：N. Ponomarenko, V. Lukin, K. Egiazarian, J. Astola,
    ///       "Fast recursive coding based on grouping of symbols",
    ///       Telecommunications and Radio Engineering, Vol. 68, No. 20, 2009, pp. 1857-1863.
    /// 上游仓库：https://github.com/mykola-ponomarenko-ua/rgc
    ///
    /// 这是熵编码器：适合作为流水线的最后一级（LZ/BWT/DC 之后），
    /// 对大字母表和统计同质的输入效果最好；对小文件和纯随机 8-bit 数据不一定比 Deflate 小。
    /// </summary>
    public static class RgcCodec
    {
        private const int SymbolCount = 256;
        private const int MaxGroupCount = 16;
        private const int RecursionStopSize = 200;
        private const double GroupThreshold = 1.02;

        /// <summary>
        /// 单文件输入上限。RGC 压缩过程中峰值内存约等于输入的 9 倍
        /// （suffix 位流按 1 字节/位、前缀流按 1 字节/符号），
        /// 超了会直接撞 Array.MaxLength 或 OOM，不如提前给一句人话。
        /// </summary>
        public const int MaxInputBytes = 200 * 1024 * 1024;

        /// <summary>
        /// 解压时允许声明的最大原始长度。这个值来自压缩包头的 4 字节，
        /// 是攻击者可控的输入 —— 不校验就能让一个几 KB 的畸形 .rgc 骗程序去申请几十 GB。
        /// </summary>
        public const int MaxOutputBytes = 900 * 1024 * 1024;

        /// <summary>压缩。输入空数组返回仅含 4 字节原始长度头的结果。</summary>
        public static byte[] Compress(ReadOnlySpan<byte> source)
        {
            int currentSize = source.Length;
            if (currentSize > MaxInputBytes)
                throw new ArgumentException(
                    $"RGC 单文件上限 {MaxInputBytes / 1024 / 1024} MB（当前 {currentSize / 1024 / 1024} MB）。" +
                    "大文件请用 zip / tar / mbit 等带分块流式的格式。");
            long capacity = (long)currentSize * 9 + 5000;
            var compressed = new byte[capacity];
            var suffixBits = new byte[Math.Max(1L, (long)currentSize * 9)];
            var prefixes = new byte[Math.Max(1, currentSize + 1)];
            var working = new byte[Math.Max(1, currentSize)];

            if (currentSize > 0) source.CopyTo(working);

            WriteUInt32LE(compressed, 0, (uint)currentSize);
            int compressedSize = 4;

            while (currentSize >= RecursionStopSize)
            {
                var frequencies = new int[SymbolCount];
                var groupIndices = new int[SymbolCount];
                var suffixLengths = new int[SymbolCount];
                var sorted = new byte[SymbolCount];
                var groupSizes = new byte[MaxGroupCount];
                var groupSymbols = new byte[MaxGroupCount][];
                for (int g = 0; g < MaxGroupCount; g++) groupSymbols[g] = new byte[SymbolCount];
                var symbolSuffixBits = new byte[SymbolCount][];
                for (int s = 0; s < SymbolCount; s++) symbolSuffixBits[s] = new byte[8];

                for (int i = 0; i < SymbolCount; i++) sorted[i] = (byte)i;
                for (int i = 0; i < currentSize; i++) frequencies[working[i]]++;
                SortByFrequency(frequencies, sorted, 0, SymbolCount - 1);

                int distinctCount = 0;
                for (int i = 0; i < SymbolCount; i++) if (frequencies[i] > 0) distinctCount++;

                int groupCount = 0;
                while (distinctCount > 0)
                {
                    int groupSize = SymbolCount;
                    while (groupSize > distinctCount) groupSize /= 2;

                    double ratio = GroupThreshold + 1.0;
                    while (ratio > GroupThreshold)
                    {
                        double probabilitySum = 0.0;
                        for (int i = distinctCount - 1; i >= distinctCount - groupSize; i--)
                            probabilitySum += frequencies[i];

                        double groupedBits = -probabilitySum *
                            (-Log2(probabilitySum / currentSize) + Log2(groupSize));
                        double separateBits = 0.0;
                        for (int i = distinctCount - 1; i >= distinctCount - groupSize; i--)
                            separateBits += frequencies[i] * Log2(frequencies[i] / (double)currentSize);

                        ratio = separateBits == 0.0 ? 1.0 : groupedBits / separateBits;
                        if (ratio > GroupThreshold) groupSize /= 2;
                    }

                    groupSizes[groupCount] = (byte)(groupSize - 1);
                    byte suffixWidth = Log2PowerOfTwo((uint)groupSize);
                    for (int i = 0; i < groupSize; i++)
                        groupSymbols[groupCount][i] = sorted[distinctCount - groupSize + i];

                    for (int i = distinctCount - groupSize; i < distinctCount; i++)
                    {
                        byte symbol = sorted[i];
                        int suffixValue = i - distinctCount + groupSize;
                        groupIndices[symbol] = groupCount;
                        suffixLengths[symbol] = suffixWidth;
                        for (int b = 0; b < suffixWidth; b++)
                        {
                            symbolSuffixBits[symbol][b] = (byte)(suffixValue & 1);
                            suffixValue >>= 1;
                        }
                    }

                    distinctCount -= groupSize;
                    groupCount++;
                }
                groupCount--;

                int suffixBitCount = 0;
                for (int i = 0; i < currentSize; i++)
                {
                    byte symbol = working[i];
                    prefixes[i] = (byte)groupIndices[symbol];
                    int bitLength = suffixLengths[symbol];
                    for (int b = 0; b < bitLength; b++)
                        suffixBits[suffixBitCount++] = symbolSuffixBits[symbol][b];
                }

                for (int g = 0; g <= groupCount; g++)
                {
                    int stored = groupSizes[g] + 1;
                    Buffer.BlockCopy(groupSymbols[g], 0, compressed, compressedSize, stored);
                    compressedSize += stored;
                }
                Buffer.BlockCopy(groupSizes, 0, compressed, compressedSize, groupCount + 1);
                compressedSize += groupCount + 1;
                compressed[compressedSize++] = (byte)groupCount;

                int padded = suffixBitCount;
                if ((padded % 8) != 0) padded = ((padded / 8) + 1) * 8;
                for (int i = suffixBitCount; i < padded; i++) suffixBits[i] = 0;

                int packedByteCount = padded / 8;
                for (int i = 0; i < packedByteCount; i++)
                {
                    int o = i * 8;
                    compressed[compressedSize + i] = (byte)(
                        (suffixBits[o] << 7) | (suffixBits[o + 1] << 6) |
                        (suffixBits[o + 2] << 5) | (suffixBits[o + 3] << 4) |
                        (suffixBits[o + 4] << 3) | (suffixBits[o + 5] << 2) |
                        (suffixBits[o + 6] << 1) | suffixBits[o + 7]);
                }
                compressedSize += packedByteCount;
                WriteUInt32LE(compressed, compressedSize, (uint)packedByteCount);
                compressedSize += 4;

                if ((currentSize % 2) == 1)
                {
                    currentSize++;
                    prefixes[currentSize - 1] = (byte)groupCount;
                }
                currentSize /= 2;
                int merged = 0;
                for (int i = 0; i < currentSize; i++)
                {
                    working[i] = (byte)((prefixes[merged] << 4) | prefixes[merged + 1]);
                    merged += 2;
                }
            }

            if (currentSize > 0)
                Buffer.BlockCopy(working, 0, compressed, compressedSize, currentSize);
            compressedSize += currentSize;
            WriteUInt32LE(compressed, compressedSize, (uint)currentSize);
            compressedSize += 4;

            var result = new byte[compressedSize];
            Buffer.BlockCopy(compressed, 0, result, 0, compressedSize);
            return result;
        }

        /// <summary>解压。损坏数据抛 InvalidDataException。</summary>
        public static byte[] Decompress(ReadOnlySpan<byte> compressed)
        {
            if (compressed.Length < 8) throw new InvalidDataException("RGC 数据太短。");

            uint declared = ReadUInt32LE(compressed, 0);
            // 这个长度来自包头，完全由文件内容决定。不设上限的话，一个几 KB 的畸形 .rgc
            // 声明 2 GB 就能让程序去申请十几 GB（旧代码还额外乘 9 给 suffix 位流），
            // 结果不是抛 InvalidDataException 而是 OutOfMemoryException 把进程带走。
            if (declared > MaxOutputBytes)
                throw new InvalidDataException(
                    $"RGC 声明的原始长度 {declared / 1024 / 1024} MB 超过上限 " +
                    $"{MaxOutputBytes / 1024 / 1024} MB，已拒绝（防止畸形文件撑爆内存）。");
            int originalSize = (int)declared;

            var decoded = new byte[originalSize];
            var prefixes = new byte[Math.Max(1, originalSize + 1)];
            // suffix 位流按需分配：实际大小由每一层里读到的 packedSuffixBytes 决定，
            // 永远不超过输入体积的 8 倍，不需要按 originalSize 预支 9 倍。
            byte[] suffixBits = Array.Empty<byte>();

            var iterationSizes = new int[100];
            int currentSize = originalSize;
            int iterationCount = 0;
            while (currentSize >= RecursionStopSize)
            {
                iterationSizes[iterationCount++] = currentSize;
                if ((currentSize % 2) == 1) currentSize++;
                currentSize /= 2;
                if (iterationCount >= iterationSizes.Length)
                    throw new InvalidDataException("RGC 递归层数超限。");
            }
            iterationSizes[iterationCount] = currentSize;

            currentSize = (int)ReadUInt32LE(compressed, compressed.Length - 4);
            if (currentSize < 0 || currentSize > originalSize)
                throw new InvalidDataException("RGC 末级长度非法。");
            int offset = compressed.Length - 4 - currentSize;
            if (offset < 0) throw new InvalidDataException("RGC 数据截断。");
            compressed.Slice(offset, currentSize).CopyTo(decoded);

            for (int iteration = iterationCount - 1; iteration >= 0; iteration--)
            {
                int prefixCount = 0;
                for (int i = 0; i < currentSize; i++)
                {
                    byte packed = decoded[i];
                    prefixes[prefixCount++] = (byte)(packed >> 4);
                    prefixes[prefixCount++] = (byte)(packed & 0x0f);
                }

                int targetSize = iterationSizes[iteration];
                if (prefixCount < targetSize) throw new InvalidDataException("RGC 前缀流不足。");
                currentSize = targetSize;

                int packedSuffixBytes = (int)ReadUInt32LE(compressed, offset - 4);
                if (packedSuffixBytes < 0 || offset - 4 - packedSuffixBytes < 0)
                    throw new InvalidDataException("RGC 后缀流越界。");
                if (suffixBits.Length < packedSuffixBytes * 8)
                    suffixBits = new byte[packedSuffixBytes * 8];
                compressed.Slice(offset - 4 - packedSuffixBytes, packedSuffixBytes).CopyTo(suffixBits);
                for (int i = packedSuffixBytes - 1; i >= 0; i--)
                {
                    byte b = suffixBits[i];
                    int o = i * 8;
                    suffixBits[o] = (byte)((b & 0x80) >> 7);
                    suffixBits[o + 1] = (byte)((b & 0x40) >> 6);
                    suffixBits[o + 2] = (byte)((b & 0x20) >> 5);
                    suffixBits[o + 3] = (byte)((b & 0x10) >> 4);
                    suffixBits[o + 4] = (byte)((b & 0x08) >> 3);
                    suffixBits[o + 5] = (byte)((b & 0x04) >> 2);
                    suffixBits[o + 6] = (byte)((b & 0x02) >> 1);
                    suffixBits[o + 7] = (byte)(b & 0x01);
                }

                int groupCount = compressed[offset - 4 - packedSuffixBytes - 1];
                int groupSizesAt = offset - 4 - packedSuffixBytes - 1 - groupCount - 1;
                if (groupSizesAt < 0) throw new InvalidDataException("RGC 分组表越界。");

                var groupSizes = new byte[MaxGroupCount];
                var gsCount = Math.Min(groupCount + 1, MaxGroupCount);
                compressed.Slice(groupSizesAt, gsCount).CopyTo(groupSizes);
                offset -= 4 + packedSuffixBytes + 1 + groupCount + 1;

                var groupSymbols = new byte[MaxGroupCount][];
                var groupBitLengths = new int[MaxGroupCount];
                for (int g = groupCount; g >= 0; g--)
                {
                    int stored = groupSizes[g] + 1;
                    if (offset - stored < 0) throw new InvalidDataException("RGC 符号表越界。");
                    groupSymbols[g] = new byte[stored];
                    compressed.Slice(offset - stored, stored).CopyTo(groupSymbols[g]);
                    offset -= stored;
                    groupBitLengths[g] = Log2PowerOfTwo((uint)stored);
                }

                int suffixBitIndex = 0;
                for (int i = 0; i < targetSize; i++)
                {
                    int groupId = prefixes[i];
                    if (groupId < 0 || groupId > groupCount)
                        throw new InvalidDataException("RGC 组号非法。");
                    int bitCount = groupBitLengths[groupId];
                    if (bitCount > 31) throw new InvalidDataException("RGC 后缀位宽非法。");
                    suffixBitIndex += bitCount;
                    if (suffixBitIndex > suffixBits.Length)
                        throw new InvalidDataException("RGC 后缀流不足，包已损坏。");
                    int suffixValue = 0;
                    for (int b = 1; b <= bitCount; b++)
                        suffixValue = (suffixValue << 1) + suffixBits[suffixBitIndex - b];
                    if (suffixValue >= groupSymbols[groupId].Length)
                        throw new InvalidDataException("RGC 后缀索引越界。");
                    decoded[i] = groupSymbols[groupId][suffixValue];
                }
            }

            return decoded;
        }

        private static void SortByFrequency(int[] frequencies, byte[] sorted, int left, int right)
        {
            int lo = left, hi = right;
            int pivot = frequencies[(left + right) / 2];
            while (lo <= hi)
            {
                while (frequencies[lo] > pivot) lo++;
                while (pivot > frequencies[hi]) hi--;
                if (lo <= hi)
                {
                    (frequencies[lo], frequencies[hi]) = (frequencies[hi], frequencies[lo]);
                    (sorted[lo], sorted[hi]) = (sorted[hi], sorted[lo]);
                    lo++; hi--;
                }
            }
            if (left < hi) SortByFrequency(frequencies, sorted, left, hi);
            if (lo < right) SortByFrequency(frequencies, sorted, lo, right);
        }

        private static double Log2(double v) => Math.Log(v, 2.0);

        private static byte Log2PowerOfTwo(uint value)
        {
            byte count = 0;
            while (value > 1U) { value >>= 1; count++; }
            return count;
        }

        private static void WriteUInt32LE(byte[] dest, int offset, uint value)
        {
            dest[offset] = (byte)(value & 0xff);
            dest[offset + 1] = (byte)((value >> 8) & 0xff);
            dest[offset + 2] = (byte)((value >> 16) & 0xff);
            dest[offset + 3] = (byte)((value >> 24) & 0xff);
        }

        private static uint ReadUInt32LE(ReadOnlySpan<byte> src, int offset) =>
            src[offset] | ((uint)src[offset + 1] << 8) |
            ((uint)src[offset + 2] << 16) | ((uint)src[offset + 3] << 24);
    }
}

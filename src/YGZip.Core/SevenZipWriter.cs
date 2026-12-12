using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using SharpCompress.Compressors.LZMA;

namespace YGZip.Core;

/// <summary>
/// 7z 容器写入器（可行性验证版）。
///
/// 只做一件事：把若干文件用 LZMA 压成标准 7z 包，
/// 让官方 7z.exe / 7-Zip GUI 能正常打开和解压。
///
/// 参照 py7zr 的 archiveinfo.py 写头部结构，NUMBER 变长整数按 7z 规范编码。
/// </summary>
public static class SevenZipWriter
{
    // ── 7z 头部属性 ID ──
    const byte kEnd = 0x00;
    const byte kHeader = 0x01;
    const byte kMainStreamsInfo = 0x04;
    const byte kFilesInfo = 0x05;
    const byte kPackInfo = 0x06;
    const byte kUnPackInfo = 0x07;
    const byte kSubStreamsInfo = 0x08;
    const byte kSize = 0x09;
    const byte kCRC = 0x0A;
    const byte kFolder = 0x0B;
    const byte kCodersUnpackSize = 0x0C;
    const byte kNumUnpackStream = 0x0D;
    const byte kEmptyStream = 0x0E;
    const byte kEmptyFile = 0x0F;
    const byte kName = 0x11;
    const byte kMTime = 0x14;
    const byte kWinAttributes = 0x15;

    // LZMA coder ID
    static readonly byte[] LzmaCoderId = { 0x03, 0x01, 0x01 };

    // ── 7z 变长整数（NUMBER）──
    // 规则：首字节高 1 的个数 = 后续字节数；首字节剩余低位是数值的高位部分；
    //       后续字节按 little endian 补低位。
    // 例：0x81 0x2C → 高位部分 1，后续字节 0x2C → 值 = (1 << 8) | 0x2C = 300
    static void WriteNumber(List<byte> buf, ulong value)
    {
        if (value < 0x80) { buf.Add((byte)value); return; }
        if (value > 0xFFFFFFFFFFFFFF)
        {
            buf.Add(0xFF);
            buf.AddRange(BitConverter.GetBytes(value));
            return;
        }

        // 需要多少字节装下低位部分
        int byteLength = (BitLength(value) + 7) / 8;
        var ba = new byte[byteLength];
        for (int i = 0; i < byteLength; i++) ba[i] = (byte)(value >> (8 * i));

        int highByte = ba[byteLength - 1];
        // 首字节能塞 6 位高位部分（1 个后续字节时）。
        // 若最高字节放不进 6 位，就多用一个后续字节。
        if (highByte < (2 << (8 - byteLength - 1)))
        {
            // 用 1 个首字节 + (byteLength-1) 个后续字节
            int hb = highByte;
            for (int x = 0; x < byteLength - 1; x++) hb |= 0x80 >> x;
            buf.Add((byte)hb);
            for (int x = 0; x < byteLength - 1; x++) buf.Add(ba[x]);
        }
        else
        {
            // 需要 byteLength 个后续字节：首字节全是标记位
            int mask = 0x80;
            for (int x = 0; x < byteLength; x++) mask |= 0x80 >> x;
            buf.Add((byte)mask);
            buf.AddRange(ba);
        }
    }

    static int BitLength(ulong v)
    {
        int n = 0;
        while (v != 0) { n++; v >>= 1; }
        return n;
    }

    static void WriteBoolVector(List<byte> buf, List<bool> values)
    {
        var o = new byte[(values.Count + 7) / 8];
        for (int i = 0; i < values.Count; i++)
            if (values[i]) o[i / 8] |= (byte)(1 << (7 - i % 8));
        buf.AddRange(o);
    }

    static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc >> 1) ^ (0xEDB88320u & (uint)(-(int)(crc & 1)));
        }
        return ~crc;
    }

    /// <summary>写一个 7z 包。files 是 (归档内路径, 原始字节)。</summary>
    public static void Write(string path, List<(string Name, byte[] Data)> files)
    {
        // 所有「非空」文件串成一条 solid 流用 LZMA 压。
        // 空文件没有数据流，不能进 concat / 子流计数，只在 FilesInfo 里用位向量标记。
        int filesCount = files.Count;
        var dataFiles = files.Where(f => f.Data.Length > 0).ToList();
        int dataCount = dataFiles.Count;
        long total = dataFiles.Sum(f => (long)f.Data.Length);
        var concat = new byte[total];
        int off = 0;
        foreach (var f in dataFiles) { Buffer.BlockCopy(f.Data, 0, concat, off, f.Data.Length); off += f.Data.Length; }

        const int dictSize = 1 << 20;
        var lzmaProps = new LzmaEncoderProperties(eos: false, dictionary: dictSize, numFastBytes: 64);

        byte[] packed;
        using (var ms = new MemoryStream())
        {
            using (var enc = new LzmaStream(lzmaProps, isLzma2: false, presetDictionary: null, outputStream: ms))
                enc.Write(concat, 0, concat.Length);
            packed = ms.ToArray();
        }

        // LZMA coder 属性：1 字节 (lc/lp/pb) + 4 字节字典大小
        // pb=2, lp=0, lc=3 → (pb*5+lp)*9+lc = (2*5+0)*9+3 = 93 = 0x5D
        var coderProps = new byte[] { 0x5D, (byte)(dictSize & 0xFF), (byte)((dictSize >> 8) & 0xFF),
                                      (byte)((dictSize >> 16) & 0xFF), (byte)((dictSize >> 24) & 0xFF) };

        // ── 组装 header ──
        var hdr = new List<byte>();
        hdr.Add(kHeader);

        var body = new List<byte>();

        // kMainStreamsInfo
        body.Add(kMainStreamsInfo);

        // kPackInfo: PackPos=0, NumPackStreams=1, 然后 kSize 属性 + 大小列表，最后 kEnd
        body.Add(kPackInfo);
        WriteNumber(body, 0);          // PackPos
        WriteNumber(body, 1);          // NumPackStreams
        body.Add(kSize);               // kSize 属性
        WriteNumber(body, (ulong)packed.Length);
        body.Add(kEnd);                // kPackInfo 结束 ← 漏了这个就是 Headers Error

        // kUnPackInfo
        body.Add(kUnPackInfo);
        body.Add(kFolder);
        WriteNumber(body, 1);          // NumFolders
        body.Add(0x00);                // External = inline
        WriteNumber(body, 1);          // NumCoders
        byte coderFlag = (byte)(LzmaCoderId.Length | 0x20); // idSize | HasAttributes
        body.Add(coderFlag);
        body.AddRange(LzmaCoderId);
        WriteNumber(body, (ulong)coderProps.Length);
        body.AddRange(coderProps);
        // 简单 coder：1 in 1 out，NumBindPairs = 1-1 = 0，无 packed index
        body.Add(kCodersUnpackSize);
        // 每个 coder 的每个输出流一个尺寸（这里 LZMA 只有 1 个输出流）
        WriteNumber(body, (ulong)total);
        body.Add(kEnd);                // kUnPackInfo 结束

        // kSubStreamsInfo
        // 一个文件夹里放了多个文件（solid）时，必须写：
        //   kNumUnpackStream：每个文件夹有几个子流（这里只有 1 个文件夹）
        //   kSize：各子流的解压大小（最后一个由文件夹总解压大小倒推，所以只写前 N-1 个）
        //   kCRC：各「非空」子流的校验值（空文件没有子流，CRC 不在这里）
        // 只有 1 个子流时，kNumUnpackStream / kSize 都省略（官方 7-Zip 就是这样）。
        body.Add(kSubStreamsInfo);
        if (dataCount != 1)
        {
            body.Add(kNumUnpackStream);
            WriteNumber(body, (ulong)dataCount);
        }
        if (dataCount > 1)
        {
            body.Add(kSize);
            for (int i = 0; i < dataCount - 1; i++)
                WriteNumber(body, (ulong)dataFiles[i].Data.Length);
        }
        body.Add(kCRC);
        body.Add(0x01);                // allDefined → 后面直接是 CRC 值
        foreach (var f in dataFiles)
        {
            var c = Crc32(f.Data);
            body.Add((byte)(c & 0xFF)); body.Add((byte)((c >> 8) & 0xFF));
            body.Add((byte)((c >> 16) & 0xFF)); body.Add((byte)((c >> 24) & 0xFF));
        }
        body.Add(kEnd);                // kSubStreamsInfo 结束
        body.Add(kEnd);                // kMainStreamsInfo 结束

        // kFilesInfo
        // 属性写法统一是：属性ID + size(NUMBER) + 内部内容。
        // 内部内容对布尔向量类属性是：allDefined字节(0x00/0x01) [+ bitvector] + External字节(0x00) + 数据
        body.Add(kFilesInfo);
        WriteNumber(body, (ulong)files.Count);

        // kEmptyStream：标记哪些条目没有数据流（空文件）。
        // 格式：0x0E + size + allDefined字节(0x00) + bitvector（高位在前）
        // 没有空文件时整个属性省略（官方 7-Zip 就是这么做的）。
        // 注意：kEmptyStream / kEmptyFile 的数据是纯 BitVector，
        // 前面没有 AllAreDefined 字节（这点和 kMTime/kWinAttributes 不一样）。
        // 这点必须照官方 7-Zip 的字节流来，py7zr 的 read 也是不带该字节的。
        var emptyFlags = files.Select(f => f.Data.Length == 0).ToList();
        int numEmpty = emptyFlags.Count(x => x);
        if (numEmpty > 0)
        {
            body.Add(kEmptyStream);
            WriteNumber(body, (ulong)((files.Count + 7) / 8));
            WriteBoolVector(body, emptyFlags);

            // kEmptyFile：在「空流」这个子集里，再区分是空文件还是空目录。
            // 不写这个属性，解压器会把所有空流都当成目录建出来。
            body.Add(kEmptyFile);
            WriteNumber(body, (ulong)((numEmpty + 7) / 8));
            WriteBoolVector(body, emptyFlags.Where(x => x).Select(_ => true).ToList());
        }

        // kName：格式 0x11 + size(NUMBER) + External 字节 + 名字数据（UTF-16LE，每名以 00 00 结尾）
        // size 必须含 External 那一字节，否则 7-Zip 会读进下一个属性 ID 直接报 Headers Error。
        var nameData = new List<byte>();
        foreach (var f in files)
        {
            nameData.AddRange(Encoding.Unicode.GetBytes(f.Name));
            nameData.Add(0); nameData.Add(0);
        }
        body.Add(kName);
        WriteNumber(body, (ulong)(nameData.Count + 1));
        body.Add(0x00);                // External = false
        body.AddRange(nameData);

        // kMTime：格式 0x14 + size + allDefined(0x01) + External(0x00) + 每个文件 8 字节 FILETIME
        body.Add(kMTime);
        WriteNumber(body, (ulong)(2 + files.Count * 8));
        body.Add(0x01);                // allDefined
        body.Add(0x00);                // External
        long fileTime = DateTime.UtcNow.ToFileTimeUtc();
        foreach (var f in files)
            for (int i = 0; i < 8; i++) body.Add((byte)(fileTime >> (8 * i)));

        // kWinAttributes：格式 0x15 + size + allDefined(0x01) + External(0x00) + 每个文件 4 字节
        body.Add(kWinAttributes);
        WriteNumber(body, (ulong)(2 + filesCount * 4));
        body.Add(0x01);                // allDefined
        body.Add(0x00);                // External
        foreach (var f in files)
        {
            uint attr = 0x20; // ARCHIVE
            body.Add((byte)(attr & 0xFF)); body.Add((byte)((attr >> 8) & 0xFF));
            body.Add((byte)((attr >> 16) & 0xFF)); body.Add((byte)((attr >> 24) & 0xFF));
        }
        body.Add(kEnd);                // kFilesInfo 结束
        body.Add(kEnd);                // kHeader 结束

        hdr.AddRange(body);

        // ── 写文件 ──
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        var sig = new byte[32];
        // 签名
        sig[0] = 0x37; sig[1] = 0x7A; sig[2] = 0xBC; sig[3] = 0xAF; sig[4] = 0x27; sig[5] = 0x1C;
        sig[6] = 0x00; sig[7] = 0x04;   // 版本 0.4

        // 先写 packed 数据，再回填偏移
        fs.Write(sig, 0, 32);
        long packStart = fs.Position;
        fs.Write(packed, 0, packed.Length);
        long nextHeaderOffset = fs.Position - 32;

        var headerBytes = hdr.ToArray();
        fs.Write(headerBytes, 0, headerBytes.Length);

        // 回填签名头。
        // 布局： [8:12]=StartHeaderCRC  [12:20]=NextHeaderOffset
        //        [20:28]=NextHeaderSize [28:32]=NextHeaderCRC
        // StartHeaderCRC = CRC32(这 20 字节，即 offset+size+crc)
        var w = new byte[20];
        for (int i = 0; i < 8; i++) w[i] = (byte)(nextHeaderOffset >> (8 * i));
        for (int i = 0; i < 8; i++) w[8 + i] = (byte)((ulong)headerBytes.Length >> (8 * i));
        uint hc = Crc32(headerBytes);
        for (int i = 0; i < 4; i++) w[16 + i] = (byte)(hc >> (8 * i));
        uint shc = Crc32(w);

        fs.Position = 8;
        fs.Write(BitConverter.GetBytes(shc), 0, 4);   // StartHeaderCRC
        fs.Write(w, 0, 20);                           // offset + size + crc

        fs.Position = 0;
    }

    static void WriteBitConverterReversed(this FileStream fs, uint v)
    {
        var b = new byte[] { (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF), (byte)((v >> 24) & 0xFF) };
        fs.Write(b, 0, 4);
    }
}

using System;
using System.Buffers.Binary;
using System.Numerics;

namespace ViewEverything.Native;

internal static class ArchiveFormats
{
    // Aliases are for Windows file associations. Detection returns the container type.
    internal static readonly string[] Extensions =
    [
        ".zip", ".jar", ".apk", ".nupkg", ".vsix", ".xpi", ".whl", ".war", ".ear", ".zipx",
        ".rar", ".7z", ".tar", ".gz", ".tgz", ".gzip", ".bz2", ".tbz", ".tbz2", ".xz", ".txz",
        ".zst", ".zstd", ".tzst", ".lz4", ".cab", ".cpio", ".ar", ".a", ".deb", ".udeb", ".rpm",
        ".iso", ".lzh", ".lha", ".xar", ".pkg", ".wim", ".swm", ".esd", ".lzma", ".tlz", ".z",
        ".arj", ".chm", ".dmg", ".vhd", ".vhdx", ".udf", ".squashfs", ".sqfs", ".ppmd", ".pmd",
        ".lzma86", ".vmdk", ".vdi", ".qcow", ".qcow2"
    ];

    internal static string? Detect(ReadOnlySpan<byte> head, long length)
    {
        if (head.Length < 3) return null;
        if (head.StartsWith("PK\x03\x04"u8) || head.StartsWith("PK\x05\x06"u8) ||
            head.StartsWith("PK\x07\x08PK\x03\x04"u8)) return ".zip";
        if (head.StartsWith("Rar!\x1a\x07\0"u8) || head.StartsWith("Rar!\x1a\x07\x01\0"u8)) return ".rar";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x37,0x7a,0xbc,0xaf,0x27,0x1c])) return ".7z";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x1f,0x8b,8]) && head.Length>=10 && (head[3]&0xe0)==0) return ".gz";
        if (head.StartsWith("BZh"u8) && head.Length>=10 && head[3] is >=49 and <=57 &&
            (head[4..].StartsWith("1AY&SY"u8) || head[4..].StartsWith((ReadOnlySpan<byte>)[23,114,69,56,80,144]))) return ".bz2";
        if (head.StartsWith((ReadOnlySpan<byte>)[0xfd,0x37,0x7a,0x58,0x5a,0])) return ".xz";
        if (head.StartsWith((ReadOnlySpan<byte>)[31,157]) && (head[2]&0x60)==0 && (head[2]&31) is >=9 and <=16) return ".z";

        // Zstandard and LZ4 share the same skippable-frame range. The next
        // data frame determines which decoder to use.
        var data=head;
        while (data.Length>=8 && (U32(data)&0xfffffff0)==0x184d2a50)
        {
            uint skip=U32(data[4..]);
            if (skip>data.Length-8) return null;
            data=data[(8+(int)skip)..];
        }
        if (data.Length>=4 && U32(data)==0xfd2fb528) return ".zst";
        if (data.Length>=7 && U32(data)==0x184d2204 && (data[4]&0xc2)==0x40) return ".lz4";

        if (head.StartsWith("MSCF\0\0\0\0"u8) && head.Length>=36 && U32(head[8..])>=36 &&
            head[25]==1 && U16(head[26..])>0) return ".cab";
        if (head.StartsWith("MSWIM\0\0\0"u8)) return ".wim";
        if (head.StartsWith("xar!\0\x1c\0\x01"u8)) return ".xar";
        if (head.StartsWith((ReadOnlySpan<byte>)[0xed,0xab,0xee,0xdb]) && head.Length>=96 && head[4] is 3 or 4) return ".rpm";
        if (head.StartsWith("!<arch>\n"u8))
        {
            if (head[8..].StartsWith("debian-binary"u8) && head.Length>=72 && head[68..].StartsWith("2.0\n"u8)) return ".deb";
            return ".ar";
        }
        if (IsCpio(head)) return ".cpio";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x8f,0xaf,0xac,0x84])) return ".ppmd";
        if (head.StartsWith((ReadOnlySpan<byte>)[0x60,0xea]) && head.Length>=12 &&
            U16(head[2..]) is >=30 and <=2600 && head[10]==2) return ".arj";
        if (head.StartsWith("ITSF"u8) && head.Length>=12 && U32(head[4..]) is 2 or 3 &&
            U32(head[8..]) is 0x58 or 0x60) return ".chm";
        if (head.Length>=22 && head[2]=='-' && head[3]=='l' && head[4] is 104 or 122 && head[6]=='-' &&
            head[20]<=3 && head[5] is >=48 and <=57 or 100 or 115) return ".lzh";

        if (head.Length>=32775 && head[32774]==1)
        {
            var id=head.Slice(32769,5);
            if (id.SequenceEqual("CD001"u8) && head[32768]<=3) return ".iso";
            if (id.SequenceEqual("BEA01"u8) || id.SequenceEqual("NSR02"u8) || id.SequenceEqual("NSR03"u8)) return ".udf";
        }
        if (head.StartsWith("vhdxfile"u8)) return ".vhdx";
        if (head.Length>=512 && IsVhd(head)) return ".vhd";
        if (head.StartsWith("KDMV"u8) && head.Length>=8 && U32(head[4..]) is >=1 and <=3) return ".vmdk";
        if (head.Length>=72 && U32(head[64..])==0xbeda107f && head[70]==1 && head[71]==0) return ".vdi";
        if (head.StartsWith((ReadOnlySpan<byte>)[81,70,73,251,0,0,0]) && head.Length>=8 && head[7] is >=1 and <=3) return ".qcow";
        if (head.Length>=32 && U32(head) is 0x73717368 or 0x68737173 or 0x71736873 or 0x73687371 &&
            (U16(head[28..]) is >=1 and <=4 || BinaryPrimitives.ReadUInt16BigEndian(head[28..]) is >=1 and <=4)) return ".squashfs";

        // LZMA-alone has no magic. Check dictionary, length and range coder
        // together so settings, source text and zero-filled data stay untouched.
        if (IsLzma(head)) return ".lzma";
        if (head[0]<=1 && IsLzma(head[1..])) return ".lzma86";
        if (head.Length>=512 && length>=512 && TarHeader(head[..512])) return ".tar";
        return null;
    }

    internal static string? DetectFooter(ReadOnlySpan<byte> tail)
    {
        if (tail.Length<512) return null;
        var footer=tail[^512..];
        if (footer.StartsWith("koly\0\0\0\x04\0\0\x02\0"u8)) return ".dmg";
        return IsVhd(footer) ? ".vhd" : null;
    }

    static bool IsVhd(ReadOnlySpan<byte> footer) => footer.StartsWith("conectix"u8)
        && footer.Length>=64 && BinaryPrimitives.ReadUInt32BigEndian(footer[12..])==0x10000
        && BinaryPrimitives.ReadUInt32BigEndian(footer[60..]) is 2 or 3 or 4;

    static bool IsLzma(ReadOnlySpan<byte> h)
    {
        if (h.Length<18 || h[0]>=225 || h[13]!=0 || h[12] is not (0 or 255)) return false;
        uint dictionary=U32(h[1..]);
        if (dictionary<4096 || dictionary>0x40000000) return false;
        if (!BitOperations.IsPow2(dictionary) && !(dictionary%3==0 && BitOperations.IsPow2(dictionary/3))) return false;
        ulong size=BinaryPrimitives.ReadUInt64LittleEndian(h[5..]);
        return size==ulong.MaxValue || size<(1UL<<48) && (size==0 || h[14]<128);
    }

    static bool IsCpio(ReadOnlySpan<byte> h)
    {
        if (h.Length<26) return false;
        if (h.StartsWith("070701"u8) || h.StartsWith("070702"u8))
            return h.Length>=110 && h[6..110].IndexOfAnyExcept("0123456789abcdefABCDEF"u8)<0 &&
                h[94..102].IndexOfAnyExcept((byte)'0')>=0;
        if (h.StartsWith("070707"u8))
            return h.Length>=76 && h[6..76].IndexOfAnyExceptInRange((byte)'0',(byte)'7')<0 && h[59..65].IndexOfAnyExcept((byte)'0')>=0;
        if (U16(h) is not (0x71c7 or 0xc771)) return false;
        int nameLength=U16(h)==0x71c7 ? U16(h[20..]) : BinaryPrimitives.ReadUInt16BigEndian(h[20..]);
        return nameLength is >0 and <=4096 && (h.Length<26+nameLength || h[25+nameLength]==0);
    }

    static bool TarHeader(ReadOnlySpan<byte> block)
    {
        // Validates both classic v7 and ustar/pax headers, including the historical
        // signed-byte checksum used by some writers for non-ASCII names.
        if (block[0]==0 || block[148] is not (32 or >=48 and <=55)) return false;
        int sum=0, signed=0, expected=0;
        foreach(byte digit in block[148..156])
        {
            if (digit is 0 or 32) continue;
            if (digit is <48 or >55) return false;
            expected=expected*8+digit-48;
        }
        for(int i=0;i<512;i++)
        {
            int b=i is >=148 and <156 ? 32 : block[i];
            sum+=b;
            signed+=unchecked((sbyte)b);
        }
        return expected!=0 && (expected==sum || expected==signed);
    }

    static ushort U16(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    static uint U32(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}

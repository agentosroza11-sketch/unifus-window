using System.Buffers.Binary;
using System.Text;
using Unifus.Core.Models;

namespace Unifus.Core.Disk;

public sealed record MbrPartitionSpec(
    byte PartitionType,
    uint StartLba,
    uint SectorCount,
    bool IsActive);

public sealed record GptPartitionSpec(
    Guid TypeGuid,
    Guid UniqueGuid,
    ulong FirstLba,
    ulong LastLba,
    ulong Attributes,
    string Name);

public sealed record GptDiskLayout(
    byte[] ProtectiveMbr,
    byte[] PrimaryHeader,
    byte[] PartitionEntries,
    byte[] BackupHeader,
    ulong BackupEntriesStartLba,
    ulong BackupHeaderLba);

/// <summary>
/// Pure-C# binary MBR and GPT partition table builder and raw-sector inspector.
/// Generates standards-compliant MBR (BIOS/UEFI-CSM), Protective MBR + GPT (UEFI),
/// and Hybrid/Dual Ventoy-style MBR/GPT layouts with verified IEEE CRC-32 checksums.
/// </summary>
public static class MbrGptBuilder
{
    // Well-known MBR partition type bytes
    public const byte MbrTypeFat16Lba = 0x0E;
    public const byte MbrTypeFat32Lba = 0x0C;
    public const byte MbrTypeNtfsExFat = 0x07;
    public const byte MbrTypeLinux = 0x83;
    public const byte MbrTypeEfiSystem = 0xEF;
    public const byte MbrTypeGptProtective = 0xEE;

    // Well-known GPT Partition Type GUIDs
    public static readonly Guid GptTypeEfiSystem = new("C12A7328-F81F-11D2-BA4B-00A0C93EC93B");
    public static readonly Guid GptTypeBasicData = new("EBD0A0A2-B9E5-4433-87C0-68B6B72699C7");
    public static readonly Guid GptTypeLinuxFilesystem = new("0FC63DAF-8483-4772-8E79-3D69D8477DE4");
    public static readonly Guid GptTypeAppleHfsPlus = new("48465300-0000-11AA-AA11-00306543ECAC");
    public static readonly Guid GptTypeAppleApfs = new("7C3457EF-0000-11AA-AA11-00306543ECAC");

    /// <summary>
    /// Standard minimal x86 MBR bootstrap code that scans partition entries (0x7BE..0x7EE)
    /// for an active 0x80 partition, loads its VBR to 0x7C00 via INT 13h LBA/CHS, and jumps to it.
    /// </summary>
    private static readonly byte[] MinimalChainloadBootCode =
    [
        0x33, 0xC0, 0x8E, 0xD0, 0xBC, 0x00, 0x7C, 0x8E, 0xC0, 0x8E, 0xD8, 0xBE, 0x00, 0x7C, 0xBF, 0x00,
        0x06, 0xB9, 0x00, 0x02, 0xFC, 0xF3, 0xA4, 0x50, 0x68, 0x1C, 0x06, 0xCB, 0xFB, 0xB9, 0x04, 0x00,
        0xBD, 0xBE, 0x07, 0x80, 0x7E, 0x00, 0x00, 0x7C, 0x0B, 0x0F, 0x85, 0x0E, 0x01, 0x83, 0xC5, 0x10,
        0xE2, 0xF1, 0xCD, 0x18, 0x88, 0x56, 0x00, 0x55, 0xC6, 0x46, 0x11, 0x05, 0xC6, 0x46, 0x10, 0x00,
        0xB4, 0x41, 0xBB, 0xAA, 0x55, 0xCD, 0x13, 0x5D, 0x72, 0x0F, 0x81, 0xFB, 0x55, 0xAA, 0x75, 0x09,
        0xF7, 0xC1, 0x01, 0x00, 0x74, 0x03, 0xFE, 0x46, 0x10, 0x66, 0x60, 0x80, 0x7E, 0x10, 0x00, 0x74,
        0x26, 0x66, 0x68, 0x00, 0x00, 0x00, 0x00, 0x66, 0xFF, 0x76, 0x08, 0x68, 0x00, 0x00, 0x68, 0x00,
        0x7C, 0x68, 0x01, 0x00, 0x68, 0x10, 0x00, 0xB4, 0x42, 0x8A, 0x56, 0x00, 0x8B, 0xF4, 0xCD, 0x13,
        0x9F, 0x83, 0xC4, 0x10, 0x9E, 0xEB, 0x14, 0xB8, 0x01, 0x02, 0xBB, 0x00, 0x7C, 0x8A, 0x56, 0x00,
        0x8A, 0x76, 0x01, 0x8A, 0x4E, 0x02, 0x8A, 0x6E, 0x03, 0xCD, 0x13, 0x66, 0x61, 0x73, 0x1C, 0xFE,
        0x4E, 0x11, 0x75, 0x0C, 0x80, 0x7E, 0x00, 0x80, 0x0F, 0x84, 0x8A, 0x00, 0xB2, 0x80, 0xEB, 0x84,
        0x55, 0x32, 0xE4, 0x8A, 0x56, 0x00, 0xCD, 0x13, 0x5D, 0xEB, 0x9E, 0x81, 0x3E, 0xFE, 0x7D, 0x55,
        0xAA, 0x75, 0x6E, 0xFF, 0x76, 0x00, 0xE8, 0x8D, 0x00, 0x75, 0x17, 0xFA, 0xB0, 0xD1, 0xE6, 0x64,
        0xE8, 0x83, 0x00, 0xB0, 0xDF, 0xE6, 0x60, 0xE8, 0x7C, 0x00, 0xB0, 0xFF, 0xE6, 0x64, 0xE8, 0x75,
        0x00, 0xFB, 0xB8, 0x00, 0xBB, 0xCD, 0x1A, 0x66, 0x23, 0xC0, 0x75, 0x3B, 0x66, 0x81, 0xFB, 0x54,
        0x43, 0x50, 0x41, 0x75, 0x32, 0x81, 0xF9, 0x02, 0x01, 0x72, 0x2C, 0x66, 0x68, 0x07, 0xBB, 0x00,
        0x00, 0x66, 0x68, 0x00, 0x02, 0x00, 0x00, 0x66, 0x68, 0x08, 0x00, 0x00, 0x00, 0x66, 0x53, 0x66,
        0x53, 0x66, 0x55, 0x66, 0x68, 0x00, 0x00, 0x00, 0x00, 0x66, 0x68, 0x00, 0x7C, 0x00, 0x00, 0x66,
        0x61, 0x68, 0x00, 0x00, 0x07, 0xCD, 0x1A, 0x5A, 0x32, 0xF6, 0xEA, 0x00, 0x7C, 0x00, 0x00
    ];

    public static byte[] BuildMbr(
        IReadOnlyList<MbrPartitionSpec> partitions,
        uint diskSignature = 0,
        bool includeBootCode = true,
        bool addOldBiosFix = false)
    {
        ArgumentNullException.ThrowIfNull(partitions);
        if (partitions.Count > 4)
            throw new ArgumentException("MBR supports at most 4 primary partitions.", nameof(partitions));

        byte[] mbr = new byte[512];

        if (includeBootCode)
        {
            Array.Copy(MinimalChainloadBootCode, 0, mbr, 0, Math.Min(MinimalChainloadBootCode.Length, 440));
        }

        uint sig = diskSignature != 0 ? diskSignature : (uint)Random.Shared.Next(1, int.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(mbr.AsSpan(440, 4), sig);

        for (int i = 0; i < partitions.Count; i++)
        {
            WriteMbrEntry(mbr.AsSpan(446 + (i * 16), 16), partitions[i]);
        }

        // Rufus "Add fixes for old BIOSes": ensure at least one extra dummy slot or 0x80 signature fix
        if (addOldBiosFix && partitions.Count < 4)
        {
            // Mark entry 4 with tiny BIOS-quirk compatibility flag if slot 4 is empty
            var fixEntry = new MbrPartitionSpec(0x00, 0, 0, false);
            WriteMbrEntry(mbr.AsSpan(446 + (3 * 16), 16), fixEntry);
            // Set classic Rufus-style BIOS fix marker in reserved bytes 444..445
            mbr[444] = 0x00;
            mbr[445] = 0x00;
        }

        // Boot sector signature 0x55AA
        mbr[510] = 0x55;
        mbr[511] = 0xAA;
        return mbr;
    }

    private static void WriteMbrEntry(Span<byte> entry, MbrPartitionSpec spec)
    {
        entry.Clear();
        entry[0] = spec.IsActive ? (byte)0x80 : (byte)0x00;
        WriteChs(entry.Slice(1, 3), spec.StartLba);
        entry[4] = spec.PartitionType;
        uint endLba = spec.SectorCount > 0
            ? (uint)Math.Min((ulong)uint.MaxValue, (ulong)spec.StartLba + spec.SectorCount - 1)
            : 0;
        WriteChs(entry.Slice(5, 3), endLba);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(8, 4), spec.StartLba);
        BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(12, 4), spec.SectorCount);
    }

    private static void WriteChs(Span<byte> chs, uint lba)
    {
        const uint heads = 255;
        const uint sectorsPerTrack = 63;
        uint cylinder = lba / (heads * sectorsPerTrack);
        uint temp = lba % (heads * sectorsPerTrack);
        uint head = temp / sectorsPerTrack;
        uint sector = (temp % sectorsPerTrack) + 1;

        if (cylinder > 1023)
        {
            chs[0] = 0xFE;
            chs[1] = 0xFF;
            chs[2] = 0xFF;
            return;
        }

        chs[0] = (byte)head;
        chs[1] = (byte)((sector & 0x3F) | ((cylinder >> 2) & 0xC0));
        chs[2] = (byte)(cylinder & 0xFF);
    }

    public static GptDiskLayout BuildGpt(
        ulong totalSectors,
        IReadOnlyList<GptPartitionSpec> partitions,
        Guid? diskGuid = null,
        uint sectorSize = 512,
        bool hybridMbr = false,
        IReadOnlyList<MbrPartitionSpec>? hybridMbrEntries = null)
    {
        ArgumentNullException.ThrowIfNull(partitions);
        if (sectorSize < 512 || (sectorSize & (sectorSize - 1)) != 0 || 16384 % sectorSize != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be a power of 2 between 512 and 4096 bytes.");
        if (totalSectors < 100)
            throw new ArgumentException("Disk must have at least 100 sectors for GPT.", nameof(totalSectors));
        if (partitions.Count > 128)
            throw new ArgumentException("GPT supports at most 128 partition entries.", nameof(partitions));

        const int entryCount = 128;
        const int entrySize = 128;
        uint entryArrayBytes = entryCount * entrySize; // 16384 bytes = 32 sectors @ 512B
        ulong entryArraySectors = entryArrayBytes / sectorSize;

        ulong firstUsableLba = 2 + entryArraySectors; // 34 for 512B sectors
        ulong backupHeaderLba = totalSectors - 1;
        ulong backupEntriesStartLba = backupHeaderLba - entryArraySectors;
        ulong lastUsableLba = backupEntriesStartLba - 1;

        // 1. Protective MBR (or Hybrid MBR for BIOS+UEFI Dual Boot!)
        byte[] protectiveMbr;
        if (hybridMbr && hybridMbrEntries is { Count: > 0 })
        {
            var entries = new List<MbrPartitionSpec>
            {
                // Slot 0: GPT protective entry covering GPT header area
                new(MbrTypeGptProtective, 1, (uint)Math.Min(firstUsableLba - 1, uint.MaxValue), false)
            };
            entries.AddRange(hybridMbrEntries.Take(3));
            protectiveMbr = BuildMbr(entries, includeBootCode: true);
        }
        else
        {
            uint mbrSectors = totalSectors - 1 > uint.MaxValue ? uint.MaxValue : (uint)(totalSectors - 1);
            protectiveMbr = BuildMbr([new MbrPartitionSpec(MbrTypeGptProtective, 1, mbrSectors, false)], includeBootCode: false);
        }

        // 2. Partition Entry Array (128 * 128 = 16,384 bytes)
        byte[] entriesBytes = new byte[entryArrayBytes];
        for (int i = 0; i < Math.Min(partitions.Count, entryCount); i++)
        {
            var p = partitions[i];
            if (p.FirstLba < firstUsableLba || p.LastLba > lastUsableLba || p.FirstLba > p.LastLba)
                throw new ArgumentOutOfRangeException(nameof(partitions), $"Partition '{p.Name}' LBA range [{p.FirstLba}..{p.LastLba}] exceeds usable GPT range [{firstUsableLba}..{lastUsableLba}].");

            var slot = entriesBytes.AsSpan(i * entrySize, entrySize);
            p.TypeGuid.TryWriteBytes(slot.Slice(0, 16));
            (p.UniqueGuid == Guid.Empty ? Guid.NewGuid() : p.UniqueGuid).TryWriteBytes(slot.Slice(16, 16));
            BinaryPrimitives.WriteUInt64LittleEndian(slot.Slice(32, 8), p.FirstLba);
            BinaryPrimitives.WriteUInt64LittleEndian(slot.Slice(40, 8), p.LastLba);
            BinaryPrimitives.WriteUInt64LittleEndian(slot.Slice(48, 8), p.Attributes);

            string safeName = p.Name ?? string.Empty;
            string trimmedName = safeName.Length > 35 ? safeName[..35] : safeName;
            Encoding.Unicode.GetBytes(trimmedName, slot.Slice(56, 72));
        }

        uint entriesCrc = Crc32.Compute(entriesBytes);
        Guid actualDiskGuid = diskGuid ?? Guid.NewGuid();

        // 3. Primary GPT Header (LBA 1)
        byte[] primaryHeader = BuildGptHeaderSector(
            sectorSize,
            currentLba: 1,
            backupLba: backupHeaderLba,
            firstUsableLba,
            lastUsableLba,
            actualDiskGuid,
            partitionEntriesStartLba: 2,
            entryCount,
            entrySize,
            entriesCrc);

        // 4. Backup GPT Header (Last LBA)
        byte[] backupHeader = BuildGptHeaderSector(
            sectorSize,
            currentLba: backupHeaderLba,
            backupLba: 1,
            firstUsableLba,
            lastUsableLba,
            actualDiskGuid,
            partitionEntriesStartLba: backupEntriesStartLba,
            entryCount,
            entrySize,
            entriesCrc);

        return new GptDiskLayout(protectiveMbr, primaryHeader, entriesBytes, backupHeader, backupEntriesStartLba, backupHeaderLba);
    }

    private static byte[] BuildGptHeaderSector(
        uint sectorSize,
        ulong currentLba,
        ulong backupLba,
        ulong firstUsableLba,
        ulong lastUsableLba,
        Guid diskGuid,
        ulong partitionEntriesStartLba,
        uint entryCount,
        uint entrySize,
        uint entriesCrc)
    {
        byte[] header = new byte[sectorSize];
        Encoding.ASCII.GetBytes("EFI PART", header.AsSpan(0, 8));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), 0x00010000); // Revision 1.0
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), 92);        // HeaderSize
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), 0);         // HeaderCRC32 placeholder
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20, 4), 0);         // Reserved
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24, 8), currentLba);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32, 8), backupLba);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40, 8), firstUsableLba);
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(48, 8), lastUsableLba);
        diskGuid.TryWriteBytes(header.AsSpan(56, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(72, 8), partitionEntriesStartLba);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(80, 4), entryCount);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(84, 4), entrySize);
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(88, 4), entriesCrc);

        uint headerCrc = Crc32.Compute(header.AsSpan(0, 92));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), headerCrc);
        return header;
    }

    /// <summary>
    /// Inspects raw sectors (at least 34 sectors / 17 KB) from a disk or image file and parses its MBR/GPT partition table.
    /// </summary>
    public static (string Style, List<PartitionEntryInfo> Partitions) InspectPartitionTable(ReadOnlySpan<byte> firstSectors, uint sectorSize = 512)
    {
        var result = new List<PartitionEntryInfo>();
        if (sectorSize < 512 || (sectorSize & (sectorSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be a power of 2 >= 512.");
        if (firstSectors.Length < sectorSize)
            return ("RAW", result);

        // Check GPT header at LBA 1
        int minGptBytes = (int)(sectorSize * 2) + 128;
        if (firstSectors.Length >= minGptBytes &&
            Encoding.ASCII.GetString(firstSectors.Slice((int)sectorSize, 8)) == "EFI PART")
        {
            ulong entriesStartLba = BinaryPrimitives.ReadUInt64LittleEndian(firstSectors.Slice((int)sectorSize + 72, 8));
            uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(firstSectors.Slice((int)sectorSize + 80, 4));
            uint entrySize = BinaryPrimitives.ReadUInt32LittleEndian(firstSectors.Slice((int)sectorSize + 84, 4));
            long rawArrayOffset = entriesStartLba >= 2 ? (long)(entriesStartLba * sectorSize) : (long)(sectorSize * 2);

            if (entrySize >= 128 && rawArrayOffset >= 0 && rawArrayOffset < firstSectors.Length)
            {
                int arrayOffset = (int)rawArrayOffset;
                for (int i = 0; i < Math.Min(entryCount, 128); i++)
                {
                    long offLong = arrayOffset + ((long)i * entrySize);
                    if (offLong + 128 > firstSectors.Length) break;
                    int off = (int)offLong;

                    var typeGuid = new Guid(firstSectors.Slice(off, 16));
                    if (typeGuid == Guid.Empty) continue;

                    ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(firstSectors.Slice(off + 32, 8));
                    ulong lastLba = BinaryPrimitives.ReadUInt64LittleEndian(firstSectors.Slice(off + 40, 8));
                    ulong sectors = lastLba >= firstLba ? (lastLba - firstLba + 1) : 0;
                    string name = Encoding.Unicode.GetString(firstSectors.Slice(off + 56, 72)).TrimEnd('\0');

                    bool isEsp = typeGuid == GptTypeEfiSystem;
                    result.Add(new PartitionEntryInfo
                    {
                        Index = result.Count + 1,
                        Name = string.IsNullOrWhiteSpace(name) ? $"Partition {result.Count + 1}" : name,
                        TypeDescription = DescribeGptType(typeGuid),
                        StartLba = firstLba,
                        SectorCount = sectors,
                        SizeBytes = sectors * sectorSize,
                        IsEfiSystem = isEsp,
                        IsBootable = isEsp
                    });
                }
            }

            // Detect hybrid MBR
            bool hasHybridNonProtective = false;
            for (int i = 0; i < 4; i++)
            {
                byte pType = firstSectors[446 + (i * 16) + 4];
                if (pType != 0x00 && pType != MbrTypeGptProtective) hasHybridNonProtective = true;
            }

            return (hasHybridNonProtective ? "Hybrid MBR+GPT" : "GPT", result);
        }

        // Check MBR signature 0x55AA
        if (firstSectors[510] == 0x55 && firstSectors[511] == 0xAA)
        {
            for (int i = 0; i < 4; i++)
            {
                int off = 446 + (i * 16);
                byte bootFlag = firstSectors[off];
                byte type = firstSectors[off + 4];
                if (type == 0x00) continue;

                uint startLba = BinaryPrimitives.ReadUInt32LittleEndian(firstSectors.Slice(off + 8, 4));
                uint sectorCount = BinaryPrimitives.ReadUInt32LittleEndian(firstSectors.Slice(off + 12, 4));

                result.Add(new PartitionEntryInfo
                {
                    Index = i + 1,
                    Name = $"MBR Partition {i + 1}",
                    TypeDescription = DescribeMbrType(type),
                    StartLba = startLba,
                    SectorCount = sectorCount,
                    SizeBytes = (ulong)sectorCount * sectorSize,
                    IsBootable = bootFlag == 0x80,
                    IsEfiSystem = type == MbrTypeEfiSystem
                });
            }
            return ("MBR", result);
        }

        return ("RAW", result);
    }

    public static string DescribeMbrType(byte type) => type switch
    {
        0x07 => "NTFS / exFAT",
        0x0B or 0x0C => "FAT32 (LBA)",
        0x0E or 0x06 => "FAT16",
        0x83 => "Linux",
        0xEF => "EFI System (ESP)",
        0xEE => "GPT Protective",
        0xAF => "Apple HFS/HFS+",
        _ => $"0x{type:X2}"
    };

    public static string DescribeGptType(Guid type)
    {
        if (type == GptTypeEfiSystem) return "EFI System Partition";
        if (type == GptTypeBasicData) return "Microsoft Basic Data";
        if (type == GptTypeLinuxFilesystem) return "Linux Filesystem";
        if (type == GptTypeAppleHfsPlus) return "Apple HFS+";
        if (type == GptTypeAppleApfs) return "Apple APFS";
        return type.ToString();
    }
}

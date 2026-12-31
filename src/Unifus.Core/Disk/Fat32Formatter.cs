using System.Buffers.Binary;
using System.Text;

namespace Unifus.Core.Disk;

public sealed record Fat32VolumeMetadata(
    byte[] BootSector,
    byte[] FsInfoSector,
    byte[] FatInitialSector,
    byte[] RootDirectorySector,
    uint SectorsPerFat,
    uint ReservedSectors,
    uint SectorsPerCluster,
    uint TotalSectors);

/// <summary>
/// Pure-C# Large FAT32 (>32 GB up to 2 TB) Boot Sector / BPB / FSInfo / FAT Table builder.
/// Allows Unifus to format USB drives larger than Windows' built-in 32 GB FAT32 limit,
/// matching Rufus's Large FAT32 capability for UEFI boot compatibility.
/// </summary>
public static class Fat32Formatter
{
    public const uint MinFat32Clusters = 65525;

    public static Fat32VolumeMetadata BuildFat32Structures(
        uint totalSectors,
        string volumeLabel = "UNIFUS_BOOT",
        uint clusterSizeBytes = 0,
        uint hiddenSectors = 2048,
        uint sectorSize = 512)
    {
        if (sectorSize < 512 || sectorSize > 4096 || (sectorSize & (sectorSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be a power of 2 between 512 and 4096 bytes.");

        if (totalSectors < 66000)
            throw new ArgumentException("FAT32 requires at least ~33 MB (66,000 sectors).", nameof(totalSectors));

        uint spc = clusterSizeBytes > 0
            ? Math.Clamp(clusterSizeBytes / sectorSize, 1u, 128u)
            : ChooseDefaultSectorsPerCluster(totalSectors, sectorSize);

        // Ensure power of 2
        spc = RoundToPowerOfTwo(spc);

        const uint reservedSectors = 32;
        const uint numFats = 2;

        // Exact FAT32 sectors-per-FAT formula supporting any sector size (512..4096):
        // We need sectorsPerFat * (sectorSize / 4) >= totalClusters + 2
        ulong fatEntriesPerSector = sectorSize / 4;
        ulong numerator = ((ulong)totalSectors - reservedSectors) + (2UL * spc);
        ulong denominator = (fatEntriesPerSector * spc) + numFats;
        uint sectorsPerFat = (uint)((numerator + denominator - 1) / denominator);

        ulong metadataSectors = reservedSectors + (numFats * (ulong)sectorsPerFat);
        if (metadataSectors >= totalSectors)
            throw new ArgumentException("Volume is too small to hold FAT32 metadata structures.", nameof(totalSectors));

        uint dataSectors = (uint)(totalSectors - metadataSectors);
        uint totalClusters = dataSectors / spc;

        if (totalClusters < MinFat32Clusters)
        {
            throw new ArgumentException(
                $"Volume with {totalSectors} sectors and {spc * sectorSize}-byte clusters yields only {totalClusters} clusters (FAT32 requires at least {MinFat32Clusters}). Use a smaller cluster size or larger partition.",
                nameof(clusterSizeBytes));
        }

        // 1. Boot Sector (LBA 0 of partition, also copied to LBA 6)
        byte[] boot = new byte[sectorSize];
        boot[0] = 0xEB; boot[1] = 0x58; boot[2] = 0x90; // JMP SHORT 0x5A; NOP
        Encoding.ASCII.GetBytes("UNIFUS12", boot.AsSpan(3, 8)); // OEM Name
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(11, 2), (ushort)sectorSize);
        boot[13] = (byte)spc;
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(14, 2), (ushort)reservedSectors);
        boot[16] = (byte)numFats;
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(17, 2), 0); // RootEntCnt = 0 for FAT32
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(19, 2), 0); // TotSec16 = 0
        boot[21] = 0xF8; // Media descriptor (fixed/removable disk)
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(22, 2), 0); // FATSz16 = 0
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(24, 2), 63); // SecPerTrk
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(26, 2), 255); // NumHeads
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(28, 4), hiddenSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(32, 4), totalSectors);

        // FAT32 Extended BPB
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(36, 4), sectorsPerFat);
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(40, 2), 0); // ExtFlags
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(42, 2), 0); // FSVer 0.0
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(44, 4), 2); // RootClus = 2
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(48, 2), 1); // FSInfo = sector 1
        BinaryPrimitives.WriteUInt16LittleEndian(boot.AsSpan(50, 2), 6); // BkBootSec = sector 6
        boot[64] = 0x80; // DrvNum
        boot[66] = 0x29; // BootSig
        uint volId = (uint)Random.Shared.Next(1, int.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(boot.AsSpan(67, 4), volId);

        string cleanLabel = SanitizeFatLabel(volumeLabel);
        Encoding.ASCII.GetBytes(cleanLabel, boot.AsSpan(71, 11));
        Encoding.ASCII.GetBytes("FAT32   ", boot.AsSpan(82, 8));

        boot[510] = 0x55;
        boot[511] = 0xAA;

        // 2. FSInfo Sector (LBA 1 of partition)
        byte[] fsInfo = new byte[sectorSize];
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(0, 4), 0x41615252);   // LeadSig "RRaA"
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(484, 4), 0x61417272); // StrucSig "rrAa"
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(488, 4), totalClusters > 1 ? totalClusters - 1 : 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(492, 4), 3);          // Next free cluster = 3
        BinaryPrimitives.WriteUInt32LittleEndian(fsInfo.AsSpan(508, 4), 0xAA550000); // TrailSig

        // 3. Initial FAT sector (Entries 0, 1, 2 for root directory EOF)
        byte[] fat0 = new byte[sectorSize];
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(0, 4), 0x0FFFFFF8);
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(4, 4), 0x0FFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(fat0.AsSpan(8, 4), 0x0FFFFFFF); // Root cluster 2 EOC

        // 4. Root Directory Sector with Volume Label entry
        byte[] rootDir = new byte[sectorSize];
        Encoding.ASCII.GetBytes(cleanLabel, rootDir.AsSpan(0, 11));
        rootDir[11] = 0x08; // ATTR_VOLUME_ID

        return new Fat32VolumeMetadata(boot, fsInfo, fat0, rootDir, sectorsPerFat, reservedSectors, spc, totalSectors);
    }

    /// <summary>
    /// Writes primary/backup boot sectors, FSInfo, FAT1, FAT2, and cleared root directory cluster to a stream.
    /// </summary>
    public static void WriteFat32Structures(Stream target, long partitionOffsetBytes, Fat32VolumeMetadata meta)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(meta);

        int sectorSize = meta.BootSector.Length;
        byte[] zeroSector = new byte[sectorSize];

        // Clear reserved area (0..ReservedSectors-1)
        target.Position = partitionOffsetBytes;
        for (uint s = 0; s < meta.ReservedSectors; s++)
            target.Write(zeroSector, 0, sectorSize);

        // Primary Boot Sector (LBA 0) & FSInfo (LBA 1)
        target.Position = partitionOffsetBytes;
        target.Write(meta.BootSector, 0, sectorSize);
        target.Write(meta.FsInfoSector, 0, sectorSize);

        // Backup Boot Sector (LBA 6) & Backup FSInfo (LBA 7)
        target.Position = partitionOffsetBytes + (6L * sectorSize);
        target.Write(meta.BootSector, 0, sectorSize);
        target.Write(meta.FsInfoSector, 0, sectorSize);

        // FAT1 & FAT2: write initial sector and zero all remaining FAT sectors so stale entries cannot corrupt the volume
        long fat1Offset = partitionOffsetBytes + ((long)meta.ReservedSectors * sectorSize);
        long fat2Offset = fat1Offset + ((long)meta.SectorsPerFat * sectorSize);
        long remainingFatBytes = Math.Max(0L, ((long)meta.SectorsPerFat - 1L) * sectorSize);
        byte[] zeroChunk = remainingFatBytes > 0 ? new byte[(int)Math.Min(remainingFatBytes, 1024L * 1024L)] : [];

        target.Position = fat1Offset;
        target.Write(meta.FatInitialSector, 0, sectorSize);
        WriteZeros(target, remainingFatBytes, zeroChunk);

        target.Position = fat2Offset;
        target.Write(meta.FatInitialSector, 0, sectorSize);
        WriteZeros(target, remainingFatBytes, zeroChunk);

        // Root directory cluster (Cluster 2 = start of data region)
        long rootOffset = fat2Offset + ((long)meta.SectorsPerFat * sectorSize);
        target.Position = rootOffset;
        target.Write(meta.RootDirectorySector, 0, sectorSize);
        for (uint s = 1; s < meta.SectorsPerCluster; s++)
            target.Write(zeroSector, 0, sectorSize);

        target.Flush();
    }

    private static void WriteZeros(Stream target, long byteCount, byte[] zeroChunk)
    {
        long remaining = byteCount;
        while (remaining > 0)
        {
            int toWrite = (int)Math.Min(remaining, zeroChunk.Length);
            target.Write(zeroChunk, 0, toWrite);
            remaining -= toWrite;
        }
    }

    public static string SanitizeFatLabel(string? label)
    {
        var sb = new StringBuilder(11);
        foreach (char c in (label ?? "UNIFUS").ToUpperInvariant())
        {
            if (sb.Length >= 11) break;
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-' || c == ' ')
                sb.Append(c);
        }
        if (sb.Length == 0 || sb.ToString().Trim().Length == 0)
        {
            sb.Clear();
            sb.Append("UNIFUS");
        }
        while (sb.Length < 11) sb.Append(' ');
        return sb.ToString();
    }

    private static uint ChooseDefaultSectorsPerCluster(uint totalSectors, uint sectorSize)
    {
        ulong sizeMb = ((ulong)totalSectors * sectorSize) / (1024UL * 1024UL);
        if (sizeMb <= 260) return 1;        // 512 B (ensures >= 65,525 clusters down to 33 MB)
        if (sizeMb <= 8192) return 8;       // 4 KB (<= 8 GB)
        if (sizeMb <= 16384) return 16;     // 8 KB (<= 16 GB)
        if (sizeMb <= 32768) return 32;     // 16 KB (<= 32 GB)
        return 64;                          // 32 KB (> 32 GB up to 2 TB FAT32)
    }

    private static uint RoundToPowerOfTwo(uint val)
    {
        uint p = 1;
        while (p < val && p < 128) p <<= 1;
        return p;
    }
}

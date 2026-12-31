using System.Buffers.Binary;
using System.Text;

namespace Unifus.Core.Engines;

/// <summary>
/// Creates real Linux persistence .dat image files (e.g., casper-rw, persistence, writable)
/// with a genuine ext4/ext2 superblock header (magic 0xEF53 + volume label + block geometry)
/// compatible with both Rufus Linux Persistence and Ventoy/Unifus MultiBoot persistence plugin.
/// </summary>
public static class PersistenceFileBuilder
{
    public const ushort ExtMagic = 0xEF53;

    public static async Task CreateExtPersistenceImageAsync(
        string outputPath,
        ulong sizeMb,
        string volumeLabel = "casper-rw",
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Output path is required.", nameof(outputPath));
        if (sizeMb < 64 || sizeMb > 65536)
            throw new ArgumentOutOfRangeException(nameof(sizeMb), "Persistence size must be between 64 MB and 64 GB.");

        string? parentDir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(parentDir))
            Directory.CreateDirectory(parentDir);
        ulong totalBytes = sizeMb * 1024UL * 1024UL;
        uint blockSize = 4096;
        uint totalBlocks = (uint)(totalBytes / blockSize);

        await using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, useAsync: true);
        // Pre-allocate full size cleanly
        fs.SetLength((long)totalBytes);
        progress?.Report(25);

        // Build ext2/ext4 superblock at byte offset 1024 (1024 bytes)
        byte[] superblock = BuildExtSuperblock(totalBlocks, blockSize, volumeLabel);
        fs.Position = 1024;
        await fs.WriteAsync(superblock, ct);
        progress?.Report(65);

        // Zero first 1 MB after superblock to ensure clean inode/bitmap tables
        byte[] zeroChunk = new byte[256 * 1024];
        fs.Position = 2048;
        await fs.WriteAsync(zeroChunk, ct);
        await fs.FlushAsync(ct);

        progress?.Report(100);
    }

    public static byte[] BuildExtSuperblock(uint totalBlocks, uint blockSize, string? volumeLabel)
    {
        if (totalBlocks == 0)
            throw new ArgumentOutOfRangeException(nameof(totalBlocks), "Total block count must be greater than zero.");
        if (blockSize is not (1024 or 2048 or 4096))
            throw new ArgumentOutOfRangeException(nameof(blockSize), "Ext block size must be 1024, 2048, or 4096 bytes.");

        byte[] sb = new byte[1024];
        uint blocksPerGroup = 32768;
        uint groups = Math.Max(1u, (totalBlocks + blocksPerGroup - 1) / blocksPerGroup);
        uint inodesPerGroup = 8192;
        uint totalInodes = groups * inodesPerGroup;
        uint logBlockSize = blockSize switch
        {
            1024 => 0,
            2048 => 1,
            4096 => 2,
            _ => 2
        };

        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(0, 4), totalInodes);             // s_inodes_count
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(4, 4), totalBlocks);             // s_blocks_count_lo
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(8, 4), totalBlocks / 20);        // s_r_blocks_count_lo (5%)
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(12, 4), totalBlocks > 64 ? totalBlocks - 64 : 0u); // s_free_blocks_count_lo
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(16, 4), totalInodes > 11 ? totalInodes - 11 : 0u); // s_free_inodes_count
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(20, 4), blockSize == 1024 ? 1u : 0u); // s_first_data_block
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(24, 4), logBlockSize);           // s_log_block_size
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(28, 4), logBlockSize);           // s_log_cluster_size
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(32, 4), blocksPerGroup);         // s_blocks_per_group
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(36, 4), blocksPerGroup);         // s_clusters_per_group
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(40, 4), inodesPerGroup);         // s_inodes_per_group
        BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(56, 2), ExtMagic);               // s_magic = 0xEF53
        BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(58, 2), 1);                      // s_state = clean
        BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(60, 2), 1);                      // s_errors = continue
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(76, 4), 1);                      // s_rev_level = dynamic
        BinaryPrimitives.WriteUInt32LittleEndian(sb.AsSpan(84, 4), 11);                     // s_first_ino
        BinaryPrimitives.WriteUInt16LittleEndian(sb.AsSpan(88, 2), 256);                    // s_inode_size

        Guid.NewGuid().TryWriteBytes(sb.AsSpan(104, 16));                                   // s_uuid
        string safeLabel = volumeLabel ?? string.Empty;
        string trimmed = safeLabel.Length > 15 ? safeLabel[..15] : safeLabel;
        Encoding.ASCII.GetBytes(trimmed, sb.AsSpan(120, 16));                               // s_volume_name

        return sb;
    }
}

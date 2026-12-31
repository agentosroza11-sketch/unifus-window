namespace Unifus.Core.Models;

public enum PartitionScheme
{
    Mbr,
    Gpt,
    HybridMbrGpt
}

public enum TargetSystem
{
    BiosOrUefiCsm,
    UefiNonCsm,
    BiosAndUefiDual
}

public enum FileSystemType
{
    Fat32,
    LargeFat32,
    Ntfs,
    ExFat,
    Udf
}

public enum WriteMode
{
    IsoExtract,
    DdRawImage,
    WindowsToGo,
    MacOsOpenCore,
    FreeDos,
    NonBootable
}

public enum OsFamily
{
    Unknown,
    Windows,
    Linux,
    MacOs,
    Bsd,
    WinPe,
    Utility,
    Dos
}

public enum UnifusOperationStage
{
    Idle,
    Validating,
    LockingDrive,
    WipingPartitions,
    Partitioning,
    Formatting,
    InstallingBootloader,
    ExtractingFiles,
    WritingRawImage,
    ApplyingCustomizations,
    CreatingPersistence,
    SplittingWim,
    Verifying,
    BadBlocksCheck,
    BackingUp,
    Completed,
    Failed,
    Cancelled
}

public enum LogSeverity
{
    Info,
    Success,
    Warning,
    Error
}

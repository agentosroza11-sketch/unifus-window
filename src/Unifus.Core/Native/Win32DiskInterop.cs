using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Unifus.Core.Native;

public static class Win32DiskInterop
{
    public const uint GENERIC_READ = 0x80000000;
    public const uint GENERIC_WRITE = 0x40000000;
    public const uint FILE_SHARE_READ = 0x00000001;
    public const uint FILE_SHARE_WRITE = 0x00000002;
    public const uint OPEN_EXISTING = 3;
    public const uint FILE_FLAG_NO_BUFFERING = 0x20000000;
    public const uint FILE_FLAG_WRITE_THROUGH = 0x80000000;

    public const uint FSCTL_LOCK_VOLUME = 0x00090018;
    public const uint FSCTL_UNLOCK_VOLUME = 0x0009001C;
    public const uint FSCTL_DISMOUNT_VOLUME = 0x00090020;
    public const uint FSCTL_ALLOW_EXTENDED_DASD_IO = 0x00090083;

    public const uint IOCTL_DISK_UPDATE_PROPERTIES = 0x00070140;
    public const uint IOCTL_DISK_DELETE_DRIVE_LAYOUT = 0x0007C100;
    public const uint IOCTL_STORAGE_EJECT_MEDIA = 0x002D4808;
    public const uint IOCTL_DISK_GET_LENGTH_INFO = 0x0007405C;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        IntPtr lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetFilePointerEx(
        SafeFileHandle hFile,
        long liDistanceToMove,
        out long lpNewFilePointer,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool WriteFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ReadFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FlushFileBuffers(SafeFileHandle hFile);

    public static bool IsAdministrator()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static SafeFileHandle OpenPhysicalDrive(int driveNumber, bool writeAccess)
    {
        uint access = writeAccess ? (GENERIC_READ | GENERIC_WRITE) : GENERIC_READ;
        uint flags = writeAccess ? (FILE_FLAG_WRITE_THROUGH | FILE_FLAG_NO_BUFFERING) : 0;
        var handle = CreateFileW(
            $@"\\.\PhysicalDrive{driveNumber}",
            access,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            flags,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"Failed to open PhysicalDrive{driveNumber} (Win32 error {err}). Ensure Unifus is running as Administrator.");
        }

        return handle;
    }

    public static List<SafeFileHandle> LockAndDismountVolumes(IEnumerable<string> driveLetters)
    {
        var lockedHandles = new List<SafeFileHandle>();
        foreach (string rawLetter in driveLetters)
        {
            string letter = rawLetter.TrimEnd('\\', ':');
            if (string.IsNullOrWhiteSpace(letter)) continue;

            var handle = CreateFileW(
                $@"\\.\{letter}:",
                GENERIC_READ | GENERIC_WRITE,
                FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero,
                OPEN_EXISTING,
                0,
                IntPtr.Zero);

            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }

            // Retry locking up to 5 times in case Windows Explorer / Defender briefly holds a handle
            for (int i = 0; i < 5; i++)
            {
                if (DeviceIoControl(handle, FSCTL_LOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
                    break;
                Thread.Sleep(200);
            }

            DeviceIoControl(handle, FSCTL_DISMOUNT_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);

            // Hold handle until flashing completes so Windows cannot re-mount the volume prematurely
            lockedHandles.Add(handle);
        }
        return lockedHandles;
    }

    public static void ReleaseVolumeHandles(IEnumerable<SafeFileHandle> handles)
    {
        foreach (var h in handles)
        {
            if (h is { IsInvalid: false, IsClosed: false })
            {
                DeviceIoControl(h, FSCTL_UNLOCK_VOLUME, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
                h.Dispose();
            }
        }
    }

    public static void RefreshDiskProperties(SafeFileHandle physicalDriveHandle)
    {
        DeviceIoControl(physicalDriveHandle, IOCTL_DISK_UPDATE_PROPERTIES, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    public static void WriteSectors(SafeFileHandle handle, ulong startLba, byte[] data, uint sectorSize = 512)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (sectorSize < 512 || (sectorSize & (sectorSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be a power of 2 >= 512.");
        if (data.Length == 0) return;
        if (data.Length % sectorSize != 0)
            throw new ArgumentException($"Buffer length {data.Length} must be a multiple of sector size {sectorSize}.");

        long byteOffset = (long)(startLba * sectorSize);
        if (!SetFilePointerEx(handle, byteOffset, out _, 0))
            throw new IOException($"SetFilePointerEx failed at LBA {startLba} (Win32 error {Marshal.GetLastWin32Error()}).");

        if (!WriteFile(handle, data, (uint)data.Length, out uint written, IntPtr.Zero) || written != data.Length)
            throw new IOException($"WriteFile failed at LBA {startLba} (Win32 error {Marshal.GetLastWin32Error()}).");
    }

    public static byte[] ReadSectors(SafeFileHandle handle, ulong startLba, uint sectorCount, uint sectorSize = 512)
    {
        if (sectorSize < 512 || (sectorSize & (sectorSize - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(sectorSize), "Sector size must be a power of 2 >= 512.");
        if (sectorCount == 0) return [];

        uint totalBytes = checked(sectorCount * sectorSize);
        byte[] buffer = new byte[totalBytes];
        long byteOffset = (long)(startLba * sectorSize);
        if (!SetFilePointerEx(handle, byteOffset, out _, 0))
            throw new IOException($"SetFilePointerEx failed at LBA {startLba} (Win32 error {Marshal.GetLastWin32Error()}).");

        if (!ReadFile(handle, buffer, totalBytes, out uint read, IntPtr.Zero))
            throw new IOException($"ReadFile failed at LBA {startLba} (Win32 error {Marshal.GetLastWin32Error()}).");

        if (read < totalBytes)
            Array.Resize(ref buffer, (int)read);

        return buffer;
    }
}

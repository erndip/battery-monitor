using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace BatteryMonitor.Core;

/// <summary>
/// Reads batteries straight from the battery class driver via DeviceIoControl.
/// Far cheaper than WMI, so it is fine at 1-second polling. Handles are kept open
/// between polls and re-enumerated if a battery disappears or its tag changes.
/// Multiple batteries are combined the way Windows does: capacities and rates summed.
/// </summary>
public sealed class IoctlBatteryReader : IBatteryReader
{
    public string SourceName => "Battery driver (IOCTL)";

    private List<Battery>? _batteries;

    public BatteryReading? Read()
    {
        _batteries ??= Enumerate();
        if (_batteries.Count == 0) return null;

        var parts = new List<(BATTERY_STATUS Status, BATTERY_INFORMATION Info, Battery Battery)>();
        foreach (var b in _batteries)
        {
            if (!b.TryRead(out var batteryStatus, out var batteryInfo))
            {
                // Battery removed or tag changed: rebuild the list on the next poll.
                Reset();
                return null;
            }
            parts.Add((batteryStatus, batteryInfo, b));
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        int remaining = 0, full = 0, design = 0, rate = 0, cycles = 0;
        bool rateKnown = false, cyclesKnown = false;
        var voltages = new List<int>();
        PowerFlags flags = PowerFlags.None;
        int? temp = null;

        foreach (var (s, i, b) in parts)
        {
            if (s.Capacity != BATTERY_UNKNOWN_CAPACITY) remaining += (int)s.Capacity;
            full += (int)i.FullChargedCapacity;
            design += (int)i.DesignedCapacity;
            if (s.Rate != BATTERY_UNKNOWN_RATE) { rate += s.Rate; rateKnown = true; }
            if (s.Voltage != BATTERY_UNKNOWN_VOLTAGE) voltages.Add((int)s.Voltage);
            if (i.CycleCount > 0) { cycles += (int)i.CycleCount; cyclesKnown = true; }
            flags |= (PowerFlags)(s.PowerState & 0x0F);
            if (b.ReadTemperatureDeciC() is { } t) temp = temp is null ? t : Math.Max(temp.Value, t);
        }

        int? runtime = parts.Count == 1 ? parts[0].Battery.ReadEstimatedTimeSec() : null;
        if ((flags & PowerFlags.AcOnline) != 0) runtime = null;

        var first = parts[0];
        var sample = new Sample(now, remaining, full, rateKnown ? rate : null,
            voltages.Count > 0 ? (int)voltages.Average() : null, flags, runtime, temp);
        var info = new BatteryInfo(design, full, cyclesKnown ? cycles : null,
            DecodeChemistry(first.Info.Chemistry), first.Battery.Manufacturer, first.Battery.DeviceName);
        return new BatteryReading(sample, info);
    }

    private void Reset()
    {
        if (_batteries is null) return;
        foreach (var b in _batteries) b.Dispose();
        _batteries = null;
    }

    public void Dispose() => Reset();

    private static string? DecodeChemistry(uint raw)
    {
        var s = Encoding.ASCII.GetString(BitConverter.GetBytes(raw)).TrimEnd('\0', ' ');
        return s.Length == 0 ? null : s;
    }

    private static List<Battery> Enumerate()
    {
        var result = new List<Battery>();
        var guid = GUID_DEVCLASS_BATTERY;
        IntPtr devInfo = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (devInfo == INVALID_HANDLE_VALUE) throw new Win32Exception();
        try
        {
            for (uint index = 0; index < 8; index++)
            {
                var did = new SP_DEVICE_INTERFACE_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
                if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref guid, index, ref did)) break;

                // The sizing call is expected to fail with ERROR_INSUFFICIENT_BUFFER. Anything else,
                // or a size that can't hold the 4-byte header plus a path, means the size is not
                // trustworthy and writing the header below would overrun the allocation.
                if (SetupDiGetDeviceInterfaceDetail(devInfo, ref did, IntPtr.Zero, 0, out uint size, IntPtr.Zero)
                    || Marshal.GetLastWin32Error() != ERROR_INSUFFICIENT_BUFFER
                    || size < DetailHeaderBytes + 2 || size > MaxDetailBytes)
                    continue;

                IntPtr detail = Marshal.AllocHGlobal((int)size);
                try
                {
                    // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA_W: 8 on 64-bit, 6 on 32-bit.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(devInfo, ref did, detail, size, out _, IntPtr.Zero)) continue;
                    // Read at most what was allocated rather than trusting a terminating null.
                    string path = Marshal.PtrToStringUni(detail + DetailHeaderBytes, (int)(size - DetailHeaderBytes) / 2);
                    int nul = path.IndexOf('\0');
                    if (nul >= 0) path = path[..nul];
                    if (path.Length > 0 && Battery.TryOpen(path) is { } battery) result.Add(battery);
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
        return result;
    }

    private sealed class Battery : IDisposable
    {
        private readonly SafeFileHandle _handle;
        private readonly uint _tag;
        public string? DeviceName { get; }
        public string? Manufacturer { get; }

        private Battery(SafeFileHandle handle, uint tag)
        {
            _handle = handle;
            _tag = tag;
            DeviceName = ReadString(BatteryQueryInformationLevel.BatteryDeviceName);
            Manufacturer = ReadString(BatteryQueryInformationLevel.BatteryManufactureName);
        }

        public static Battery? TryOpen(string path)
        {
            var handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                IntPtr.Zero, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, IntPtr.Zero);
            if (handle.IsInvalid) return null;

            uint timeout = 0;
            if (!DeviceIoControl(handle, IOCTL_BATTERY_QUERY_TAG, ref timeout, 4, out uint tag, 4, out _, IntPtr.Zero) || tag == 0)
            {
                handle.Dispose();
                return null;
            }
            return new Battery(handle, tag);
        }

        public bool TryRead(out BATTERY_STATUS status, out BATTERY_INFORMATION info)
        {
            status = default;
            var q = new BATTERY_QUERY_INFORMATION { BatteryTag = _tag, InformationLevel = BatteryQueryInformationLevel.BatteryInformation };
            if (!DeviceIoControl(_handle, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf(q),
                    out info, Marshal.SizeOf<BATTERY_INFORMATION>(), out _, IntPtr.Zero))
                return false;

            var wait = new BATTERY_WAIT_STATUS { BatteryTag = _tag };
            return DeviceIoControl(_handle, IOCTL_BATTERY_QUERY_STATUS, ref wait, Marshal.SizeOf(wait),
                out status, Marshal.SizeOf<BATTERY_STATUS>(), out _, IntPtr.Zero);
        }

        public int? ReadTemperatureDeciC()
        {
            // Reported in tenths of a kelvin; most laptops don't support it.
            return ReadUInt(BatteryQueryInformationLevel.BatteryTemperature) is { } k and > 0
                ? (int)Math.Round(k - 2731.5)
                : null;
        }

        public int? ReadEstimatedTimeSec()
        {
            return ReadUInt(BatteryQueryInformationLevel.BatteryEstimatedTime) is { } s and not BATTERY_UNKNOWN_TIME
                ? (int)s
                : null;
        }

        private uint? ReadUInt(BatteryQueryInformationLevel level)
        {
            var q = new BATTERY_QUERY_INFORMATION { BatteryTag = _tag, InformationLevel = level };
            return DeviceIoControl(_handle, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf(q),
                out uint value, 4, out _, IntPtr.Zero) ? value : null;
        }

        private string? ReadString(BatteryQueryInformationLevel level)
        {
            var q = new BATTERY_QUERY_INFORMATION { BatteryTag = _tag, InformationLevel = level };
            var buffer = new byte[512];
            if (!DeviceIoControl(_handle, IOCTL_BATTERY_QUERY_INFORMATION, ref q, Marshal.SizeOf(q),
                    buffer, buffer.Length, out int returned, IntPtr.Zero))
                return null;
            var s = Encoding.Unicode.GetString(buffer, 0, returned).TrimEnd('\0', ' ');
            return s.Length == 0 ? null : s;
        }

        public void Dispose() => _handle.Dispose();
    }

    #region Native

    private static readonly Guid GUID_DEVCLASS_BATTERY = new("72631e54-78a4-11d0-bcf7-00aa00b7b32a");
    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private const uint DIGCF_PRESENT = 0x2, DIGCF_DEVICEINTERFACE = 0x10;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;
    private const int DetailHeaderBytes = 4;       // SP_DEVICE_INTERFACE_DETAIL_DATA_W.cbSize
    private const uint MaxDetailBytes = 64 * 1024; // device paths are far shorter; reject nonsense
    private const uint GENERIC_READ = 0x80000000, GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 1, FILE_SHARE_WRITE = 2, OPEN_EXISTING = 3, FILE_ATTRIBUTE_NORMAL = 0x80;
    private const uint IOCTL_BATTERY_QUERY_TAG = 0x294040;
    private const uint IOCTL_BATTERY_QUERY_INFORMATION = 0x294044;
    private const uint IOCTL_BATTERY_QUERY_STATUS = 0x29404C;
    private const uint BATTERY_UNKNOWN_CAPACITY = 0xFFFFFFFF;
    private const uint BATTERY_UNKNOWN_VOLTAGE = 0xFFFFFFFF;
    private const uint BATTERY_UNKNOWN_TIME = 0xFFFFFFFF;
    private const int BATTERY_UNKNOWN_RATE = unchecked((int)0x80000000);

    private enum BatteryQueryInformationLevel
    {
        BatteryInformation = 0,
        BatteryGranularityInformation = 1,
        BatteryTemperature = 2,
        BatteryEstimatedTime = 3,
        BatteryDeviceName = 4,
        BatteryManufactureDate = 5,
        BatteryManufactureName = 6,
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_QUERY_INFORMATION
    {
        public uint BatteryTag;
        public BatteryQueryInformationLevel InformationLevel;
        public int AtRate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_INFORMATION
    {
        public uint Capabilities;
        public byte Technology;
        public byte Reserved0, Reserved1, Reserved2;
        public uint Chemistry;
        public uint DesignedCapacity;
        public uint FullChargedCapacity;
        public uint DefaultAlert1;
        public uint DefaultAlert2;
        public uint CriticalBias;
        public uint CycleCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_WAIT_STATUS
    {
        public uint BatteryTag;
        public uint Timeout;
        public uint PowerState;
        public uint LowCapacity;
        public uint HighCapacity;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BATTERY_STATUS
    {
        public uint PowerState;
        public uint Capacity;
        public uint Voltage;
        public int Rate;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr devInfo, IntPtr devInfoData, ref Guid interfaceClassGuid,
        uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr devInfo, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr detail, uint detailSize, out uint requiredSize, IntPtr devInfoData);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfo);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string fileName, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref uint inBuf, int inSize,
        out uint outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BATTERY_QUERY_INFORMATION inBuf, int inSize,
        out uint outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BATTERY_QUERY_INFORMATION inBuf, int inSize,
        out BATTERY_INFORMATION outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BATTERY_QUERY_INFORMATION inBuf, int inSize,
        byte[] outBuf, int outSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle h, uint code, ref BATTERY_WAIT_STATUS inBuf, int inSize,
        out BATTERY_STATUS outBuf, int outSize, out int returned, IntPtr overlapped);

    #endregion
}

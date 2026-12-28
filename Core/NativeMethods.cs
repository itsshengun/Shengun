using System.Runtime.InteropServices;

namespace Shengun.Core;

internal static partial class NativeMethods
{
    private const uint VirtualizationFirmwareEnabled = 21;

    public static bool IsVirtualizationEnabled() => IsProcessorFeaturePresent(VirtualizationFirmwareEnabled);

    public static bool TryReadGamepad(uint slot, out GamepadState state)
    {
        var connected = XInputGetState(slot, out var report) == 0;
        state = report.State;
        return connected;
    }

    [LibraryImport("xinput1_4.dll")]
    private static partial uint XInputGetState(uint slot, out GamepadReport report);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsProcessorFeaturePresent(uint feature);

    [StructLayout(LayoutKind.Sequential)]
    private struct GamepadReport
    {
        public uint Packet;
        public GamepadState State;
    }
}

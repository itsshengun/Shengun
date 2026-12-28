using System.Runtime.InteropServices;

namespace Shengun.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct GamepadState(
    ushort Buttons,
    byte LeftTrigger,
    byte RightTrigger,
    short LeftX,
    short LeftY,
    short RightX,
    short RightY)
{
    private const int KeyEvent = 1;
    private const int AxisEvent = 3;

    private static readonly (int Mask, int Code)[] Keys =
    [
        (0x1000, 304), (0x2000, 305), (0x4000, 307), (0x8000, 308), (0x0100, 310), (0x0200, 311),
        (0x0020, 314), (0x0010, 315), (0x0040, 317), (0x0080, 318),
    ];

    internal static string Register { get; } =
        $$"""{"id":1,"command":"register","name":"Shengun Gamepad","vid":1118,"pid":654,"bus":"usb","configuration":[{"type":100,"data":[{{KeyEvent}},{{AxisEvent}}]},{"type":101,"data":[{{string.Join(',', Keys.Select(key => key.Code))}}]},{"type":103,"data":[0,1,2,3,4,5,16,17]}],"abs_info":[{{Stick(0)}},{{Stick(1)}},{{Stick(3)}},{{Stick(4)}},{{Axis(2, 0, 255, 0)}},{{Axis(5, 0, 255, 0)}},{{Axis(16, -1, 1, 0)}},{{Axis(17, -1, 1, 0)}}]}""";

    public static GamepadState? Read()
    {
        for (uint slot = 0; slot < 4; slot++)
            if (NativeMethods.TryReadGamepad(slot, out var state))
                return state;
        return null;
    }

    internal string Inject(GamepadState last)
    {
        var before = last.Events().ToHashSet();
        var changed = Events().Where(change => !before.Contains(change)).Select(change => $"{change.Type},{change.Code},{change.Value}");
        return $$"""{"id":1,"command":"inject","events":[{{string.Join(',', changed)}},0,0,0]}""";
    }

    private IEnumerable<(int Type, int Code, int Value)> Events()
    {
        foreach (var (mask, code) in Keys) yield return (KeyEvent, code, Pressed(mask));
        yield return (AxisEvent, 0, LeftX);
        yield return (AxisEvent, 1, ~LeftY);
        yield return (AxisEvent, 3, RightX);
        yield return (AxisEvent, 4, ~RightY);
        yield return (AxisEvent, 2, LeftTrigger);
        yield return (AxisEvent, 5, RightTrigger);
        yield return (AxisEvent, 16, Pressed(8) - Pressed(4));
        yield return (AxisEvent, 17, Pressed(2) - Pressed(1));
    }

    private int Pressed(int mask) => (Buttons & mask) == 0 ? 0 : 1;

    private static string Stick(int code) => Axis(code, short.MinValue, short.MaxValue, 4096);

    private static string Axis(int code, int minimum, int maximum, int flat) =>
        $$$"""{"code":{{{code}}},"info":{"value":0,"minimum":{{{minimum}}},"maximum":{{{maximum}}},"fuzz":0,"flat":{{{flat}}},"resolution":0}}""";
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Shengun.Core;

public sealed record PhoneStatus(bool BarVisible, bool ShadeOpen, bool Locked, string Clock, int Battery, bool Airplane, int Signal, bool Wifi, int Rotation, bool Vpn)
{
    internal const string WatchScript =
        "i=0; while echo '#'; do " +
        "[ $((i++ % 10)) = 0 ] && slow=$(" +
        "cmd statusbar send-disable-flag clock system-icons notification-icons >/dev/null; " +
        "dumpsys battery | grep ' level:'; " +
        "dumpsys telephony.registry | grep -m1 mSignalStrength= | grep -oE ' level ?= ?[0-9]'; " +
        "echo wifi=$(settings get global wifi_on); " +
        "echo airplane=$(settings get global airplane_mode_on); " +
        "echo hours=$(settings get system time_12_24); " +
        "echo locale=$(getprop persist.sys.locale) $(getprop ro.product.locale)); " +
        "echo \"$slow\"; date +now=%H:%M; ip -o link | grep -q tun0 && echo vpn=1; " +
        "dumpsys window displays | grep -E 'type=statusBars|mCurrentFocus|isKeyguardShowing|mAwake=|mCurrentRotation='; " +
        "read -t 0.5 _; [ $? -gt 1 ] || break; done 2>/dev/null";

    internal static PhoneStatus Parse(string report, int screenWidth)
    {
        var bar = Regex.Match(report, @"type=statusBars frame=\[0,0\]\[(\d+),\d+\] visible=true");
        return new PhoneStatus(
            bar.Success && int.Parse(bar.Groups[1].Value) == screenWidth && report.Contains("mAwake=true"),
            Regex.IsMatch(report, "mCurrentFocus=.*NotificationShade"),
            report.Contains("isKeyguardShowing=true"),
            FormatClock(Find(report, @"now=(\S+)"), Find(report, @"hours=(\d+)"), Find(report, @"locale= *(\S+)")),
            int.TryParse(Find(report, @" level: (\d+)"), out var battery) ? battery : 100,
            Find(report, @"airplane=(\d)") == "1",
            Regex.Matches(report, @" level ?= ?(\d)").Select(level => int.Parse(level.Groups[1].Value)).DefaultIfEmpty().Max(),
            Find(report, @"wifi=(\d)") is not ("0" or ""),
            int.TryParse(Find(report, @"mCurrentRotation=ROTATION_(\d+)"), out var rotation) ? rotation : 0,
            report.Contains("vpn=1"));
    }

    private static string FormatClock(string now, string hours, string locale)
    {
        if (!TimeOnly.TryParseExact(now, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)) return "";
        var wholeDay = hours == "24" || (hours != "12" && CultureInfo.GetCultureInfo(locale).DateTimeFormat.ShortTimePattern.Contains('H'));
        return time.ToString(wholeDay ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture);
    }

    private static string Find(string report, string pattern) => Regex.Match(report, pattern).Groups[1].Value;
}

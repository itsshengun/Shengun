using System.Text;

namespace Shengun.Core;

internal readonly record struct Stroke(int Code, bool Shift, bool Alt);

internal static class Accents
{
    private const int FirstCode = 2;
    private const string Plain = "1234567890-=\0\tqwertyuiop[]\n\0asdfghjkl;'`\0\\zxcvbnm,./\0\0\0 ";
    private const string Shifted = "!@#$%^&*()_+\0\0QWERTYUIOP{}\0\0ASDFGHJKL:\"~\0|ZXCVBNM<>?";

    private static readonly Dictionary<char, int> Direct = new()
    {
        ['ç'] = 51, ['æ'] = 44, ['å'] = 17, ['ø'] = 38, ['ß'] = 31, ['€'] = 6,
    };

    private static readonly Dictionary<char, Stroke> Marks = new()
    {
        ['\u0301'] = new Stroke(40, false, true),
        ['\u0302'] = new Stroke(7, true, true),
        ['\u0308'] = new Stroke(40, true, true),
    };

    public static Stroke[] Find(char letter)
    {
        if (Plain.IndexOf(letter) is >= 0 and var plain) return [new Stroke(plain + FirstCode, false, false)];
        if (Shifted.IndexOf(letter) is >= 0 and var shifted) return [new Stroke(shifted + FirstCode, true, false)];

        var lower = char.ToLowerInvariant(letter);
        var upper = lower != letter;
        if (Direct.TryGetValue(lower, out var direct)) return [new Stroke(direct, upper, true)];

        var parts = lower.ToString().Normalize(NormalizationForm.FormD);
        return parts.Length == 2 && Marks.TryGetValue(parts[1], out var mark)
            ? [mark, new Stroke(Plain.IndexOf(parts[0]) + FirstCode, upper, false)]
            : [];
    }
}

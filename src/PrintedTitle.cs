using System.Text;

namespace VTrack;

// Generate alternatives from the official spelling, never from arbitrary OCR input.
// Only the problematic positions may change. Keep the rest of the title intact.
internal static class PrintedTitle
{
    internal static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    static string[] Alternatives(char c) => c switch
    {
        // I, L and 1 share a shape, so one option covers all three.
        '|' or '/' or '!' => ["1"],
        '섈' => ["샐"],
        '킵' => ["컵","캡"],
        'Ə' => ["Θ","E","Э",""], // ∂ is removed by Catalog.Key
        'Ø' => ["O","0",""],
        'Δ' => ["A",""],
        '$' => ["S"],
        '&' => ["AND"],
        '☆' => ["O","X","A"],
        '+' => ["T"],
        '#' => ["H"],
        '%' => ["O"],
        >= 'À' and <= 'ž' => [Catalog.Key(c.ToString().Normalize(NormalizationForm.FormD)[0].ToString())],
        _ => []
    };

    // Index the shape once instead of expanding every combination in e.g. 2011 or AD2222.
    // Only used for OCR, never to resolve a search, an archive name or a score.
    internal static string Shape(string key) => string.Create(key.Length, key, static (span, text) =>
    {
        for (int i = 0; i < text.Length; i++)
            span[i] = text[i] switch
            {
                '0' => 'O',
                '1' or 'L' => 'I',
                '2' => 'Z',
                '3' => 'E',
                '4' => 'A',
                '5' => 'S',
                '6' or '9' or 'Q' => 'G',
                '7' => 'T',
                '8' => 'B',
                _ => text[i]
            };
    });

    internal static bool Compatible(string source, string read)
    {
        if (source.Length != read.Length) return false;
        // Shape groups 6/G and 9/g/q together. Never turn one digit into
        // another or accept other transitive substitutions such as Q for G.
        int letterChanges = 0;
        for (int i = 0; i < source.Length; i++)
        {
            char a = source[i], b = read[i];
            if (a == b) continue;
            if (a is '6' or '9' or 'Q' or 'G' &&
                (a,b) is not (('6' or '9','G') or ('G','6' or '9') or ('9','Q') or ('Q','9'))) return false;
            if (!char.IsAsciiDigit(a) && ++letterChanges > 2) return false;
        }
        return true;
    }

    internal static IEnumerable<string> Keys(string title)
    {
        string spelling = title.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        string canonical = Catalog.Key(spelling);
        if (canonical.Length is < 4 or > 110) yield break;
        if (spelling.Any(IsHan))
        {
            var latin = new string(canonical.Where(c => !IsHan(c)).ToArray());
            if (latin.Length >= 5) yield return latin;
            yield break;
        }
        // Cap expansion even for a future title containing many repeated symbols.
        var keys = new HashSet<string> { "" };
        int start = 0;
        for (int i = 0; i < spelling.Length; i++)
        {
            var choices = Alternatives(spelling[i]);
            if (choices.Length == 0) continue;
            var prefix = Catalog.Key(spelling[start..i]);
            var original = Catalog.Key(spelling[i].ToString());
            keys = keys.SelectMany(k => choices.Append(original).Select(c => k + prefix + c)).ToHashSet();
            if (keys.Count > 64) yield break;
            start = i + 1;
        }
        if (start == 0) yield break;
        var suffix = Catalog.Key(spelling[start..]);
        foreach (var key in keys)
            if (key.Length + suffix.Length >= Math.Max(5,canonical.Length-1) && key + suffix != canonical) yield return key + suffix;
    }
}

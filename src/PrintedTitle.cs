using System.Text;

namespace VTrack;

// Generate alternatives from the official spelling, never from arbitrary OCR input.
// Only the problematic positions may change. Keep the rest of the title intact.
internal static class PrintedTitle
{
    internal static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    static string[] Alternatives(char c) => c switch
    {
        '|' => ["I","L","1"],
        '/' or '!' => ["I","1","L"],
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

    internal static IEnumerable<string> Keys(string title)
    {
        string spelling = title.Normalize(NormalizationForm.FormKC).ToUpperInvariant();
        string canonical = Catalog.Key(spelling);
        if (canonical.Length < 5 || canonical.Length > 110) yield break;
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
            if (keys.Count > 128) yield break;
            start = i + 1;
        }
        if (start == 0) yield break;
        var suffix = Catalog.Key(spelling[start..]);
        foreach (var key in keys)
            if (key.Length + suffix.Length >= Math.Max(5,canonical.Length-1) && key + suffix != canonical) yield return key + suffix;
    }
}

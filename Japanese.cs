using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Teleprompt;

/// <summary>
/// Lets a romaji script follow Japanese speech. The recognizer returns kanji/kana; the Japanese IME
/// gives its reading in hiragana, which is converted to romaji. Both sides are then split into
/// syllables with spelling differences normalized (ō/ou/oo, si/shi, particle は = wa, …), so word
/// spacing and romanization style in the script don't matter.
/// </summary>
public static partial class Romaji
{
    /// <summary>Should this script be matched as romaji (Japanese speech, script mostly Latin letters)?</summary>
    public static bool IsRomajiScript(string script, string? speechLanguage)
    {
        if (speechLanguage is null || !speechLanguage.StartsWith("ja", StringComparison.OrdinalIgnoreCase)) return false;
        int latin = 0, cjk = 0;
        foreach (char c in script)
        {
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' || c is >= 'À' and <= 'ɏ') latin++;
            else if (c >= '぀' && c <= '鿿') cjk++;
        }
        return latin > cjk * 4;
    }

    /// <summary>Tokens for a romaji script word.</summary>
    public static List<string> ScriptSyllables(string romaji) => Syllables(romaji);

    /// <summary>Tokens for recognized Japanese text (kanji, kana, or Latin).</summary>
    public static List<string> SpokenSyllables(string japanese) =>
        Syllables(FromKana(JapaneseReading.ToHiragana(japanese) ?? japanese));

    // ───────────────────────────── kana → romaji ─────────────────────────────

    static readonly Dictionary<string, string> Kana = BuildKanaTable();

    public static string FromKana(string text)
    {
        // Katakana → hiragana so one table covers both.
        var sb = new StringBuilder(text.Length);
        foreach (char c in text) sb.Append(c is >= 'ァ' and <= 'ヶ' ? (char)(c - 0x60) : c);
        string s = sb.ToString();

        var outp = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == 'っ') { outp.Append('q'); continue; }   // small tsu: geminate marker
            if (c == 'ー') continue;                          // long vowel mark: lengths are collapsed anyway
            if (c == 'ん')
            {
                bool beforeVowel = i + 1 < s.Length && "あいうえおやゆよ".Contains(s[i + 1]);
                outp.Append(beforeVowel ? "n'" : "n");
                continue;
            }
            if (i + 1 < s.Length && Kana.TryGetValue(s.Substring(i, 2), out var pair)) { outp.Append(pair); i++; continue; }
            if (Kana.TryGetValue(c.ToString(), out var single)) { outp.Append(single); continue; }
            outp.Append(char.IsLetterOrDigit(c) && c < '　' ? c : ' ');
        }
        return outp.ToString();
    }

    // ───────────────────────────── romaji → syllables ─────────────────────────────

    static readonly Dictionary<string, string> Kunrei = new()
    {
        ["si"] = "shi", ["ti"] = "chi", ["tu"] = "tsu", ["hu"] = "fu", ["zi"] = "ji", ["di"] = "ji", ["du"] = "zu",
        ["sya"] = "sha", ["syu"] = "shu", ["syo"] = "sho", ["tya"] = "cha", ["tyu"] = "chu", ["tyo"] = "cho",
        ["zya"] = "ja", ["zyu"] = "ju", ["zyo"] = "jo", ["jya"] = "ja", ["jyu"] = "ju", ["jyo"] = "jo",
        ["wo"] = "o", // を
    };

    public static List<string> Syllables(string text)
    {
        var sb = new StringBuilder();
        foreach (char raw in text.Normalize(NormalizationForm.FormD))
        {
            if (char.GetUnicodeCategory(raw) == System.Globalization.UnicodeCategory.NonSpacingMark) continue; // ō → o
            sb.Append(char.ToLowerInvariant(raw));
        }
        // n' (or ん before a vowel) is a syllable of its own: "N". Then drop everything but letters.
        string s = sb.ToString().Replace("n'", "N").Replace("n’", "N");
        s = NonLetters().Replace(s, " ");
        s = MBeforeLabial().Replace(s, "n"); // shimbun → shinbun (Hepburn variant)
        s = s.Replace("tch", "qch").Replace("cch", "qch");
        s = Geminate().Replace(s, "q$1");
        // Collapse long vowels: kō / kou / koo → ko, kyū / kyuu → kyu, okaasan → okasan
        s = s.Replace("ou", "o").Replace("oo", "o").Replace("uu", "u").Replace("aa", "a").Replace("ii", "i").Replace("ee", "e");

        var tokens = new List<string>();
        foreach (Match m in Syllable().Matches(s))
        {
            var t = m.Value;
            tokens.Add(Kunrei.TryGetValue(t, out var h) ? h : t);
        }
        return tokens;
    }

    [GeneratedRegex(@"[^a-zN ]+")] private static partial Regex NonLetters();
    [GeneratedRegex(@"m(?=[bp])")] private static partial Regex MBeforeLabial();
    [GeneratedRegex(@"([bcdfghjkprstvwz])\1")] private static partial Regex Geminate();
    [GeneratedRegex(@"q|N|n(?![aeiouy])|[^aeiou\sqN]*[aeiou]|[^aeiou\sqN]+")] private static partial Regex Syllable();

    static Dictionary<string, string> BuildKanaTable()
    {
        var t = new Dictionary<string, string>();
        void Row(string kana, params string[] romaji) { for (int i = 0; i < kana.Length; i++) t[kana[i].ToString()] = romaji[i]; }
        Row("あいうえお", "a", "i", "u", "e", "o");
        Row("かきくけこ", "ka", "ki", "ku", "ke", "ko");
        Row("がぎぐげご", "ga", "gi", "gu", "ge", "go");
        Row("さしすせそ", "sa", "shi", "su", "se", "so");
        Row("ざじずぜぞ", "za", "ji", "zu", "ze", "zo");
        Row("たちつてと", "ta", "chi", "tsu", "te", "to");
        Row("だぢづでど", "da", "ji", "zu", "de", "do");
        Row("なにぬねの", "na", "ni", "nu", "ne", "no");
        Row("はひふへほ", "ha", "hi", "fu", "he", "ho");
        Row("ばびぶべぼ", "ba", "bi", "bu", "be", "bo");
        Row("ぱぴぷぺぽ", "pa", "pi", "pu", "pe", "po");
        Row("まみむめも", "ma", "mi", "mu", "me", "mo");
        Row("やゆよ", "ya", "yu", "yo");
        Row("らりるれろ", "ra", "ri", "ru", "re", "ro");
        Row("わゐゑを", "wa", "i", "e", "o");
        Row("ぁぃぅぇぉゃゅょゎ", "a", "i", "u", "e", "o", "ya", "yu", "yo", "wa");
        t["ゔ"] = "vu";

        // Contracted sounds: き+ゃ → kya, し+ゃ → sha, ち+ゃ → cha, じ+ゃ → ja …
        foreach (var (k, stem) in new[] { ("き", "k"), ("ぎ", "g"), ("に", "n"), ("ひ", "h"), ("び", "b"), ("ぴ", "p"), ("み", "m"), ("り", "r") })
        {
            t[k + "ゃ"] = stem + "ya"; t[k + "ゅ"] = stem + "yu"; t[k + "ょ"] = stem + "yo";
        }
        foreach (var (k, stem) in new[] { ("し", "sh"), ("ち", "ch"), ("じ", "j"), ("ぢ", "j") })
        {
            t[k + "ゃ"] = stem + "a"; t[k + "ゅ"] = stem + "u"; t[k + "ょ"] = stem + "o"; t[k + "ぇ"] = stem + "e";
        }
        // Loanword sounds (written in katakana, converted to hiragana above)
        t["ふぁ"] = "fa"; t["ふぃ"] = "fi"; t["ふぇ"] = "fe"; t["ふぉ"] = "fo";
        t["てぃ"] = "ti"; t["でぃ"] = "di"; t["とぅ"] = "tu"; t["どぅ"] = "du";
        t["うぃ"] = "wi"; t["うぇ"] = "we"; t["うぉ"] = "wo";
        t["ゔぁ"] = "va"; t["ゔぃ"] = "vi"; t["ゔぇ"] = "ve"; t["ゔぉ"] = "vo";
        return t;
    }
}

/// <summary>Readings of Japanese text via the Microsoft Japanese IME (installed with the Japanese language).</summary>
public static class JapaneseReading
{
    [ComImport, Guid("019F7152-E6DB-11d0-83C3-00C04FDDB82E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFELanguage
    {
        [PreserveSig] int Open();
        [PreserveSig] int Close();
        [PreserveSig] int GetJMorphResult(uint dwRequest, uint dwCMode, int cwchInput, [MarshalAs(UnmanagedType.LPWStr)] string pwchInput, IntPtr pfCInfo, out IntPtr ppResult);
        [PreserveSig] int GetConversionModeCaps(ref uint pdwCaps);
        [PreserveSig] int GetPhonetic([MarshalAs(UnmanagedType.BStr)] string str, int start, int length, [MarshalAs(UnmanagedType.BStr)] out string result);
    }

    // The IME object is apartment-threaded: create and use it on one STA thread (the UI thread).
    [ThreadStatic] static IFELanguage? _ime;
    [ThreadStatic] static bool _failed;

    public static bool IsAvailable => ToHiragana("日本") is not null;

    [ThreadStatic] static Dictionary<string, string>? _cache;
    const int MaxChunk = 60; // the IME fails outright on long input (~100+ characters)

    /// <summary>Hiragana reading, or null if the Japanese IME isn't available.</summary>
    public static string? ToHiragana(string text)
    {
        if (_failed) return null;
        if (string.IsNullOrWhiteSpace(text)) return text;
        if (text.Length <= MaxChunk) return ReadChunk(text);

        // Read long text in pieces, split at spaces (the recognizer separates words) or punctuation.
        var sb = new StringBuilder();
        int start = 0;
        while (start < text.Length)
        {
            int end = Math.Min(text.Length, start + MaxChunk);
            if (end < text.Length)
            {
                int cut = text.LastIndexOfAny([' ', '　', '、', '。', ',', '.', '!', '?', '！', '？'], end - 1, end - start);
                if (cut > start) end = cut + 1;
            }
            var reading = ReadChunk(text[start..end]);
            if (reading is null) return null;
            sb.Append(reading);
            start = end;
        }
        return sb.ToString();
    }

    static string? ReadChunk(string text)
    {
        _cache ??= [];
        if (_cache.TryGetValue(text, out var cached)) return cached;
        try
        {
            if (_ime is null)
            {
                var type = Type.GetTypeFromProgID("MSIME.Japan");
                if (type is null || Activator.CreateInstance(type) is not IFELanguage ime || ime.Open() != 0)
                {
                    _failed = true;
                    return null;
                }
                _ime = ime;
            }
            // The live transcript is re-read on every update; earlier chunks repeat, so cache them.
            var reading = _ime.GetPhonetic(text, 1, -1, out var r) == 0 ? r : text;
            if (_cache.Count > 2000) _cache.Clear();
            _cache[text] = reading;
            return reading;
        }
        catch
        {
            _failed = true;
            return null;
        }
    }
}

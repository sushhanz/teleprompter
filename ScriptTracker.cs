using System.Globalization;
using System.Text;

namespace Teleprompt;

/// <summary>A display word in the script (one Run in the overlay).</summary>
public sealed record ScriptWord(string Text, string Trailing, int BreaksBefore);

/// <summary>
/// Splits a script into words and follows the speaker through it.
///
/// Recognizers emit a growing "hypothesis" for the current utterance, then a final result. On every
/// update the last few spoken words (including the end of the previous utterance, for context) are
/// locally aligned against the script (Smith-Waterman). Long/rare words score more than "the" or "a",
/// and misheard, missing and extra words cost a little, so noisy recognition still lines up. Moving a
/// few words ahead is cheap; big jumps forward or any jump back need a proportionally stronger match,
/// which also lets the tracker find its place again after it has lost track.
/// </summary>
public sealed class ScriptTracker
{
    // Distances below are in words; in syllable mode (romaji) one word is ~2.5 tokens.
    const int TailWords = 16;       // spoken words used for alignment
    const int HistoryWords = 24;    // words kept from finished utterances
    const int LookBackWords = 80;   // how far back a re-read can be detected

    const double Mismatch = -0.6, ExtraSpoken = -0.5, SkippedScript = -0.4, TrailingNoise = 0.5;

    static readonly HashSet<string> StopWords =
    [
        "the", "a", "an", "and", "of", "to", "in", "is", "it", "that", "i", "you", "we", "so", "or", "on",
        "at", "for", "be", "are", "was", "as", "with", "this", "but", "if", "my", "your", "our", "can",
        "will", "do", "not", "have", "has", "by", "from", "they", "he", "she", "me", "us", "just",
    ];

    readonly string[] _norm;      // normalized match tokens
    readonly double[] _weight;    // how much a match on each token is worth
    readonly int[] _wordOf;       // match token -> display word index
    readonly Func<string, List<string>> _tokenizeSpoken;
    readonly double _unit;        // tokens per word

    readonly List<string> _history = [];  // tokens of recent finished utterances
    List<string> _current = [];           // tokens of the utterance in progress
    int _pos;                             // current match position (next token to be spoken)
    int _ignore;                          // tokens of the current utterance heard before a manual jump

    public IReadOnlyList<ScriptWord> Words { get; }

    public ScriptTracker(string script) : this(script, Normalize, Normalize, syllables: false) { }

    /// <summary>Romaji script followed by Japanese speech, matched syllable by syllable.</summary>
    public static ScriptTracker ForRomaji(string script) =>
        new(script, Romaji.ScriptSyllables, Romaji.SpokenSyllables, syllables: true);

    /// <summary>True when matching romaji against Japanese speech.</summary>
    public bool IsRomaji { get; }

    ScriptTracker(string script, Func<string, List<string>> tokenizeScript, Func<string, List<string>> tokenizeSpoken, bool syllables)
    {
        Words = SplitWords(script);
        _tokenizeSpoken = tokenizeSpoken;
        IsRomaji = syllables;
        var norm = new List<string>();
        var wordOf = new List<int>();
        for (int i = 0; i < Words.Count; i++)
            foreach (var t in tokenizeScript(Words[i].Text)) { norm.Add(t); wordOf.Add(i); }
        _norm = norm.ToArray();
        _wordOf = wordOf.ToArray();

        if (syllables)
        {
            // Syllables carry little meaning alone; rare ones in this script are worth more.
            var counts = _norm.GroupBy(t => t).ToDictionary(g => g.Key, g => g.Count());
            // A syllable is worth well under a word: even a rare one counts 0.6 (a whole English word counts 1).
            _weight = _norm.Select(t => Math.Clamp(0.66 - 0.08 * Math.Log2(counts[t]), 0.2, 0.6)).ToArray();
            _unit = Words.Count > 0 ? Math.Max(1, (double)_norm.Length / Words.Count) : 1;
        }
        else
        {
            _weight = _norm.Select(Weight).ToArray();
            _unit = 1;
        }
    }

    int TailLength => (int)(TailWords * _unit);
    int HistoryLength => (int)(HistoryWords * _unit);
    int LookBack => (int)(LookBackWords * _unit);

    /// <summary>Index of the next word to be spoken (== Words.Count at the end).</summary>
    public int Cursor => _pos < _norm.Length ? _wordOf[_pos] : Words.Count;

    public bool IsFinished => _pos >= _norm.Length;

    /// <summary>Feed recognizer output. Returns true if the cursor moved.</summary>
    public bool OnSpeech(string text, bool isFinal)
    {
        int before = Cursor;
        var spoken = _tokenizeSpoken(text);

        if (isFinal && spoken.Count == 0) { EndUtterance(); return false; }

        _current = _ignore > 0 ? spoken.Skip(Math.Min(_ignore, spoken.Count)).ToList() : spoken;
        if (_current.Count > 0) Align();

        if (isFinal) EndUtterance();
        return Cursor != before;
    }

    /// <summary>Call when the recognizer finished an utterance (with or without a final result).</summary>
    public void EndUtterance()
    {
        _history.AddRange(_current);
        if (_history.Count > HistoryLength) _history.RemoveRange(0, _history.Count - HistoryLength);
        _current = [];
        _ignore = 0;
    }

    /// <summary>Manually move the cursor to a display word (click, hotkeys).</summary>
    public void JumpTo(int wordIndex)
    {
        int p = 0;
        while (p < _norm.Length && _wordOf[p] < wordIndex) p++;
        _pos = p;
        _history.Clear();
        _ignore += _current.Count; // words already heard in this utterance belong to the old position
        _current = [];
    }

    void Align()
    {
        // Forward: recent context (end of the previous utterance + this one) helps confirm where we are.
        double fwdValue = double.NegativeInfinity;
        int fwdPos = _pos;
        var all = _history.Concat(_current).ToList();
        Scan(all.Skip(Math.Max(0, all.Count - TailLength)).ToArray(), backward: false, ref fwdValue, ref fwdPos);

        // Backward (re-reading): only what is being said now counts. Otherwise the previous sentence,
        // which already matched, can drag the cursor back as soon as one new word fits behind it.
        double backValue = double.NegativeInfinity;
        int backPos = _pos;
        var now = _current.Skip(Math.Max(0, _current.Count - TailLength)).ToArray();
        Scan(now, backward: true, ref backValue, ref backPos);

        // A "stay here" result never blocks a well-supported re-read.
        bool moveBack = backValue > double.NegativeInfinity && (fwdPos == _pos || backValue > fwdValue);
        if (moveBack) _pos = backPos;
        else if (fwdValue > double.NegativeInfinity) _pos = fwdPos;
    }

    /// <summary>Local alignment (Smith-Waterman) of the spoken tail against the script.</summary>
    void Scan(string[] tail, bool backward, ref double bestValue, ref int bestPos)
    {
        int n = tail.Length;
        int lo = Math.Max(0, _pos - LookBack);
        int w = _norm.Length - lo;
        if (n == 0 || w <= 0) return;

        var prev = new double[w + 1];
        var cur = new double[w + 1];

        for (int i = 1; i <= n; i++)
        {
            cur[0] = 0;
            // Up to two trailing spoken words may be noise — but a re-read must end on what was just said,
            // or "…imasu" ending one syllable early looks like a jump back.
            bool canEnd = backward ? i == n : i >= n - 2;
            for (int j = 1; j <= w; j++)
            {
                int t = lo + j - 1;
                bool match = Similar(tail[i - 1], _norm[t]);
                double diag = prev[j - 1] + (match ? _weight[t] : Mismatch);
                double h = Math.Max(0, Math.Max(diag, Math.Max(prev[j] + ExtraSpoken, cur[j - 1] + SkippedScript)));
                cur[j] = h;

                if (match && canEnd && h == diag)
                {
                    int newPos = t + 1;
                    if (backward && newPos >= _pos) continue;
                    double score = h - TrailingNoise * (n - i);
                    double words = (newPos - _pos) / _unit;
                    double value = score - JumpPenalty(words);
                    if (value >= Threshold(words) && value > bestValue)
                    {
                        bestValue = value;
                        // With context, evidence for an earlier spot only holds the cursor in place
                        // (it still beats spurious far jumps); actually moving back is the backward scan's call.
                        bestPos = backward ? newPos : Math.Max(newPos, _pos);
                    }
                }
            }
            (prev, cur) = (cur, prev);
        }
    }

    static double JumpPenalty(double d) =>
        d >= 0 && d <= 4 ? 0 :
        d > 4 ? 0.02 * (d - 4) :
        1.0 + 0.05 * -d;

    // A single syllable proves little, so romaji mode needs about a word's worth of matching syllables.
    double Threshold(double d) => d >= 0 && d <= 4 ? (IsRomaji ? 1.6 : 0.9) : (IsRomaji ? 2.6 : 2.0);

    static double Weight(string token) =>
        token.Length == 1 && IsCjk(token[0]) ? 0.6 :
        StopWords.Contains(token) || token.Length <= 2 ? 0.35 :
        token.Length == 3 ? 0.7 :
        1.0;

    internal static bool Similar(string a, string b)
    {
        if (a == b) return true;
        // Japanese particles: は and へ are read "wa" and "e" but their kana spell "ha" and "he".
        if ((a, b) is ("ha", "wa") or ("wa", "ha") or ("he", "e") or ("e", "he")) return true;
        int min = Math.Min(a.Length, b.Length);
        if (min < 4) return false;
        if (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal))
            return Math.Abs(a.Length - b.Length) <= 3; // plurals, partial hypotheses
        if (Math.Abs(a.Length - b.Length) > 2) return false;
        return Levenshtein(a, b) <= (min >= 8 ? 2 : 1);
    }

    static int Levenshtein(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1], prev[j]) + 1, prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>Lowercased tokens; letters/digits only; each CJK character is its own token.</summary>
    public static List<string> Normalize(string text)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        void Flush() { if (sb.Length > 0) { tokens.Add(sb.ToString()); sb.Clear(); } }

        foreach (char raw in text.Normalize(NormalizationForm.FormKC))
        {
            char c = char.ToLowerInvariant(raw);
            if (c is '\'' or '’' or '‘') continue; // don't -> dont
            if (IsCjk(c)) { Flush(); tokens.Add(c.ToString()); }
            else if (char.IsLetterOrDigit(c) || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) sb.Append(c);
            else Flush();
        }
        Flush();
        return tokens;
    }

    static bool IsCjk(char c) =>
        (c >= '぀' && c <= 'ヿ') ||   // Hiragana, Katakana
        (c >= '㐀' && c <= '䶿') ||   // CJK Ext A
        (c >= '一' && c <= '鿿') ||   // CJK Unified
        (c >= '가' && c <= '힯') ||   // Hangul syllables
        (c >= '豈' && c <= '﫿');     // CJK compatibility

    static List<ScriptWord> SplitWords(string script)
    {
        var words = new List<ScriptWord>();
        var lines = script.Replace("\r\n", "\n").Split('\n');
        int pendingBreaks = 0;

        foreach (var line in lines)
        {
            bool first = true;
            int i = 0;
            while (i < line.Length)
            {
                if (char.IsWhiteSpace(line[i])) { i++; continue; }
                int start = i;
                if (IsCjk(line[i]))
                {
                    i++;
                    // attach trailing punctuation (，。！) to the character
                    while (i < line.Length && !char.IsWhiteSpace(line[i]) && !IsCjk(line[i]) && !char.IsLetterOrDigit(line[i])) i++;
                }
                else
                {
                    while (i < line.Length && !char.IsWhiteSpace(line[i]) && !IsCjk(line[i])) i++;
                }
                string text = line[start..i];
                string trailing = i < line.Length && char.IsWhiteSpace(line[i]) ? " " : (i < line.Length ? "" : " ");
                if (IsCjk(text[0]) && i >= line.Length) trailing = "";
                words.Add(new ScriptWord(text, trailing, first && words.Count > 0 ? Math.Min(pendingBreaks, 2) : 0));
                first = false;
                pendingBreaks = 0;
            }
            pendingBreaks++;
        }
        return words;
    }
}

using Teleprompt;

static class Noise
{
    // Simulates reading the whole script with a recognizer that drops / substitutes / inserts words.
    // Returns average lag (words behind the true position, sampled after every hypothesis).
    public static (double avgLag, double maxLag, int finalLag, int maxLead) Run(string script, double drop, double sub, double insert, int seed)
    {
        var rng = new Random(seed);
        var t = new ScriptTracker(script);
        var words = t.Words.Select(w => w.Text).ToList();
        string[] junk = ["uh", "so", "and", "the", "it", "a", "that", "um", "like", "is", "for", "and", "you", "to", "of"];
        double lagSum = 0; int samples = 0, maxLag = 0, maxLead = 0;
        int i = 0;
        while (i < words.Count)
        {
            int len = rng.Next(4, 12); // utterance length
            var heard = new List<string>();
            for (int k = 0; k < len && i < words.Count; k++, i++)
            {
                double r = rng.NextDouble();
                if (r < drop) { }
                else if (r < drop + sub) heard.Add(junk[rng.Next(junk.Length)]);
                else heard.Add(words[i]);
                if (rng.NextDouble() < insert) heard.Add(junk[rng.Next(junk.Length)]);
                if (heard.Count > 0) t.OnSpeech(string.Join(' ', heard), false);
                int lag = Math.Max(0, (i + 1) - t.Cursor);
                lagSum += lag; samples++; maxLag = Math.Max(maxLag, lag); maxLead = Math.Max(maxLead, t.Cursor - (i + 1));
            }
            t.OnSpeech(string.Join(' ', heard), true);
        }
        return (lagSum / samples, maxLag, words.Count - t.Cursor, maxLead);
    }
}

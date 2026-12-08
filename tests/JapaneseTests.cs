using Teleprompt;

static class JapaneseTests
{
    public static int Run()
    {
        int failures = 0;
        void Check(string name, bool ok, string detail = "")
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  [ja] {name} {detail}");
            if (!ok) failures++;
        }
        string J(IEnumerable<string> t) => string.Join("·", t);

        // spelling equivalences in the script
        Check("long vowels", J(Romaji.Syllables("Kōgaku")) == J(Romaji.Syllables("kougaku")) && J(Romaji.Syllables("koogaku")) == J(Romaji.Syllables("kôgaku")), J(Romaji.Syllables("Kōgaku")));
        Check("kunrei = hepburn", J(Romaji.Syllables("sinbun tukue")) == J(Romaji.Syllables("shinbun tsukue")));
        Check("shimbun = shinbun", J(Romaji.Syllables("shimbun")) == J(Romaji.Syllables("shinbun")));
        Check("spacing doesn't matter", J(Romaji.Syllables("arigatō gozaimasu")) == J(Romaji.Syllables("arigatougozaimasu")));
        Check("geminate", J(Romaji.Syllables("kekkon itchi")) == J(Romaji.Syllables(Romaji.FromKana("けっこん いっち"))), J(Romaji.Syllables("kekkon itchi")));
        Check("n' before vowel", J(Romaji.Syllables("ren'ai")) == J(Romaji.Syllables(Romaji.FromKana("れんあい"))), J(Romaji.Syllables("ren'ai")));
        Check("katakana loanword", J(Romaji.Syllables(Romaji.FromKana("フィルム"))) == J(Romaji.Syllables("firumu")));

        if (!JapaneseReading.IsAvailable)
        {
            // e.g. CI machines without the Japanese language: the rest needs the Japanese IME
            Console.WriteLine("SKIP  [ja] Japanese IME not installed: skipping kanji → romaji tests");
            return failures;
        }

        // real recognizer-style output (kanji) vs a romaji script
        const string script = """
            Minasan, konnichiwa. Honjitsu wa oisogashii naka, arigatō gozaimasu.
            Watashi no namae wa Wan desu. Kōgaku ni tsuite ohanashi shimasu.
            Kyō wa Tōkyō de kenkyū o shite imasu. Shōrai wa Fujifirumu de hatarakitai to omotte imasu.
            """;
        string[] spokenSentences =
        [
            "皆さん、こんにちは。",
            "本日はお忙しい中、ありがとうございます。",
            "私の名前はワンです。",
            "光学についてお話しします。",
            "今日は東京で研究をしています。",
            "将来は富士フイルムで働きたいと思っています。",
        ];
        var sp = J(Romaji.SpokenSyllables(spokenSentences[1]));
        var sc = J(Romaji.ScriptSyllables("Honjitsu wa oisogashii naka, arigatō gozaimasu."));
        Console.WriteLine($"       spoken: {sp}\n       script: {sc}");

        var t = ScriptTracker.ForRomaji(script);
        Check("romaji mode", t.IsRomaji);
        foreach (var sentence in spokenSentences)
        {
            // grow the hypothesis a few characters at a time, like the recognizer does
            for (int n = 2; n < sentence.Length; n += 3) t.OnSpeech(sentence[..n], false);
            t.OnSpeech(sentence, true);
            Console.WriteLine($"       after “{sentence}” → next: {(t.Cursor < t.Words.Count ? t.Words[t.Cursor].Text : "<end>")}");
        }
        Check("followed whole script", t.IsFinished, $"cursor {t.Cursor}/{t.Words.Count}");

        // ad-lib in Japanese shouldn't move it
        var t2 = ScriptTracker.ForRomaji(script);
        t2.OnSpeech("皆さん、こんにちは。", true);
        int before = t2.Cursor;
        t2.OnSpeech("えーと、ちょっと待ってください", true);
        Check("ad-lib ignored", t2.Cursor == before, $"{before} -> {t2.Cursor}");

        // skipping a sentence
        var t3 = ScriptTracker.ForRomaji(script);
        t3.OnSpeech("皆さん、こんにちは。", true);
        t3.OnSpeech("私の名前はワンです。", true);
        Check("skipped sentence", t3.Words[t3.Cursor].Text == "Kōgaku", t3.Cursor < t3.Words.Count ? t3.Words[t3.Cursor].Text : "<end>");

        // noisy Japanese recognition: drop / replace kana in the readings
        string[] junk = ["あ", "の", "え", "と", "か", "は", "が", "ん", "た", "し"];
        foreach (var (label, drop, sub) in new[] { ("light", 0.08, 0.08), ("heavy", 0.15, 0.15) })
        {
            int reached = 0, falseJumps = 0;
            for (int seed = 0; seed < 20; seed++)
            {
                var rng = new Random(seed);
                var tn = ScriptTracker.ForRomaji(script);
                int maxLead = 0, sentenceEndWord = 0;
                var wordsPerSentence = new[] { 2, 6, 5, 5, 7, 10 };
                for (int k = 0; k < spokenSentences.Length; k++)
                {
                    var kana = JapaneseReading.ToHiragana(spokenSentences[k])!;
                    var noisy = new System.Text.StringBuilder();
                    foreach (char c in kana)
                    {
                        double r = rng.NextDouble();
                        if (r < drop) continue;
                        noisy.Append(r < drop + sub ? junk[rng.Next(junk.Length)][0] : c);
                    }
                    var text = noisy.ToString();
                    for (int n = 2; n < text.Length; n += 3) { tn.OnSpeech(text[..n], false); maxLead = Math.Max(maxLead, tn.Cursor - (sentenceEndWord + wordsPerSentence[k])); }
                    tn.OnSpeech(text, true);
                    sentenceEndWord += wordsPerSentence[k];
                }
                if (tn.Cursor >= tn.Words.Count - 3) reached++;
                if (maxLead > 2) falseJumps++;
            }
            Console.WriteLine($"NOISE [ja] {label}: reached the end in {reached}/20 runs, ran ahead of the speaker in {falseJumps}/20");
            Check($"noisy japanese ({label}) mostly follows", reached >= 16 && falseJumps <= 2);
        }

        Check("romaji detection", Romaji.IsRomajiScript(script, "ja") && !Romaji.IsRomajiScript(script, "en-US") && !Romaji.IsRomajiScript("本日はお忙しい中", "ja"));
        return failures;
    }
}

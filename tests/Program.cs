using Teleprompt;

int failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name} {detail}");
    if (!ok) failures++;
}
string WordAt(ScriptTracker t) => t.Cursor < t.Words.Count ? t.Words[t.Cursor].Text : "<end>";

// Feed an utterance word by word as growing hypotheses, then the final result.
void Say(ScriptTracker t, string utterance, string? final = null)
{
    var words = utterance.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    for (int i = 1; i <= words.Length; i++)
    {
        t.OnSpeech(string.Join(' ', words[..i]), false);
        t.OnSpeech(string.Join(' ', words[..i]), false); // duplicate hypotheses must be idempotent
    }
    t.OnSpeech(final ?? utterance, true);
}

const string script = """
    Welcome to the show. Today we're going to talk about three things:
    the weather, the economy, and the future of well-known artificial intelligence.

    First, the weather. It has been a very, very rainy week in Seattle.
    """;

var t = new ScriptTracker(script);
Check("starts at first word", WordAt(t) == "Welcome");

Say(t, "welcome to the show");
Check("plain reading", WordAt(t) == "Today", WordAt(t));

Say(t, "today were going to talk about three things", "Today we're going to talk about three things.");
Check("contractions/punctuation", WordAt(t) == "the", WordAt(t));

// ad-lib that isn't in the script should not move us
Say(t, "um so yeah");
Check("ad-lib ignored", WordAt(t) == "the", WordAt(t));

// misrecognition of one word mid-sentence
Say(t, "the weather the economic and the future of");
Check("misrecognized word tolerated", WordAt(t) == "well-known", WordAt(t));

Say(t, "well known artificial intelligence");
Check("hyphenated word spoken as two", WordAt(t) == "First,", WordAt(t));

// skip a whole sentence: jump ahead needs confirmation
var t2 = new ScriptTracker(script);
Say(t2, "welcome to the show");
Say(t2, "the weather the economy and the future");
Check("skipped sentence, caught up", WordAt(t2) == "of", WordAt(t2));

// single common word far ahead must NOT jump
var t3 = new ScriptTracker(script);
Say(t3, "welcome to the show");
Say(t3, "the");
Check("single 'the' does not jump far", WordAt(t3) == "Today", WordAt(t3));

// repeated words: "very, very" spoken once each
var t4 = new ScriptTracker(script);
t4.JumpTo(t4.Words.ToList().FindIndex(w => w.Text == "has"));
Say(t4, "has been a very");
Check("repeated word - first", WordAt(t4) == "very" && t4.Words[t4.Cursor - 1].Text == "very,", "at " + WordAt(t4) + " idx " + t4.Cursor);
Say(t4, "very rainy week");
Check("repeated word - second", WordAt(t4) == "in", WordAt(t4));

// going back to repeat a sentence
var t5 = new ScriptTracker(script);
Say(t5, "welcome to the show today we're going to talk about three things");
Say(t5, "today we're going to talk");
Check("re-reading jumps back", WordAt(t5) == "about", WordAt(t5));

// manual jump in the middle of an utterance
var t6 = new ScriptTracker(script);
t6.OnSpeech("welcome to the", false);
t6.JumpTo(t6.Words.ToList().FindIndex(w => w.Text == "First,"));
t6.OnSpeech("welcome to the show first the weather", false);
Check("manual jump rebases utterance", WordAt(t6) == "It", WordAt(t6));

// CJK
var t7 = new ScriptTracker("大家好，今天我们来聊一聊天气。");
Say(t7, "大家好今天我们");
Check("chinese chars", WordAt(t7) == "来", WordAt(t7));

// end of script
var t8 = new ScriptTracker("Short script here.");
Say(t8, "short script here");
Check("finished", t8.IsFinished && WordAt(t8) == "<end>");

// empty final does not lose hypothesis progress
var t9 = new ScriptTracker(script);
t9.OnSpeech("welcome to the show", false);
t9.OnSpeech("", true);
t9.OnSpeech("today", false);
Check("empty final keeps progress", WordAt(t9) == "we're", WordAt(t9));

var sample = Teleprompt.Settings_DefaultScript.Text;
foreach (var (name, drop, sub, ins) in new[] { ("clean", 0.0, 0.0, 0.0), ("light noise", 0.1, 0.1, 0.05), ("heavy noise", 0.2, 0.2, 0.1), ("very heavy", 0.3, 0.25, 0.15) })
{
    var runs = Enumerable.Range(0, 40).Select(seed => Noise.Run(sample + "\n\n" + script + "\n\n" + sample, drop, sub, ins, seed)).ToList();
    Console.WriteLine($"NOISE {name,-12} avg lag {runs.Average(r => r.avgLag):F1} words, worst {runs.Max(r => r.maxLag)}, end lag avg {runs.Average(r => r.finalLag):F1}, lost(>15 at end) {runs.Count(r => r.finalLag > 15)}/40, worst jump-ahead {runs.Max(r => r.maxLead)}, runs jumping >5 ahead {runs.Count(r => r.maxLead > 5)}/40");
}
var jaThread = new Thread(() => failures += JapaneseTests.Run());
jaThread.SetApartmentState(ApartmentState.STA); jaThread.Start(); jaThread.Join();
Console.WriteLine(failures == 0 ? "ALL PASS" : $"{failures} FAILED");
return failures;

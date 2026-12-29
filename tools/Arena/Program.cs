// Replays boss fights of real decks (saved by tools/SelfPlay) without the game.
// Usage: dotnet run -c Release --project tools/Arena -- <folder with *.deck.json> quick|careful|tune [fights per deck] [Name=value ...]
using System.Diagnostics;
using System.Text.Json;
using SpireCoach.Combat;

string[][] bosses =
[
    ["VANTOM_BOSS", "CEREMONIAL_BEAST_BOSS", "THE_KIN_BOSS", "WATERFALL_GIANT_BOSS", "SOUL_FYSH_BOSS", "LAGAVULIN_MATRIARCH_BOSS"],
    ["THE_INSATIABLE_BOSS", "KNOWLEDGE_DEMON_BOSS", "KAISER_CRAB_BOSS"],
    ["QUEEN_BOSS", "TEST_SUBJECT_BOSS", "AEONGLASS_BOSS"]
];
JsonSerializerOptions options = new() { IncludeFields = true };
if (args.Length > 1 && args[1] == "playstyle")
{
    // Quick vs careful play of the same boss fights: Arena <folder> playstyle <fights per deck> <every nth deck>
    int fightsEach = int.Parse(args[2]), nth = int.Parse(args[3]);
    var files = Directory.GetFiles(args[0], "*.deck.json").OrderBy(f => f).Where((f, i) => i % nth == 0).ToList();
    foreach (string file in files)
    {
        Saved one = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file), options)!;
        if (one.Me.OstyHp > 0) { one.Me.OstyHp = 1; one.Me.Charms.TurnSummon = 1; }
        int quick = 0, careful = 0;
        for (int i = 0; i < fightsEach; i++)
        {
            quick += Planner.BossFight(one.Me, one.Deck, one.Me.NextBoss, i * 7919 + 31, false) > -150 ? 1 : 0;
            careful += Planner.BossFight(one.Me, one.Deck, one.Me.NextBoss, i * 7919 + 31, true) > -150 ? 1 : 0;
        }
        Console.WriteLine($"{Path.GetFileName(file)} quick {quick}/{fightsEach} careful {careful}/{fightsEach}");
    }
    return;
}
if (args.Length > 1 && args[1] == "trace")
{
    // One practice fight per seed against the deck's own boss, turn by turn: Arena <folder> trace <file> [fights]
    Saved one = JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path.Combine(args[0], args[2])), options)!;
    if (one.Me.OstyHp > 0) { one.Me.OstyHp = 1; one.Me.Charms.TurnSummon = 1; }
    Planner.Trace = Console.WriteLine;
    for (int i = 0; i < (args.Length > 3 ? int.Parse(args[3]) : 2); i++)
    {
        Console.WriteLine($"--- fight {i}: {one.Me.NextBoss} hp {one.Me.Hp}/{one.Me.MaxHp}");
        Console.WriteLine($"result {Planner.BossFight(one.Me, one.Deck, one.Me.NextBoss, i * 7919 + 31, Environment.GetEnvironmentVariable("CAREFUL") == "1"):0}");
    }
    return;
}
if (args.Length > 1 && args[1] == "dtrace")
{
    // One hallway practice fight turn by turn, in Dread if DREAD=1: Arena <folder> dtrace <deck file> [rounds]
    Saved one = JsonSerializer.Deserialize<Saved>(File.ReadAllText(Path.Combine(args[0], args[2])), options)!;
    if (Environment.GetEnvironmentVariable("DREAD") == "1")
    {
        one.Me.Dread = true;
        one.Me.Dominion = Environment.GetEnvironmentVariable("DOMINION") ?? (one.Me.SecondBoss != "" ? one.Me.SecondBoss : one.Me.NextBoss);
    }
    Planner.Trace = Console.WriteLine;
    Console.WriteLine($"danger {string.Join(' ', Planner.Dangers(one.Me, one.Deck, args.Length > 3 ? int.Parse(args[3]) : 1))}");
    return;
}
if (args.Length > 1 && args[1] == "boss")
{
    // Careful fights of saved decks against one boss: Arena <folder> boss <BOSS_ID> <fights per deck> <pattern> [Name=value]
    // ENRAGE=x sets the Enrage weight.
    if (Environment.GetEnvironmentVariable("ENRAGE") is { } en) Planner.EnrageWeight = float.Parse(en, System.Globalization.CultureInfo.InvariantCulture);
    int each = int.Parse(args[3]);
    var saved = Directory.GetFiles(args[0], args[4]).Select(f => JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), options)!).ToList();
    foreach (Saved one in saved) if (one.Me.OstyHp > 0 && one.Me.Charms.TurnSummon == 0) { one.Me.OstyHp = 1; one.Me.Charms.TurnSummon = 1; }
    foreach (Saved one in saved) one.Me.Dread = Environment.GetEnvironmentVariable("DREAD") == "1"; // the boss's Dread numbers
    var jobs = saved.SelectMany(d => Enumerable.Range(0, each).Select(i => (d, i * 7919 + 31))).ToList();
    float[] res = new float[jobs.Count];
    Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("THREADS") ?? "3") },
        i => res[i] = Planner.BossFight(jobs[i].d.Me, jobs[i].d.Deck, args[2], jobs[i].Item2, Environment.GetEnvironmentVariable("QUICK") != "1"));
    Console.WriteLine($"{saved.Count} decks {jobs.Count} fights wins {res.Count(r => r > -150)} avg {res.Average():0.0}");
    return;
}
if (args.Length > 1 && args[1] == "calib")
{
    // Practice numbers for real decks, to set per-character corrections: Arena <folder> calib <rounds> <pattern>
    // Boss floors print boss odds; other floors print what hallway and elite fights cost the deck.
    int rounds = int.Parse(args[2]);
    var files = Directory.GetFiles(args[0], args[3]).OrderBy(f => f).ToList();
    var lines = new string[files.Count];
    Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("THREADS") ?? "2") }, i =>
    {
        Saved one = JsonSerializer.Deserialize<Saved>(File.ReadAllText(files[i]), options)!;
        if (one.Me.OstyHp > 0 && one.Me.Charms.TurnSummon == 0) { one.Me.OstyHp = 1; one.Me.Charms.TurnSummon = 1; }
        if (Environment.GetEnvironmentVariable("DREAD") == "1")
        {
            // The same deck in a Dread run: tougher bosses, and the act's Dominion on the other fights.
            one.Me.Dread = true;
            one.Me.Dominion = Environment.GetEnvironmentVariable("DOMINION") ?? (one.Me.SecondBoss != "" ? one.Me.SecondBoss : one.Me.NextBoss);
        }
        int floor = int.Parse(Path.GetFileNameWithoutExtension(files[i]).Split('-')[^1].Split('.')[0]);
        lines[i] = floor is 17 or 33 or 48 or 49
            ? $"{Path.GetFileName(files[i])} boss {Planner.BossOdds(one.Me, one.Deck, rounds):0.000}"
            : $"{Path.GetFileName(files[i])} danger {string.Join(' ', Planner.Dangers(one.Me, one.Deck, rounds).Select(d => d.ToString("0.000")))}";
    });
    foreach (string line in lines) Console.WriteLine(line);
    return;
}
if (args.Length > 1 && args[1] == "odds")
{
    // Practice odds against each deck's own next boss, with Osty set up the old way (5 HP, no summons) or as the game does.
    bool phylactery = args.Length > 3 && args[3] == "phyl=1";
    if (Environment.GetEnvironmentVariable("BEAM") is { } beam) Planner.QuickBeam = int.Parse(beam);
    if (Environment.GetEnvironmentVariable("OSTY") is { } ow) Planner.OstyWorth = float.Parse(ow, System.Globalization.CultureInfo.InvariantCulture);
    int rounds = args.Length > 2 ? int.Parse(args[2]) : 24;
    foreach (string file in Directory.GetFiles(args[0], args.Length > 4 ? args[4] : "*.deck.json"))
    {
        Saved one = JsonSerializer.Deserialize<Saved>(File.ReadAllText(file), options)!;
        if (one.Me.OstyHp > 0)
        {
            one.Me.OstyHp = phylactery ? 1 : 5;
            one.Me.Charms.TurnSummon = phylactery ? 1 : 0;
        }
        Console.WriteLine($"{Path.GetFileName(file)} {Planner.BossOdds(one.Me, one.Deck, rounds):0.00}");
    }
    int[] end = Planner.Endings;
    Console.WriteLine($"endings died {end[0]} won {end[1]} timeout-lost {end[2]} timeout-ok {end[3]} avg turns {end[4] / (float)Math.Max(1, end[0] + end[1] + end[2] + end[3]):0.0}");
    return;
}
List<Saved> decks = Directory.GetFiles(args[0], "*.deck.json").Select(f => JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), options)!).ToList();
int fights = args.Length > 2 ? int.Parse(args[2]) : 4;
foreach (string set in args.Skip(3))
{
    if (set.StartsWith("cover="))
    {
        Planner.TryEveryCard = set != "cover=0";
        continue;
    }
    if (set.StartsWith("ms="))
    {
        Planner.TimeLimitMs = int.Parse(set[3..]);
        continue;
    }
    Set(Planner.AtBoss, set.Split('=')[0], float.Parse(set.Split('=')[1]));
}
List<(Saved Deck, string Boss, int Seed)> all = decks.SelectMany(d => bosses[d.Me.Act - 1].SelectMany(b => Enumerable.Range(0, fights).Select(i => (d, b, i * 7919 + 31)))).ToList();
Console.WriteLine($"{decks.Count} decks, {all.Count} fights");

if (args[1] == "tune")
{
    Tune();
    return;
}
Stopwatch clock = Stopwatch.StartNew();
Report(Run(args[1] == "careful", all));
Console.WriteLine($"{clock.Elapsed.TotalSeconds:0} s");

float[] Run(bool careful, List<(Saved Deck, string Boss, int Seed)> which)
{
    float[] results = new float[which.Count];
    Parallel.For(0, which.Count, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("THREADS") ?? "8") },
        i => results[i] = Planner.BossFight(which[i].Deck.Me, which[i].Deck.Deck, which[i].Boss, which[i].Seed, careful));
    return results;
}

void Report(float[] results)
{
    foreach (var boss in all.Select((f, i) => (f.Boss, Result: results[i])).GroupBy(x => x.Boss))
    {
        Console.WriteLine($"{boss.Key,-26} wins {boss.Average(x => x.Result > -150 ? 1 : 0):P0}");
    }
    Console.WriteLine($"all wins {results.Average(r => r > -150 ? 1 : 0):P1}  score {Score(results):0.0000}");
}

// Mostly wins, plus a little for how close it was.
float Score(float[] results) => results.Average(r => (r > -150 ? 1f : 0f) + r / 1500f);

// Changes one weight at a time, keeps what wins more, and repeats with smaller steps.
void Tune()
{
    string[] names = typeof(Planner.Weights).GetFields().Select(f => f.Name).ToArray();
    float best = Score(Run(false, all));
    Console.WriteLine($"start {best:0.0000}");
    foreach (float step in new[] { 1.6f, 1.6f, 1.3f, 1.15f })
    {
        foreach (string name in names)
        {
            foreach (float factor in new[] { step, 1 / step })
            {
                bool improved;
                do
                {
                    float old = Get(Planner.AtBoss, name);
                    Set(Planner.AtBoss, name, old * factor);
                    float score = Score(Run(false, all));
                    improved = score > best + 0.0005f;
                    if (improved)
                    {
                        best = score;
                        Console.WriteLine($"{score:0.0000}  {string.Join(" ", names.Select(n => $"{n}={Get(Planner.AtBoss, n):0.###}"))}");
                    }
                    else
                    {
                        Set(Planner.AtBoss, name, old);
                    }
                }
                while (improved);
            }
        }
    }
    Report(Run(false, all));
}

static float Get(Planner.Weights w, string name) => (float)typeof(Planner.Weights).GetField(name)!.GetValue(w)!;
static void Set(Planner.Weights w, string name, float value) => typeof(Planner.Weights).GetField(name)!.SetValue(w, value);

public sealed class Saved
{
    public Snapshot Me = null!;
    public List<Playable> Deck = null!;
}

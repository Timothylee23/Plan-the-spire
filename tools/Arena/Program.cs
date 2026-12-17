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
List<Saved> decks = Directory.GetFiles(args[0], "*.deck.json").Select(f => JsonSerializer.Deserialize<Saved>(File.ReadAllText(f), options)!).ToList();
int fights = args.Length > 2 ? int.Parse(args[2]) : 4;
foreach (string set in args.Skip(3))
{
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

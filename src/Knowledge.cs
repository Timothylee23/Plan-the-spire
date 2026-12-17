using System.Reflection;
using System.Text.Json;

namespace SpireCoach;

// Static knowledge shipped with the mod: what each card does (effects.json, generated from the
// game) and how strong some cards are (ratings.txt, hand-written).
public static class Knowledge
{
    public sealed record Amount(string? Var, float Number, bool Unknown, bool Negative);
    public sealed record Op(string Kind, Amount Amt, Amount? Hits, Amount? Times, string To, string Power, bool Conditional, bool Each, bool Raw, bool Osty);
    public sealed record Rating(float Value, string[] Wants);

    private static readonly Op[] None = [];
    private static readonly Dictionary<string, Op[]> Cards = new();
    private static readonly Dictionary<string, Op[]> Potions = new();
    private static readonly Dictionary<string, Rating> Ratings = new();

    private static readonly Dictionary<string, float[]> Expert = new();

    // Share of offers (0 to 1) in which a strong player takes this card in this act, or this Ancient
    // relic. Null if it was offered too rarely to know. See expert.txt for where this comes from.
    public static float? CardPickRate(string character, string card, int act)
    {
        int i = Math.Clamp(act, 1, 3) - 1;
        foreach (string who in new[] { character, "ANY" })
        {
            if (Expert.TryGetValue($"card {who} {card}", out float[]? rates))
            {
                // The closest act with enough offers.
                float rate = new[] { i, i == 1 ? 2 : 1, i == 2 ? 0 : 2, 0 }.Select(n => rates[n]).FirstOrDefault(r => r >= 0, -1);
                if (rate >= 0)
                {
                    return rate;
                }
            }
        }
        return null;
    }

    public static float? RelicPickRate(string character, string relic) =>
        Expert.TryGetValue($"relic {character} {relic}", out float[]? rate) || Expert.TryGetValue($"relic ANY {relic}", out rate) ? rate[0] : null;

    private static readonly Dictionary<string, Dictionary<string, int>> Moves = new();

    // What an enemy's move does besides attacking: strength, heal, and weak, frail or vulnerable on you.
    public static int MoveEffect(string monster, string move, string what) =>
        Moves.TryGetValue($"{monster} {move}", out Dictionary<string, int>? does) ? does.GetValueOrDefault(what) : 0;

    private static void LoadMoves()
    {
        using StreamReader reader = new(Open("moves.txt"));
        while (reader.ReadLine() is { } line)
        {
            string[] words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length >= 2 && words[0] != "#")
            {
                Moves[$"{words[0]} {words[1]}"] = words[2..].Select(w => w.Split('=')).ToDictionary(w => w[0], w => int.Parse(w[1]));
            }
        }
    }

    private static void LoadExpert()
    {
        using StreamReader reader = new(Open("expert.txt"));
        while (reader.ReadLine() is { } line)
        {
            string[] words = line.Split(' ');
            if (words[0] is "card" or "relic")
            {
                Expert[string.Join(' ', words[..3])] = words[3..].Select(w => w == "-" ? -1f : int.Parse(w) / 100f).ToArray();
            }
        }
    }

    public static Op[] ForCard(string className) => Cards.GetValueOrDefault(className, None);
    public static Op[] ForPotion(string className) => Potions.GetValueOrDefault(className, None);
    public static Rating? RatingFor(string className) => Ratings.GetValueOrDefault(className);
    public static int CardCount => Cards.Count;

    public static void Load()
    {
        LoadExpert();
        LoadMoves();
        using (Stream stream = Open("effects.json"))
        using (JsonDocument doc = JsonDocument.Parse(stream))
        {
            Read(doc.RootElement.GetProperty("cards"), Cards);
            Read(doc.RootElement.GetProperty("potions"), Potions);
        }
        using StreamReader reader = new(Open("ratings.txt"));
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            string[] halves = line.Split(" wants:", 2);
            string[] head = halves[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string[] wants = halves.Length < 2 ? [] : halves[1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            Ratings[head[0]] = new Rating(float.Parse(head[1], System.Globalization.CultureInfo.InvariantCulture), wants);
        }
    }

    // How strong each relic is, 0 to 100 (relics.txt, hand-written).
    public static Dictionary<string, float> LoadRelics()
    {
        using StreamReader reader = new(Open("relics.txt"));
        string[] words = reader.ReadToEnd().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Chunk(2).ToDictionary(w => w[0], w => float.Parse(w[1], System.Globalization.CultureInfo.InvariantCulture));
    }

    private static Stream Open(string name) =>
        Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException($"{name} is missing from the mod");

    private static void Read(JsonElement group, Dictionary<string, Op[]> into)
    {
        foreach (JsonProperty entry in group.EnumerateObject())
        {
            into[entry.Name] = entry.Value.EnumerateArray().Select(e => new Op(
                e.GetProperty("op").GetString()!,
                ReadAmount(e, "amt") ?? new Amount(null, 1, false, false),
                ReadAmount(e, "hits"),
                ReadAmount(e, "times"),
                Text(e, "to"),
                Text(e, "p"),
                e.TryGetProperty("cond", out _),
                e.TryGetProperty("each", out _),
                e.TryGetProperty("raw", out _),
                e.TryGetProperty("osty", out _))).ToArray();
        }
    }

    private static string Text(JsonElement e, string key) => e.TryGetProperty(key, out JsonElement v) ? v.GetString() ?? "" : "";

    private static Amount? ReadAmount(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out JsonElement a))
        {
            return null;
        }
        bool negative = a.TryGetProperty("neg", out _);
        if (a.TryGetProperty("v", out JsonElement v))
        {
            return new Amount(v.GetString(), 0, false, negative);
        }
        return a.TryGetProperty("n", out JsonElement n) ? new Amount(null, n.GetSingle(), false, false) : new Amount(null, 1, true, false);
    }
}

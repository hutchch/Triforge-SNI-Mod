using System.Text.Json;
using Triforge.Api;

namespace HutchTrackerConnector;

/// <summary>What of the seed and of the run a tracker is told, ready to be put in the picture it reads.</summary>
internal sealed class SeedNotes
{
    /// <summary>The seed's short name, null for the original game.</summary>
    public string Seed;
    /// <summary>The bits of the places already emptied: in the game file, and in the hidden keys' block.</summary>
    public readonly List<Flag> Done = new(), HiddenDone = new();
    /// <summary>The items sharing a place of the menu that Link owns (<see cref="Shared"/>).</summary>
    public Shared Owned;
    /// <summary>By dungeon: places emptied, places in the seed, small keys found, small keys in the seed.</summary>
    public readonly int[] Checks = new int[16], Places = new int[16], KeysFound = new int[16], Keys = new int[16];
    public int Total, Bonks, Deaths, Revivals;
    /// <summary>By dungeon: what beating its boss gives (the crystal's or pendant's bit; crystals 0x40, pendants 0).</summary>
    public readonly byte[] Prize = new byte[13], PrizeKind = new byte[13];
}

/// <summary>The items that share a place of the menu, as the Randomizer keeps them ("Slots").</summary>
[Flags]
internal enum Shared
{
    None = 0, Boomerang = 1, RedBoomerang = 2, Mushroom = 4, Powder = 8, Shovel = 0x10, Flute = 0x20, BirdCalled = 0x40,
    SilverArrows = 0x80, Bow = 0x100,
}

/// <summary>
/// Reads the seed of the game file played from Triforge's Randomizer: what it keeps for that file. It is only read,
/// and nothing here needs it: without it (or with a version that keeps things otherwise) the original game is told.
/// </summary>
internal sealed class SeedReader
{
    private sealed class SeedInfo
    {
        public string Name { get; set; }
        public string Hash { get; set; }
        public Dictionary<string, string> Items { get; set; }
        public List<string> Equipped { get; set; }
        public RulesInfo Rules { get; set; }
        public MultiworldInfo Multiworld { get; set; }
    }

    private sealed class RulesInfo { public Dictionary<int, int> FirstSave { get; set; } }

    private sealed class MultiworldInfo
    {
        public int Slot { get; set; }
        public Dictionary<string, int> Owners { get; set; }
    }

    private static readonly Dictionary<string, (byte Bit, bool Crystal)> s_prizes = new()
    {
        ["Crystal1"] = (0x02, true), ["Crystal2"] = (0x10, true), ["Crystal3"] = (0x40, true), ["Crystal4"] = (0x20, true),
        ["Crystal5"] = (0x04, true), ["Crystal6"] = (0x01, true), ["Crystal7"] = (0x08, true),
        ["PendantOfCourage"] = (0x04, false), ["PendantOfPower"] = (0x02, false), ["PendantOfWisdom"] = (0x01, false),
    };

    // the original game's: Eastern, Desert, Swamp, Darkness, Mire, Skull Woods, Ice, Hera, Thieves, Turtle Rock
    private static readonly (int Dungeon, string Prize)[] s_original =
    {
        (2, "PendantOfCourage"), (3, "PendantOfPower"), (5, "Crystal2"), (6, "Crystal1"), (7, "Crystal6"),
        (8, "Crystal3"), (9, "Crystal5"), (10, "PendantOfWisdom"), (11, "Crystal4"), (12, "Crystal7"),
    };

    private const string Prize = " - Prize", CastleBigKey = "Hyrule Castle - Big Key Drop";

    // by dungeon, the small keys the game puts in chests, on its torches and on its bosses
    private static readonly int[] s_chestKeys = { 0, 1, 0, 1, 2, 1, 6, 3, 3, 2, 1, 1, 4, 4 };

    private Mod _randomizer;
    private SeedInfo _seed;
    private int _file;

    /// <summary>The seed is read again next time (another file, a saved state).</summary>
    public void Forget() => _seed = null;

    /// <summary>What is known now of that game file.</summary>
    public SeedNotes Read(int file)
    {
        if (file != _file) (_file, _seed) = (file, null);
        var notes = new SeedNotes();
        var data = file == 0 ? null : RandomizerData();
        if (data != null && data.File == file && data.Has("Seed"))
        {
            _seed ??= data.Get<SeedInfo>("Seed");
            if (_seed?.Items is { Count: > 0 })
            {
                Fill(notes, _seed, data);
                Count(notes);
                return notes;
            }
        }
        foreach (var (dungeon, prize) in s_original) SetPrize(notes, dungeon, prize);
        return notes;
    }

    // The Randomizer registers items of its own: they lead to it, and to what it keeps for the file
    private ModFileData RandomizerData()
    {
        _randomizer ??= Game.Items.Mods.Types.Values.FirstOrDefault(t => t.Mod?.Id == "Randomizer")?.Mod;
        return _randomizer?.Context?.FileData;
    }

    private static void Fill(SeedNotes notes, SeedInfo seed, ModFileData data)
    {
        notes.Seed = !string.IsNullOrWhiteSpace(seed.Hash) ? seed.Hash : seed.Name ?? "";
        notes.Owned = (Shared)data.Get("Slots", 0);

        var found = new List<string>();
        foreach (var (place, item) in seed.Items)
        {
            if (place.EndsWith(Prize, StringComparison.Ordinal))
            {
                SetPrize(notes, Places.DungeonOf(place), item);
                continue;
            }
            notes.Places[Places.DungeonOf(place)]++;
            notes.Keys[KeyOf(item)]++;
        }
        if (seed.Multiworld?.Owners is { Count: > 0 })
        {
            // the keys lie in every player's world, and others' in this one: as many as the game has, and the hidden ones shuffled
            for (int d = 1; d < s_chestKeys.Length; d++)
                notes.Keys[d] = s_chestKeys[d] + seed.Items.Keys.Count(p => Places.Hidden.ContainsKey(p) && p != CastleBigKey && Places.DungeonOf(p) == d);
        }
        foreach (var place in (data.Get<List<string>>("Taken") ?? new()).Distinct())
        {
            if (Places.All.TryGetValue(place, out var flag)) notes.Done.Add(flag);
            else if (Places.Hidden.TryGetValue(place, out flag)) notes.HiddenDone.Add(flag);
            if (place.EndsWith(Prize, StringComparison.Ordinal) || !seed.Items.TryGetValue(place, out var item)) continue;
            notes.Total++;
            notes.Checks[Places.DungeonOf(place)]++;
            bool another = seed.Multiworld is { Owners: { } owners, Slot: var me } && owners.TryGetValue(place, out int owner) && owner != me;
            if (!another) found.Add(item);
        }
        if (seed.Rules?.FirstSave == null && seed.Equipped != null && data.Get("Started", true)) found.AddRange(seed.Equipped);
        found.AddRange(data.Get<List<string>>("FromOthers") ?? new());
        found.AddRange(data.Get<List<string>>("Bought") ?? new());
        foreach (var item in found) notes.KeysFound[KeyOf(item)]++;
    }

    // The dungeon whose small key an item is, 0 for any other item
    private static int KeyOf(string item) =>
        item != null && item.StartsWith("Key", StringComparison.Ordinal) && Places.DungeonByCode.TryGetValue(item[3..], out int d) ? d : 0;

    private static void SetPrize(SeedNotes notes, int dungeon, string prize)
    {
        if (dungeon >= notes.Prize.Length || prize == null || !s_prizes.TryGetValue(prize, out var p)) return;
        notes.Prize[dungeon] = p.Bit;
        notes.PrizeKind[dungeon] = (byte)(p.Crystal ? 0x40 : 0);
    }

    // The run's counters, which the Randomizer shows at the end: its own object has them as they are now
    private void Count(SeedNotes notes)
    {
        try
        {
            if (_randomizer.GetType().GetProperty("Run")?.GetValue(_randomizer) is not { } run) return;
            int Of(string name) => run.GetType().GetProperty(name)?.GetValue(run) is int n ? n : 0;
            (notes.Bonks, notes.Deaths, notes.Revivals) = (Of("Bonks"), Of("Deaths"), Of("Revivals"));
        }
        catch (Exception e) when (e is System.Reflection.TargetInvocationException or System.Reflection.AmbiguousMatchException) { }
    }
}

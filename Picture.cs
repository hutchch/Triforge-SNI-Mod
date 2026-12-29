using System.Buffers.Binary;
using System.Text;

namespace HutchTrackerConnector;

/// <summary>
/// What the trackers read: a copy of the game's memory taken after each frame, with what the randomizer's cartridges
/// add to it (places done, keys found, counters, prizes) put where they keep it. The game's own memory is never
/// written, and a tracker is answered at once, the game paused or not.
/// </summary>
internal sealed class Picture
{
    // the addresses as trackers ask for them: the console's memory from 0xF50000, the cartridge from 0
    private const int Ram = 0xF50000, RamSize = 0x20000;
    private const int TitleAt = 0x7FC0, TitleSize = 21, PrizeAt = 0x1209B, PrizeKindAt = 0x180050, PrizeSize = 13;
    // in the memory: the game file, the hidden keys' block, the seed's counts by dungeon
    private const int File = 0xF000, Hidden = 0x16018, HiddenSize = 0x4A0, Counts = 0x15410, CountsSize = 0x30;

    private readonly object _gate = new();
    private readonly byte[] _ram = new byte[RamSize];
    // A name from the start: a tracker asks for the name and the prizes only a few times, then again when the name
    // changes. Without one, a tracker opened at the title screen would never know the seed's prizes.
    private readonly byte[] _title = Encoding.ASCII.GetBytes("TRIFORGE".PadRight(TitleSize));
    private byte[] _prizes, _kinds;
    private bool _taken;

    /// <summary>After a frame: the memory as it is, and what is known of the seed.</summary>
    public void Take(byte[] ram, SeedNotes notes, int file)
    {
        lock (_gate)
        {
            Buffer.BlockCopy(ram, 0, _ram, 0, RamSize);
            Array.Clear(_ram, Hidden, HiddenSize);
            Array.Clear(_ram, Counts, CountsSize);
            _taken = true;
            if (file == 0) return;   // the title screen: the name and the prizes stay those of the file played last

            var save = _ram.AsSpan(File, 0x500);
            bool witchHasMushroom = (save[0x212] & 0x80) != 0;
            foreach (var f in notes.Done) save[f.Offset] |= f.Mask;
            foreach (var f in notes.HiddenDone) _ram[Hidden + f.Offset] |= f.Mask;
            if (notes.Seed != null) PutSeed(save, notes, witchHasMushroom);
            else PutOriginal(save);

            (_prizes, _kinds) = (notes.Prize, notes.PrizeKind);
            // the file's number too: another file is another run, even of the same seed
            string title = notes.Seed != null ? $"TF{file} {notes.Seed}" : $"TF{file} ORIGINAL GAME";
            for (int i = 0; i < TitleSize; i++)
                _title[i] = (byte)(i < title.Length && title[i] is > ' ' and < (char)0x7F ? title[i] : ' ');
        }
    }

    private void PutSeed(Span<byte> save, SeedNotes notes, bool witchHasMushroom)
    {
        bool Has(Shared s) => (notes.Owned & s) != 0;
        int own = 0;
        if (Has(Shared.Boomerang)) own |= 0x80;
        if (Has(Shared.RedBoomerang)) own |= 0x40;
        if (Has(Shared.Mushroom)) own |= witchHasMushroom ? 0x08 : 0x28;
        if (Has(Shared.Powder)) own |= 0x10;
        if (Has(Shared.Shovel)) own |= 0x04;
        if (Has(Shared.BirdCalled)) own |= 0x01;
        else if (Has(Shared.Flute)) own |= 0x02;
        save[0x38C] = (byte)own;
        // both bows: the silver one is told, whichever is in hand
        if (save[0x340] is 1 or 2 && Has(Shared.SilverArrows)) save[0x340] += 2;

        for (int d = 1; d < 14; d++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(save[(0x4B0 + 2 * d)..], (ushort)notes.Checks[d]);
            save[0x4E0 + d] = Byte(notes.KeysFound[d]);
            BinaryPrimitives.WriteUInt16LittleEndian(_ram.AsSpan(Counts + 2 * d), (ushort)notes.Places[d]);
            _ram[Counts + 0x20 + d] = Byte(notes.Keys[d]);
        }
        save[0x4E0] = save[0x4E1];   // the castle's keys are counted with the sewers'
        save[0x420] = (byte)Math.Min(notes.Bonks, 99);
        BinaryPrimitives.WriteUInt16LittleEndian(save[0x423..], (ushort)notes.Total);
        save[0x449] = Byte(notes.Deaths);
        save[0x453] = Byte(notes.Revivals);
    }

    private static byte Byte(int n) => (byte)Math.Clamp(n, 0, 255);

    // The original game keeps one item for each shared place of the menu, and no bit for what people give:
    // each gives always the same thing there, so having it says so
    private static void PutOriginal(Span<byte> save)
    {
        int own = save[0x341] switch { 1 => 0x80, 2 => 0x40, _ => 0 };
        own |= save[0x344] switch { 1 => 0x28, 2 => 0x18, _ => 0 };
        own |= save[0x34C] switch { 1 => 0x04, 2 => 0x06, 3 => 0x05, _ => 0 };
        save[0x38C] = (byte)own;

        int first = 0, second = 0;
        if (save[0x353] != 0) first |= 0x01;    // the Old Man: the mirror
        if (save[0x356] != 0) first |= 0x02;    // King Zora: the flippers
        if (save[0x34D] != 0) first |= 0x04;    // the Sick Kid: the net
        if (save[0x34C] != 0) first |= 0x08;    // Stumpy: the shovel
        if (save[0x355] != 0) first |= 0x10;    // Sahasrahla: the boots
        if (save[0x349] != 0) first |= 0x20;    // the Catfish: Quake
        if (save[0x34E] != 0) first |= 0x80;    // the Library: the book
        if (save[0x348] != 0) second |= 0x01;   // the Ether Tablet
        if (save[0x347] != 0) second |= 0x02;   // the Bombos Tablet
        if (save[0x359] is 3 or 4) second |= 0x04;   // the Blacksmith: the tempered sword
        if (save[0x344] != 0) second |= 0x10;   // the Mushroom
        if (save[0x344] == 2) second |= 0x20;   // the Potion Shop: the powder
        if (save[0x37B] != 0) second |= 0x80;   // the Magic Bat: half magic
        save[0x410] = (byte)first;
        save[0x411] = (byte)second;
    }

    /// <summary>The bytes at an address, null when there is nothing to read there.</summary>
    public byte[] Read(int address, int size)
    {
        lock (_gate)
        {
            if (!_taken || size <= 0) return null;
            if (address >= Ram && address + size <= Ram + RamSize) return _ram.AsSpan(address - Ram, size).ToArray();
            return Of(_title, TitleAt) ?? Of(_prizes, PrizeAt) ?? Of(_kinds, PrizeKindAt);
        }

        byte[] Of(byte[] table, int at) =>
            table != null && address >= at && address + size <= at + table.Length ? table.AsSpan(address - at, size).ToArray() : null;
    }

    /// <summary>The game's name as a cartridge would give it: the seed's, once a game file is played.</summary>
    public string Title => Read(TitleAt, TitleSize) is { } t ? Encoding.ASCII.GetString(t).TrimEnd() : null;
}

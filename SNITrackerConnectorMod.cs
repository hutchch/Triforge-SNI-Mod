using Triforge.Api;

namespace HutchTrackerConnector;

/// <summary>
/// Lets ALTTPR trackers follow the game by themselves: Hutch's ALTTPR Tracker, and any other that reads a console
/// through SNI or QUsb2Snes. It only reads the game, and only this computer can connect.
/// </summary>
public sealed class HutchTrackerConnectorMod : Mod
{
    public override string Id => "HutchTrackerConnector";
    public override string Name => "Hutch Tracker Connector";
    public override Version Version => new(1, 0, 0);
    public override string Author => "Kuba & Hutch755";
    public override string Description =>
        "Autotracking for Hutch's ALTTPR Tracker: your items, dungeons and map fill in as you play. "
        + "Works with the Randomizer mod and with the original game. Install it, start Triforge, open the tracker. "
        + "It only reads the game, and only on this computer.";

    private readonly Picture _picture = new();
    private readonly SeedReader _seed = new();
    private SeedNotes _notes = new();
    private TrackerServer _server;
    private ModContext _context;
    private int _wait;

    // Nothing of the world is decided here: the game is only read, on the computer that plays it.
    public override void LoadServer(ModServer server) { }

    public override void Load(ModContext context)
    {
        _context = context;
        Game.Events.Frame.Ended.Subscribe(_ => AfterFrame());
        Game.Events.Game.FileStarted.Subscribe(_ => ReadAgain());
        Game.Events.Game.Reset.Subscribe(_ => ReadAgain());
        Game.Events.Game.StateLoaded.Subscribe(_ => ReadAgain());
        context.AddMenu("Tracker", () => new ModMenu("Hutch Tracker Connector")
            .Header("Trackers")
            .Text(() => Status)
            .Toggle("Let trackers connect", () => On, v => { On = v; Switch(); }, "Trackers on this computer can read the game. Nothing is sent anywhere else."));
        Switch();
    }

    public override void Unload() => _server?.Dispose();

    private bool On
    {
        get => _context.Settings.Get("On", true);
        set => _context.Settings.Set("On", value);
    }

    private void Switch()
    {
        _server?.Dispose();
        _server = On ? new TrackerServer(_picture, Version.ToString(), Log) : null;
    }

    private void ReadAgain()
    {
        _seed.Forget();
        _wait = 0;
    }

    private void AfterFrame()
    {
        if (_server == null) return;
        int file = Game.File.Number;
        if (--_wait < 0)
        {
            _wait = _server.IsRead ? 20 : 120;   // three times a second while a tracker reads
            _notes = _seed.Read(file);
        }
        _picture.Take(Game.Memory.g_ram, _notes, file);
    }

    private string Status => _server?.State switch
    {
        null => "Off: no tracker can connect.",
        _ when _server.IsRead => "A tracker is connected and follows the game.",
        LinkState.Listening => "Ready. Open the tracker on this computer: it connects by itself.",
        LinkState.ThroughSni => "Ready, through SNI: the tracker finds the game by itself.",
        LinkState.PortTaken => "Another program is using the trackers' port (23074). Close it, and this connects by itself.",
        _ => "Starting...",
    };
}

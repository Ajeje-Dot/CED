using System.Reflection;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.Ui;
using TorpediaML;

namespace CED;

/// <summary>
/// If another mod changes the same part of the game, this mod switches itself off, writes it in TorpediaML.log and tells
/// the player. Looked at once, on the first frame, when every mod is loaded.
/// </summary>
internal static class Guard
{
    private static ModContext _context = null!;
    private static string _name = "", _version = "";
    private static bool _staysOn, _done;
    private static string[] _friends = [];
    private static MethodBase[] _watched = [];

    /// <summary>Call it last in OnLoad.</summary>
    /// <param name="staysOn">For mods that put objects in the submarine: off with those in a save is not safe, so they only warn.</param>
    /// <param name="friends">Harmony ids of mods known to get along, our own included.</param>
    /// <param name="watched">The methods this mod REPLACES, and the ones inside them that no longer run. Not the ones it only adds to.</param>
    internal static void Start(ModContext context, string name, string version, bool staysOn, string[] friends, params MethodBase?[] watched)
    {
        (_context, _name, _version, _staysOn, _friends) = (context, name, version, staysOn, friends);
        _watched = [.. watched.OfType<MethodBase>()];
        if (_watched.Length < watched.Length)
        {
            context.LogWarning($"{watched.Length - _watched.Length} watched method(s) not found in this version of the game");
        }
        context.Harmony.Patch(AccessTools.Method(typeof(Popup), "DrawAll"), prefix: new HarmonyMethod(typeof(Guard), nameof(FirstFrame)));
    }

    private static void FirstFrame()
    {
        if (_done)
        {
            return;
        }
        _done = true;
        try
        {
            Look();
        }
        catch (Exception exception)
        {
            _context.LogError($"the check for conflicts failed: {exception}");
        }
    }

    private static void Look()
    {
        (string Mod, MethodBase Method)? found = null;
        foreach (MethodBase method in _watched)
        {
            foreach (string owner in Harmony.GetPatchInfo(method)?.Owners ?? Enumerable.Empty<string>())
            {
                if (found is null && owner != _context.ModId && owner != "TorpediaML" && !_friends.Contains(owner))
                {
                    found = (owner, method);
                }
            }
        }
        if (found is not { } conflict)
        {
            _context.Log($"REPORT {_name} {_version}: on, no conflicts found");
            return;
        }
        string state = _staysOn ? "still on, but something may not work" : "switched off";
        _context.LogWarning($"REPORT {_name} {_version}: conflict with {conflict.Mod} ({conflict.Method.DeclaringType?.Name}.{conflict.Method.Name}): {state}");
        if (!_staysOn)
        {
            // Only our own: UnpatchAll() without an id would remove every mod's changes.
            _context.Harmony.UnpatchAll(_context.ModId);
        }
        try
        {
            _context.Settings.Choice("conflict", "Conflict", $"{conflict.Mod}: {state}", $"{conflict.Mod}: {state}");
            if (!_staysOn || FirstTime(conflict.Mod))
            {
                ConflictPopup.Open(_name, _staysOn
                    ? $"{_name} and {conflict.Mod} change the same part of the game. {_name} is still on, but something may not work. This was written in TorpediaML.log."
                    : $"{_name} and {conflict.Mod} change the same part of the game, so {_name} has switched itself off. This was written in TorpediaML.log.");
            }
        }
        catch (Exception exception)
        {
            _context.LogWarning($"the player could not be told: {exception.Message}");
        }
    }

    /// <summary>A mod that stays on says it once for each other mod, not at every start.</summary>
    private static bool FirstTime(string mod)
    {
        string file = Path.Combine(_context.DataDirectory, "conflicts-told.txt");
        if (File.Exists(file) && File.ReadAllLines(file).Contains(mod))
        {
            return false;
        }
        File.AppendAllText(file, mod + Environment.NewLine);
        return true;
    }
}

/// <summary>The game's own popup, with OK.</summary>
internal sealed class ConflictPopup : Popup
{
    private static readonly GameString[] _footer = [GameString.GetOrCreate("ModGuard.Okay", "OK")];

    private readonly string _message;

    private ConflictPopup(string title, string message)
        : base(title)
    {
        _message = message;
    }

    internal string Message => _message;

    protected override bool ReadingBody => true;

    protected override GameString[] FooterLabels => _footer;

    internal static void Open(string title, string message) => Push(new ConflictPopup(title, message));

    protected override float2 MeasureBody(float textRoom) => TextWidgets.MeasureReading(_message, textRoom);

    protected override void DrawContent() =>
        TextWidgets.Reading(_message, TextColourId.Body, TextBlock(Align.Centre), ReadingFace.Body, Align.Centre);

    protected override void OnFooterClicked(int index) => Active = false;
}

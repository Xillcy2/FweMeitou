using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// Wasteland Expedition Port: the Meitou port of the plugins of Fallout: Wasteland Expedition (Workshop 3855662295), whose data must be enabled
/// above this mod. Session 1: the record check, the original's folder, the Commonwealth start's kit and pairs, the whole-patrol recruit and the
/// armour values. See README.txt.
/// </summary>
/// <remarks>
/// Meitou makes this class (meitou.json "entry"). EditData runs first, while the game data is read (the record check and the quiz line's
/// effect); Initialize runs once per game session after the data is loaded, before the first world. A missing game member switches its part off,
/// never throws.
/// </remarks>
public sealed class FweMeitouMod : IMod, IModDataPhase
{
    /// <summary>
    /// The context, for code on other threads (console) and the patches that log.
    /// </summary>
    internal static ModContext? Context;

    /// <summary>
    /// The data phase: compares the original's records with the table, then gives the quiz's last line the whole-patrol effect.
    /// </summary>
    public void EditData(ModDataContext c)
    {
        var check = RecordCheck.Run(c.Data);
        c.Log("record check: " + check.Describe());
        if (check.PartOk("recruit")) GroupRecruit.EditData(c);
        else GroupRecruit.DataNote = "records missing: the quiz line is left as it is";
        c.Log("whole patrol: " + GroupRecruit.DataNote);
        if (check.PartOk("suits")) Piloting.EditData(c);
        else Piloting.DataNote = "suit records missing: no clips added";
        c.Log("power armour: " + Piloting.DataNote);
        if (check.PartOk("start")) Vertibird.EditData(c);
        else Vertibird.DataNote = "signal pistol or flare record missing: no seated clip added";
        c.Log("vertibird: " + Vertibird.DataNote);
        // 1.4: the original's Chinese text in English (last: an edit of a record another part changed adds to it).
        Translation.EditData(c);
    }

    /// <summary>
    /// Registers everything and logs one "ready" line saying which parts are on.
    /// </summary>
    public void Initialize(ModContext c)
    {
        Context = c;
        var on = new List<string>();
        var off = new List<string>();

        var settings = new FweMeitouSettings();
        var group = c.AddSettings(settings);
        Options.Current = settings.ToOptions();
        group.Changed += _ =>
        {
            Options.Current = settings.ToOptions();
            UpdateArmour();
        };

        // The data phase runs only when the game found this mod's IModDataPhase; without it (a tool that reads data without the phase) check now.
        var check = RecordCheck.Last ?? RecordCheck.Run(c.Population.Db);
        if (!check.OriginalLoaded) off.Add($"everything ({RecordIds.OriginalMod} not loaded)");

        c.AddSystem("fwemeitou", _ => new FweMeitouSystem(), SystemAnchor.End);

        // Whole patrol: the effect the data phase put on the quiz's last line.
        if (GroupRecruit.Wired)
        {
            c.AddDialogueEffect(GroupRecruit.EffectCode, GroupRecruit.Effect);
            on.Add("whole patrol");
        }
        else off.Add($"whole patrol ({GroupRecruit.DataNote})");

        if (check.PartOk("start")) on.Add("start kit");
        else off.Add("start kit (records missing)");

        // Power armour piloting: the system's filters and order taker, the status effects, the menu rows and the headlamps.
        Piloting.Register(c);
        Piloting.SuitsOk = check.PartOk("suits");
        Piloting.CoreOk = check.PartOk("core");
        if (Piloting.SuitsOk)
        {
            c.AddUi(new PilotingUi());
            c.AddFrame(frame => PilotingUi.Frame(frame, c));
            // The suits' Fallout gun poses and the headlamp's lens (display only; Meitou 0.33's pose modifiers).
            GunPose.Db = c.Data;
            c.AddPoseModifier(new GunPose());
            c.AddPoseModifier(new LensTracker());
            c.AddPoseModifier(new PilotHider());
            c.AddPoseModifier(new ClimbRetarget());
            c.AddFrame(GunPose.Frame);
            on.Add("power armour piloting" + (Piloting.CoreOk ? "" : " (fusion core record missing: suits never need one)"));
        }
        else off.Add("power armour piloting (suit records missing)");

        // The Vertibird: the flare's use, the aircraft drawn from the original's pieces, its menu, panel, map drop-off and markers.
        Vertibird.Carrier = c.Carrier(2);
        Vertibird.RecordsOk = check.PartOk("start");
        if (Vertibird.RecordsOk && VertibirdModel.Shared is not null)
        {
            c.AddItemUse(RecordIds.Flare, use => FweMeitouSystem.Current?.Vertibird.UseFlare(use) ?? false);
            c.AddUi(new VertibirdUi(c));
            c.AddWorldObjects(VertibirdUi.Pick);
            c.AddObjectPanels(VertibirdUi.Panel);
            c.AddFrame(frame => VertibirdUi.Frame(frame, c));
            on.Add($"vertibird ({VertibirdModel.Note})");
        }
        else off.Add($"vertibird ({(Vertibird.RecordsOk ? VertibirdModel.Note : "signal pistol or flare record missing")})");

        // The laser guns' beams, flashes and hit glow (display only, on the original's laser bolts).
        LaserFx.Register(c);
        c.AddFrame(frame => LaserFx.Frame(frame, c));
        on.Add("laser beams");

        // The original's own sounds, read from its VBFlight.pcm and (1.2, the laser shots) NoraLaserFX.dll in the background (never shipped).
        Sounds.Start(Original.Folder);
        LaserSound.Start(Original.Folder);
        if (Sounds.Note.StartsWith("off", StringComparison.Ordinal)) off.Add($"sounds ({Sounds.Note[5..]})");
        else on.Add("sounds");

        // 1.4: the English text (the data phase did it), the item icons the original's files hold, the heavy guns' own clips (read from the
        // original's DLL before any skeleton is read for a world), the spinning barrels, the gatling laser's rate and the laser ash.
        if (Translation.Translated > 0) on.Add($"English text ({Translation.Note})");
        else off.Add($"English text ({Translation.Note})");
        IconFiles.Folder = Original.Folder;
        HeavyClips.Load(Original.Folder);
        if (HeavyClips.Read is null) off.Add($"heavy gun clips ({HeavyClips.Note[Math.Min(5, HeavyClips.Note.Length)..]})");
        Barrels.Load(Original.Folder);
        LaserAsh.LaserGuns = c.Population.Db.OfType(Meitou.Data.Fcs.FcsRecordType.Crossbow).Where(r => LaserFx.IsLaser(r.GetPath("live ammo")))
            .Select(r => r.StringId).ToHashSet(StringComparer.Ordinal);
        LaserAsh.Register(c);
        on.Add($"laser ash ({LaserAsh.LaserGuns.Count} laser guns)");
        c.AddFrame(frame => LaserAsh.Frame(frame, c));
        c.AddFrame(Barrels.Frame);

        // Armour values: one Harmony postfix.
        ArmourQuality.Skip = [.. RecordIds.Table.Where(e => e.Part == "armour" && !check.ArmourPresent(e.Id)).Select(e => e.Id)];
        foreach (var hook in Hooks.All)
        {
            if (Hooks.Problem(hook) is { } problem)
            {
                off.Add($"{hook.Name} ({problem})");
                continue;
            }

            try
            {
                c.Harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
                switch (hook.Name)
                {
                    case "armour quality":
                        s_armourPatched = true;
                        on.Add($"{hook.Name} ({ArmourQuality.Table.Count - ArmourQuality.Skip.Count} records)");
                        break;
                    case "clothing fit":
                        s_clothingPatched = true;
                        on.Add($"{hook.Name} ({Clothing.Table.Count} refits)");
                        break;
                    case "heavy gun clips":
                        HeavyClips.On = HeavyClips.Read is not null;
                        if (HeavyClips.On) on.Add($"{hook.Name} ({HeavyClips.Note})");
                        break;
                    case "item icons from the original's folders":
                        IconFiles.On = IconFiles.Folder is not null;
                        on.Add($"{hook.Name} ({(IconFiles.On ? "on" : "off: the original's folder was not found")})");
                        break;
                    case "spinning barrels":
                        Barrels.On = Barrels.Ready;
                        on.Add($"{hook.Name} ({Barrels.Note})");
                        break;
                    case "gatling laser fire rate":
                        FireRate.On = true;
                        on.Add(hook.Name);
                        break;
                    default:
                        s_suitLookPatched.Add(hook.Name);
                        on.Add(hook.Name);
                        break;
                }
            }
            catch (Exception e)
            {
                off.Add($"{hook.Name} (patch refused: {e.GetBaseException().Message})");
            }
        }

        s_originalLoaded = check.OriginalLoaded;
        s_clothingRecords = check.PartOk("clothing") && Original.Folder is not null;
        if (!s_clothingRecords) off.Add($"clothing fit ({(Original.Folder is null ? "original's folder not found" : "race records missing")})");
        UpdateArmour();

        c.AddDebugCommand("Wasteland Expedition Port: status", _ => Status());
        c.AddConsoleCommand("fwe", "fwe [status|check|original|suits|enter [now]|enter-as <pilot> <suit>|exit [now]|lamp on|off|vb ...]",
            "Wasteland Expedition Port: the port's state, its record check, the original's folder, the power armour; enter: every paired pilot gets "
            + "into their own suit; exit: every pilot gets out; lamp: every driven suit's headlamp; vb: the Vertibird "
            + "(vb [status|flare|call|board [now]|out|dropoff X Z|dropoff here|dropoff clear|fly|away|damage N])",
            ctx => Console(ctx));

        c.Log($"ready {c.Manifest.Version}: {Options.Current.Describe()}; {check.Describe()}; original's folder: "
              + (Original.Folder ?? "not found") + $" ({Original.Why}); on: {Join(on)}; off: {Join(off)}");
    }

    static bool s_armourPatched;
    static readonly HashSet<string> s_suitLookPatched = [];
    static bool s_clothingPatched;
    static bool s_clothingRecords;
    static bool s_originalLoaded;

    /// <summary>
    /// The armour postfix acts while the mod and the setting are on, the patch went in and the original is loaded.
    /// </summary>
    static void UpdateArmour()
    {
        ArmourQuality.On = s_armourPatched && s_originalLoaded && Options.Current.Enabled && Options.Current.ArmourQuality;
        SuitLook.On = s_suitLookPatched.Count > 0 && s_originalLoaded && Options.Current.Enabled;
        Clothing.On = s_clothingPatched && s_clothingRecords && Options.Current.Enabled && Options.Current.ClothingFit;
    }

    /// <summary>
    /// The status line (F10 row and the console). Window thread: reads only what the system published.
    /// </summary>
    internal static string Status() => (FweMeitouSystem.Current?.Status() ?? "Wasteland Expedition Port: no world yet")
                                       + $"; {LaserFx.Status()}; clear shots {(Options.Current.ClearShots ? "on" : "off")}: {LineOfFire.GroundBlocked} held back by the ground, {LineOfFire.BodiesBlocked} by a body on the ground; sounds {(Options.Current.Sounds ? "on" : "off")}: {Sounds.Note}, {Sounds.Started} played"
                                       + $"; effects shown {Fx.Thrown}";

    /// <summary>
    /// A character id as the console writes it (c:slot.gen), or null.
    /// </summary>
    static CharacterId? ParseId(string text)
    {
        if (!text.StartsWith("c:", StringComparison.Ordinal)) return null;
        var parts = text[2..].Split('.');
        return parts.Length == 2 && int.TryParse(parts[0], out int slot) && int.TryParse(parts[1], out int gen) ? new CharacterId(slot, gen) : null;
    }

    /// <summary>
    /// The console command.
    /// </summary>
    static string Console(ConsoleCommandContext ctx)
    {
        var args = ctx.Arguments;
        bool now = args.Count > 1 && args[1] == "now";
        switch (args.Count > 0 ? args[0] : "status")
        {
            case "suits":
                return FweMeitouSystem.Current?.Piloting.Describe() ?? "no world yet";
            case "enter":
                ctx.Enqueue(new EnterPaired(now) { Tick = ctx.Tick + 1 });
                return now ? "every free paired pilot gets into their suit now" : "every free paired pilot walks to their suit";
            case "enter-as" when args.Count > 2 && ParseId(args[1]) is { } who && ParseId(args[2]) is { } into:
                // Test aid (1.3.1): any person walks to a given suit and gets in (the right click's order).
                ctx.Enqueue(new EnterSuit(who, into) { Tick = ctx.Tick + 1 });
                return $"{args[1]} walks to {args[2]} and gets in";
            case "exit":
                ctx.Enqueue(new ExitSuit(CharacterId.None, now) { Tick = ctx.Tick + 1 });
                return now ? "every pilot is out" : "every pilot gets out";
            case "lamp" when args.Count > 1 && args[1] is "on" or "off":
                ctx.Enqueue(new SuitLamp(CharacterId.None, args[1] == "on") { Tick = ctx.Tick + 1 });
                return $"headlamps {args[1]}";
            case "vb":
                return VertibirdConsole(ctx);
            case "trace" when args.Count > 1 && args[1] is "on" or "off":
                GunPose.Trace = args[1] == "on";
                return $"gun pose trace {args[1]} (lines in the log)";
            default:
                return Console(args);
        }
    }

    /// <summary>
    /// <c>fwe vb ...</c>: the Vertibird's test aids (call needs no flare; board now seats at once).
    /// </summary>
    static string VertibirdConsole(ConsoleCommandContext ctx)
    {
        var args = ctx.Arguments;
        long tick = ctx.Tick + 1;
        string sub = args.Count > 1 ? args[1] : "status";
        if (sub != "status" && !Vertibird.On && FweMeitouSystem.Current?.Vertibird is { } off) return off.Status() + "; nothing done";
        switch (sub)
        {
            case "status":
                return FweMeitouSystem.Current?.Vertibird.Status() ?? "no world yet";
            case "call":
                ctx.Enqueue(new VbCall(ctx.Selected.Count > 0 ? ctx.Selected[0] : CharacterId.None) { Tick = tick });
                return "a green flare is fired (no flare used)";
            case "flare":
                ctx.Enqueue(new VbFlare(ctx.Selected.Count > 0 ? ctx.Selected[0] : CharacterId.None) { Tick = tick });
                return "the selected character uses a green flare from its inventory (as the right click does)";
            case "board":
            {
                bool now = args.Count > 2 && args[2] == "now";
                ctx.Enqueue(new VbBoard([.. ctx.Selected], now) { Tick = tick });
                return (ctx.Selected.Count > 0 ? $"{ctx.Selected.Count} selected" : "everyone near") + (now ? " board at once" : " walk to the door");
            }
            case "out":
                ctx.Enqueue(new VbOut { Tick = tick });
                return "everyone out";
            case "dropoff" when args.Count > 2 && args[2] == "clear":
                ctx.Enqueue(new VbDropoff(true, 0, 0) { Tick = tick });
                return "drop-off cleared";
            case "dropoff" when args.Count > 2 && args[2] == "here":
                ctx.Enqueue(new VbDropoff(false, ctx.Target.X, ctx.Target.Z) { Tick = tick });
                return $"drop-off at the pointer ({ctx.Target.X:0}, {ctx.Target.Z:0})";
            case "dropoff" when args.Count > 3 && float.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out float x)
                                                   && float.TryParse(args[3], System.Globalization.CultureInfo.InvariantCulture, out float z):
                ctx.Enqueue(new VbDropoff(false, x, z) { Tick = tick });
                return $"drop-off at ({x:0}, {z:0})";
            case "fly":
                ctx.Enqueue(new VbFly { Tick = tick });
                return "fly to the drop-off";
            case "away":
                ctx.Enqueue(new VbAway { Tick = tick });
                return "send it away";
            case "damage" when args.Count > 2 && float.TryParse(args[2], System.Globalization.CultureInfo.InvariantCulture, out float amount) && amount > 0:
                ctx.Enqueue(new VbDamage(amount) { Tick = tick });
                return $"the hull takes {amount:0} damage";
            default:
                return "fwe vb [status|flare|call|board [now]|out|dropoff X Z|dropoff here|dropoff clear|fly|away|damage N]";
        }
    }

    static string Console(IReadOnlyList<string> args) => (args.Count > 0 ? args[0] : "status") switch
    {
        "status" => Status() + $"; {GunPose.Status()}; {Barrels.Status()}; {FireRate.Status()}; {LaserAsh.Status()}; {IconFiles.Status()}; English text: {Translation.Note}; {ClimbRetarget.Status()}; {PilotingUi.LampStatus()}; pilots hidden {PilotHider.Hidden.Count} ({PilotHider.Posed} poses); suit look {(SuitLook.On ? "on" : "off")} ({SuitLook.CoresShown} cores placed, {SuitLook.EditsKept} suit edits kept, {SuitLook.SuitsLeftOut} suits left out of the editor); armour values {(ArmourQuality.On ? "on" : "off")}; clothing fit {(Clothing.On ? "on" : "off")} ({Clothing.Swapped} swaps); whole patrol {(GroupRecruit.Wired ? "wired" : "not wired")}",
        "check" => RecordCheck.Last?.Describe() ?? "no record check ran",
        "original" => Original.Folder is { } f ? $"{f} ({Original.Why})" : $"not found: {Original.Why}",
        var other => $"unknown: {other} (fwe status | check | original | suits | enter [now] | exit [now] | lamp on|off | vb ...)",
    };

    static string Join(List<string> parts) => parts.Count == 0 ? "none" : string.Join(", ", parts);
}

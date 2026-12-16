using Meitou.Data.Fcs;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace FweMeitou;

/// <summary>
/// Port of the original's group recruitment (CommonwealthRules.dll "group recruitment", "new squad pairing"): answering the Hub patrol's quiz
/// right ends on a line whose effect, in Meitou, makes only the speaker join (DA_JOIN_SQUAD_FAST). The data phase gives that line this mod's
/// effect in its place, and the effect brings the speaker's whole squad (five pilots and five T-45s) into a new player squad and pairs each
/// pilot with their suit.
/// </summary>
/// <remarks>
/// Without this mod the original's line and effect are untouched (the change is the mod's data phase, made only while the record check finds the
/// line as the original has it). The new squad is the player's own (<c>SquadManagement.NewSquad</c>) and every member joins through the mod API's
/// <c>PopulationSystem.JoinPlayerSquad</c>, which keeps the game's squad and faction size caps: a member the caps refuse stays with the patrol, and
/// a message says so.
/// </remarks>
internal static class GroupRecruit
{
    /// <summary>
    /// The mod's dialogue effect code (DIALOG_ACTION <c>action name</c>; 1000 and up are the mods'). From the Workshop item's number.
    /// </summary>
    internal const int EffectCode = 3855601;

    /// <summary>
    /// The DIALOG_ACTION the data phase adds.
    /// </summary>
    internal const string ActionId = "3855601-FweMeitou.mod";

    /// <summary>
    /// The original's effect the line names (DA_JOIN_SQUAD_FAST).
    /// </summary>
    const int JoinSquadFast = 18;

    /// <summary>
    /// Whether the data phase put the effect on the line (false: the original's line stays, only the speaker joins).
    /// </summary>
    internal static volatile bool Wired;

    /// <summary>
    /// What the data phase did, for the log.
    /// </summary>
    internal static string DataNote = "not run";

    /// <summary>
    /// The data phase: line 170 gets this mod's effect in place of the original's DA_JOIN_SQUAD_FAST, when both are as the original has them.
    /// </summary>
    internal static void EditData(ModDataContext c)
    {
        var line = c.Data.Find(RecordIds.RecruitLine);
        var action = c.Data.Find(RecordIds.RecruitAction);
        if (line is null || action is null)
        {
            DataNote = "the quiz's last line or its effect is missing: left as it is";
            return;
        }

        if (action.GetInt("action name", -1) != JoinSquadFast || !line.GetReferences("effects").Any(r => r.TargetStringId == RecordIds.RecruitAction))
        {
            DataNote = $"the quiz's last line no longer ends with DA_JOIN_SQUAD_FAST ({RecordIds.RecruitAction}): left as it is";
            return;
        }

        var added = c.Add(ActionId, FcsRecordType.DialogAction, "Commonwealth squad joins (FweMeitou)");
        added.Ints["action name"] = EffectCode;
        var edit = c.Edit(RecordIds.RecruitLine);
        edit.References["effects"] =
        [
            FcsReference.Removed(RecordIds.RecruitAction),
            new FcsReference(ActionId, 0, 0, 0),
        ];
        Wired = true;
        DataNote = $"line {RecordIds.RecruitLine} brings the whole squad";
    }

    /// <summary>
    /// The effect, in a serial step of the dialogue: the speaker's squad joins the player as a new squad, then the pilots and suits are paired.
    /// With the setting off, only the speaker joins (the original's line without the plugin).
    /// </summary>
    internal static void Effect(DialogueAct act)
    {
        var world = act.World;
        var table = world.Characters;
        if (world.SystemOf<PopulationSystem>() is not { } population) return;
        if (!table.TryResolveNext(act.Speaker, out int speakerSlot) || table.Cold(speakerSlot) is not { IsPlayer: false } speaker) return;

        if (!table.TryResolveNext(act.Target, out int targetSlot)) targetSlot = -1;
        var faction = targetSlot >= 0 && table.Cold(targetSlot) is { IsPlayer: true } target
            ? world.Players.Of(target.Faction) ?? world.Players.Factions[0]
            : world.Players.Factions[0];
        var options = Options.Current;
        var group = options.Enabled && options.GroupRecruit && world.Squads.Find(speaker.SquadId) is { } npcSquad
            ? npcSquad.Members.Where(m => table.TryResolveNext(m, out int s) && table.Cold(s) is { IsPlayer: false, DiedTick: < 0 }).ToList()
            : [act.Speaker];
        if (!group.Contains(act.Speaker)) group.Insert(0, act.Speaker);

        // The whole group goes into a squad of its own, as the original's group join; the speaker alone (setting off) into the talker's squad
        // when it is a player squad. An empty new squad (every member refused) is taken away again.
        bool alone = group.Count == 1;
        var squad = alone && targetSlot >= 0 && table.Cold(targetSlot) is { IsPlayer: true } talker && world.Squads.Find(talker.SquadId) is { } own
                && SquadManagement.PlayerSquads(world, faction).Contains(own)
            ? own
            : SquadManagement.NewSquad(world, faction, population.Data.Db, table.Next[speakerSlot].Position, "Commonwealth");
        var joined = new List<CharacterId>();
        var refused = new List<string>();
        foreach (var member in group)
        {
            if (population.JoinPlayerSquad(world, member, squad.Id)) joined.Add(member);
            else refused.Add(table.NameOf(member));
        }

        if (squad.Members.Count == 0) world.Squads.Remove(squad.Id);
        if (joined.Count == 0)
        {
            world.Post("The Commonwealth squad cannot join you: your squad or faction is full.");
            FweMeitouMod.Context?.Log($"group recruit: none of {group.Count} could join (caps)");
            return;
        }

        int paired = FweMeitouSystem.Current?.PairUp(world, joined) ?? 0;
        world.Post(refused.Count == 0
            ? $"The Commonwealth squad joins you: {joined.Count} characters, {paired} pilots paired with their power armour."
            : $"The Commonwealth squad joins you: {joined.Count} characters ({paired} pairs); the squad or faction is full, so these stay: "
              + string.Join(", ", refused) + ".");
        FweMeitouMod.Context?.Log($"group recruit: {joined.Count} joined squad {squad.Id}, {refused.Count} refused, {paired} pairs");
    }
}

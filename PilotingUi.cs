using System.Numerics;
using Meitou.Data.World;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace FweMeitou;

/// <summary>
/// The window thread's half of piloting: the rows of a suit's right-click menu, and the headlamps. Reads only <see cref="Piloting.View"/> (made
/// whole by the tick thread) and the frame's snapshot; changes the world only through commands.
/// </summary>
internal sealed class PilotingUi : IUiExtension
{
    public string Id => "FweMeitou.piloting";

    public void Register(UiRegistration registration) => registration.AddCharacterMenuVerbs(Rows);

    /// <summary>
    /// The menu of a suit of the player's: "Enter power armour" (the selected character, the suit's own pilot first), "Call &lt;pilot&gt; in",
    /// "Exit power armour", the headlamp. Every frame the menu is open: reads the view only.
    /// </summary>
    static IEnumerable<UiMenuVerb> Rows(UiMenuContext ctx)
    {
        if (FweMeitouSystem.Current?.Piloting.View is not { On: true } view || !view.Suits.TryGetValue(ctx.Target.Id, out var suit)) return [];

        var rows = new List<UiMenuVerb>();
        var target = ctx.Target.Id;
        switch (suit.Phase)
        {
            case SuitPhase.Empty:
            {
                var chosen = ctx.Selected.Contains(suit.Paired) && view.FreePilots.ContainsKey(suit.Paired)
                    ? suit.Paired
                    : ctx.Selected.Where(view.FreePilots.ContainsKey).DefaultIfEmpty(CharacterId.None).First();
                if (!chosen.IsNone)
                {
                    var pilot = chosen;
                    rows.Add(new UiMenuVerb($"Enter power armour ({view.FreePilots[pilot]})", () => ctx.Enqueue(new EnterSuit(pilot, target) { Tick = ctx.Tick + 1 })));
                }
                else if (!suit.PairedFree)
                    rows.Add(new UiMenuVerb("Enter power armour (select who gets in)", static () => { }) { Unavailable = true });

                if (suit.PairedFree && suit.Paired != chosen)
                {
                    var paired = suit.Paired;
                    rows.Add(new UiMenuVerb($"Call {suit.PairedName} in", () => ctx.Enqueue(new EnterSuit(paired, target) { Tick = ctx.Tick + 1 })));
                }

                break;
            }
            case SuitPhase.Approach:
                rows.Add(new UiMenuVerb($"Stop {suit.PilotName} getting in", () => ctx.Enqueue(new ExitSuit(target) { Tick = ctx.Tick + 1 })));
                break;
            case SuitPhase.Inside:
                rows.Add(new UiMenuVerb($"Exit power armour ({suit.PilotName})", () => ctx.Enqueue(new ExitSuit(target) { Tick = ctx.Tick + 1 })));
                bool lamp = suit.Lamp;
                rows.Add(new UiMenuVerb(lamp ? "Headlamp off" : "Headlamp on", () => ctx.Enqueue(new SuitLamp(target, !lamp) { Tick = ctx.Tick + 1 })));
                break;
        }

        return rows;
    }

    /// <summary>
    /// The headlamps of this frame: a spotlight at each driven suit's helmet, along its facing and a little down, shown by night.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext context)
    {
        var view = FweMeitouSystem.Current?.Piloting.View;
        Sounds.Footsteps(frame, context, Driven(view));
        if (view is not { On: true } || view.Lamps.Count == 0)
        {
            if (s_shown) context.Meshes.Lamps([]);
            s_shown = false;
            return;
        }

        var lamps = new List<WorldLight>(view.Lamps.Count);
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!view.Lamps.Contains(c.Id)) continue;

            var forward = new Vector3(MathF.Sin(c.Yaw), 0, MathF.Cos(c.Yaw));
            var at = c.Position + new Vector3(0, HelmetHeight, 0) + forward * 2.5f;
            var way = Vector3.Normalize(forward - new Vector3(0, 0.25f, 0));
            lamps.Add(new WorldLight(at, new Vector3(1f, 0.93f, 0.78f), 1.6f, 420, WorldLightType.Spot, way, 0.32f, 0.5f, 1, WorldLightEffect.None,
                WorldLightRule.Night, false, 0, "fwe-headlamp", "", $"fwe-headlamp/{c.Id.Slot}.{c.Id.Generation}"));
        }

        context.Meshes.Lamps(lamps);
        s_shown = lamps.Count > 0;
    }

    static PilotingView? s_drivenOf;
    static IReadOnlySet<CharacterId> s_driven = new HashSet<CharacterId>();

    /// <summary>
    /// The suits a pilot drives now (for their footsteps), worked out once per published view.
    /// </summary>
    static IReadOnlySet<CharacterId> Driven(PilotingView? view)
    {
        if (view is not { On: true }) return PilotingView.None.Lamps;
        if (ReferenceEquals(view, s_drivenOf)) return s_driven;

        s_drivenOf = view;
        s_driven = view.Suits.Where(s => s.Value.Phase == SuitPhase.Inside).Select(s => s.Key).ToHashSet();
        return s_driven;
    }

    /// <summary>
    /// The helmet lens over a suit's feet (world units; the T-45 stands about 2.3 m).
    /// </summary>
    const float HelmetHeight = 21;

    static bool s_shown;
}

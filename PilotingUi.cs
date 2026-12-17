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
    /// The headlamps of this frame: a spotlight from each lit suit's helmet lens (where <see cref="LensTracker"/> last saw it, else over the suit's
    /// feet), along its facing and a little down, shown by night; a small light on the lens that lights the helmet's face by night; and, day and
    /// night (1.1, "no glow on the helmet's spotlight"), the lens's glow and a faint beam ahead of it, drawn as the bolts' tracers are.
    /// </summary>
    internal static void Frame(ModFrame frame, ModContext context)
    {
        var view = FweMeitouSystem.Current?.Piloting.View;
        Sounds.Footsteps(frame, context, Driven(view));
        if (view is not { On: true } || view.Lamps.Count == 0)
        {
            if (s_shown) context.Meshes.Lamps([]);
            s_shown = false;
            if (LensTracker.Wanted.Count > 0) LensTracker.Wanted = new Dictionary<CharacterId, Vector3>();
            if (!LensTracker.Lenses.IsEmpty) LensTracker.Lenses.Clear();
            return;
        }

        // The lit suits' helmets: the lens is the worn helmet's (a suit without a power armour helmet has no lamp, as in the original).
        var wanted = new Dictionary<CharacterId, Vector3>();
        var helmets = new Dictionary<CharacterId, (Vector3 Lens, bool Warm, string Name)>();
        int bare = 0;
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!view.Lamps.Contains(c.Id)) continue;
            if (HelmetOf(c.Appearance) is { } helmet)
            {
                wanted[c.Id] = helmet.Lens;
                helmets[c.Id] = helmet;
            }
            else bare++;
        }

        s_bare = bare;
        if (!Same(LensTracker.Wanted, wanted))
        {
            LensTracker.Wanted = wanted;
            foreach (var id in LensTracker.Lenses.Keys)
                if (!wanted.ContainsKey(id)) LensTracker.Lenses.TryRemove(id, out _);
        }

        double now = LensTracker.Now;
        var lamps = new List<WorldLight>(wanted.Count * 2);
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!helmets.TryGetValue(c.Id, out var helmet)) continue;

            Vector3 at, way;
            if (LensTracker.Lenses.TryGetValue(c.Id, out var lens) && now - lens.When < 0.5)
                (at, way) = (lens.At, lens.Way);
            else
            {
                // Not posed yet: the lens of the standing frame, turned to the suit's facing.
                var turn = Matrix4x4.CreateRotationY(c.Yaw);
                at = c.Position + Vector3.Transform(helmet.Lens, turn);
                way = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0, -0.12f, 1), turn));
            }

            string key = $"{c.Id.Slot}.{c.Id.Generation}";
            var colour = helmet.Warm ? new Vector3(0.91f, 0.82f, 0.57f) : new Vector3(0.92f, 0.88f, 0.8f);
            lamps.Add(new WorldLight(at + way * 0.4f, colour, 1.6f, 420, WorldLightType.Spot, way, 0.32f, 0.5f, 1,
                WorldLightEffect.None, WorldLightRule.Night, false, 0, "fwe-headlamp", "", "fwe-headlamp/" + key));
            lamps.Add(new WorldLight(at + way * 0.6f, colour, 1.2f, 4, WorldLightType.Point, way, 0, 0, 1,
                WorldLightEffect.None, WorldLightRule.Night, false, 0, "fwe-headlamp-lens", "", "fwe-headlamp-lens/" + key));

            // The lens's glow (short and bright) and the beam (long, faint, fading ahead).
            // The lens: a tracer is a flat streak along its ends, so one along the beam vanishes when the lamp faces the camera; four short
            // arms across the lens, bright at the middle and fading out, make a spot from the front and the side alike.
            var right = Vector3.Cross(way, Vector3.UnitY);
            right = right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;
            var up = Vector3.Cross(right, way);
            var spot = new Vector4(colour * 7.5f, 1f); // HDR, as the laser trails: a plain 1 reads darker than a bright sky
            bool drawn = context.AddTracer(at, at + right * LensGlow, LensGlowWidth, spot);
            drawn &= context.AddTracer(at, at - right * LensGlow, LensGlowWidth, spot);
            drawn &= context.AddTracer(at, at + up * LensGlow, LensGlowWidth, spot);
            drawn &= context.AddTracer(at, at - up * LensGlow, LensGlowWidth, spot);
            drawn &= context.AddTracer(at + way * 0.3f, at + way * 30f, 2.2f, new Vector4(colour * 1.6f, 0.14f));
            if (drawn) s_glows++;
            else s_glowsRefused++;
            s_lastLens = $"{helmet.Name} lens {at.X:0.0} {at.Y:0.0} {at.Z:0.0} (feet {c.Position.X:0.0} {c.Position.Y:0.0} {c.Position.Z:0.0}), way {way.X:0.00} {way.Y:0.00} {way.Z:0.00}"
                         + (LensTracker.Lenses.ContainsKey(c.Id) ? ", tracked" : ", fixed");
        }

        context.Meshes.Lamps(lamps);
        s_shown = lamps.Count > 0;
    }

    /// <summary>
    /// The power armour helmet a look wears (its lens and lamp), or null.
    /// </summary>
    internal static (Vector3 Lens, bool Warm, string Name)? HelmetOf(Meitou.Data.Characters.CharacterAppearance? look)
    {
        if (look is null) return null;
        foreach (var part in look.Parts)
            if (part.Record is { } r && LensTracker.Helmets.TryGetValue(r.StringId, out var helmet)) return helmet;
        return null;
    }

    static bool Same(IReadOnlyDictionary<CharacterId, Vector3> a, Dictionary<CharacterId, Vector3> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (id, lens) in b)
            if (!a.TryGetValue(id, out var other) || other != lens) return false;
        return true;
    }

    static int s_bare;

    static long s_glows, s_glowsRefused;

    /// <summary>
    /// The lens spot: each of its four arms' length and width, in world units (decimetres).
    /// </summary>
    const float LensGlow = 0.6f, LensGlowWidth = 0.6f;
    static string s_lastLens = "";

    /// <summary>
    /// The headlamps' glow for the status line: frames drawn and refused, the last lens.
    /// </summary>
    internal static string LampStatus() => $"lamp glow {s_glows} drawn, {s_glowsRefused} refused; {s_lastLens}"
                                           + (s_bare > 0 ? $"; {s_bare} lit suit(s) without a power armour helmet (no lamp)" : "");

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


    static bool s_shown;
}

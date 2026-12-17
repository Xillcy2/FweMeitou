using System.Buffers.Binary;
using System.Numerics;
using Meitou.Modding;

namespace FweMeitou;

/// <summary>
/// The laser guns' own shot sound (1.2, tester report "laser weapon ... sounds"): the original's three AER9 shots, read at run time from its
/// <c>NoraLaserFX.dll</c> (raw resources #101 to #103: 16-bit mono PCM at 32,000 samples a second, which the original plays in turn, one per shot;
/// the resource numbers, rates and order read offline from the DLL's loader and format table on 2026-12-16). Nothing of the original is shipped;
/// a DLL whose three resources are not exactly the sizes below leaves the sound off. While it is on, the game's crossbow sound under a laser
/// shot is left out (<see cref="ShotSoundPrefix"/>).
/// </summary>
internal static class LaserSound
{
    internal const string FileName = "NoraLaserFX.dll";

    /// <summary>The samples a second of the three shots.</summary>
    internal const int Rate = 32_000;

    /// <summary>The resource numbers of the three shots and each one's size in bytes.</summary>
    internal static readonly (int Id, int Bytes)[] Shots = [(101, 106_786), (102, 108_996), (103, 98_140)];

    static short[][]? s_shots;
    static int s_started, s_next;

    internal static volatile string Note = "not read yet";

    /// <summary>
    /// Shots played (the status line), and crossbow sounds left out under them.
    /// </summary>
    internal static int Played, Muted;

    /// <summary>
    /// Reads the three shots on a background thread (once).
    /// </summary>
    internal static void Start(string? folder)
    {
        if (Interlocked.Exchange(ref s_started, 1) != 0) return;
        if (folder is null)
        {
            Note = "off: the original's folder was not found";
            return;
        }

        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path))
        {
            Note = $"off: {FileName} is missing";
            return;
        }

        Note = "reading";
        Task.Run(() =>
        {
            try
            {
                var shots = Read(File.ReadAllBytes(path), out string why);
                s_shots = shots;
                Note = shots is null ? "off: " + why : $"3 shots of {FileName} ({shots.Sum(x => x.Length) / (double)Rate:0.0} s)";
            }
            catch (Exception e)
            {
                Note = $"off: {FileName} could not be read ({e.GetType().Name}: {e.Message})";
            }
        });
    }

    /// <summary>
    /// The three shots' samples from the DLL's bytes, or null with the reason (a resource missing or of another size).
    /// </summary>
    internal static short[][]? Read(byte[] dll, out string why)
    {
        why = "";
        var found = new short[Shots.Length][];
        for (int k = 0; k < Shots.Length; k++)
        {
            var (id, bytes) = Shots[k];
            if (Resource(dll, 10, id) is not { } at)
            {
                why = $"resource {id} is not in {FileName} (the original changed)";
                return null;
            }

            if (at.Size != bytes)
            {
                why = $"resource {id} is {at.Size} bytes, not the {bytes} this port was made for (the original changed)";
                return null;
            }

            var samples = new short[bytes / 2];
            Buffer.BlockCopy(dll, at.Offset, samples, 0, samples.Length * 2);
            if (!BitConverter.IsLittleEndian)
                for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReverseEndianness(samples[i]);
            found[k] = samples;
        }

        return found;
    }

    /// <summary>
    /// Where a resource of <paramref name="type"/> numbered <paramref name="id"/> is in a PE file's bytes (its first language), or null. Bounds are
    /// checked everywhere: a damaged file gives null, never an exception.
    /// </summary>
    internal static (int Offset, int Size)? Resource(byte[] pe, int type, int id)
    {
        try
        {
            if (pe.Length < 0x40 || pe[0] != 'M' || pe[1] != 'Z') return null;
            int nt = I32(pe, 0x3C);
            if (nt < 0 || nt + 24 > pe.Length || I32(pe, nt) != 0x4550) return null;
            int sections = U16(pe, nt + 6), optional = U16(pe, nt + 20), opt = nt + 24;
            int magic = U16(pe, opt);
            int dirs = opt + (magic == 0x20B ? 112 : magic == 0x10B ? 96 : -1);
            if (dirs < opt) return null;
            int rsrcRva = I32(pe, dirs + 2 * 8);
            if (rsrcRva <= 0) return null;

            // RVA to file offset through the section table.
            int table = opt + optional;
            int Offset(int rva)
            {
                for (int i = 0; i < sections; i++)
                {
                    int sec = table + i * 40;
                    int va = I32(pe, sec + 12), raw = I32(pe, sec + 16), ptr = I32(pe, sec + 20);
                    int size = Math.Max(raw, I32(pe, sec + 8));
                    if (rva >= va && rva < va + size) return rva - va + ptr;
                }

                return -1;
            }

            int root = Offset(rsrcRva);
            if (root < 0) return null;

            // Type, then id, then the first language: each a directory of entries (8 bytes: name or id, then data or subdirectory).
            int? Entry(int dir, int? want)
            {
                int named = U16(pe, dir + 12), ids = U16(pe, dir + 14);
                for (int e = 0; e < named + ids; e++)
                {
                    int at = dir + 16 + e * 8;
                    uint name = (uint)I32(pe, at), data = (uint)I32(pe, at + 4);
                    if (want is not null && ((name & 0x8000_0000) != 0 || name != (uint)want)) continue;
                    return (int)(data & 0x7FFF_FFFF) | ((data & 0x8000_0000) != 0 ? int.MinValue : 0);
                }

                return null;
            }

            if (Entry(root, type) is not { } t || t >= 0) return null;
            if (Entry(root + (t & 0x7FFF_FFFF), id) is not { } n || n >= 0) return null;
            if (Entry(root + (n & 0x7FFF_FFFF), null) is not { } l || l < 0) return null;
            int leaf = root + l;
            int dataRva = I32(pe, leaf), dataSize = I32(pe, leaf + 4);
            int offset = Offset(dataRva);
            if (offset < 0 || dataSize <= 0 || offset + dataSize > pe.Length) return null;
            return (offset, dataSize);
        }
        catch (IndexOutOfRangeException)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at, 4));

    static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at, 2));

    /// <summary>
    /// The next shot (the three in turn, as the original), played once at <paramref name="at"/>; false when the sound is off or not read yet.
    /// </summary>
    internal static bool Play(ModContext c, Vector3 at)
    {
        if (s_shots is not { } shots) return false;

        var samples = shots[s_next++ % shots.Length];
        if (Sounds.Once(c, samples, Rate, at, -2f, 900) is null) return false;

        Played++;
        return true;
    }

    /// <summary>
    /// Whether the shot sounds are read and on (then the crossbow sound under a laser shot is left out).
    /// </summary>
    internal static bool Ready => s_shots is not null && Options.Current.Enabled && Options.Current.Sounds && Options.Current.LaserBeams;

    /// <summary>
    /// The characters whose last shot was a laser's (host thread; their crossbow sound is left out). Kept per character until it fires something
    /// else.
    /// </summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<Meitou.Simulation.CharacterId, byte> LaserShooters = new();

    /// <summary>
    /// <c>Meitou.Game.Audio.CharacterAudio.PlayCombatSound(CharacterSounds, in SoundEvent, Vector3)</c>, or null.
    /// </summary>
    internal static System.Reflection.MethodBase? ShotSoundTarget() =>
        HarmonyLib.AccessTools.TypeByName("Meitou.Game.Audio.CharacterAudio") is { } audio
            ? HarmonyLib.AccessTools.Method(audio, "PlayCombatSound")
            : null;

    /// <summary>
    /// Before the game plays a combat sound: a shot by a character firing a laser plays no crossbow sound (the port plays the laser's own).
    /// </summary>
    public static bool ShotSoundPrefix(ref Meitou.Simulation.SoundEvent e)
    {
        try
        {
            if (e.Kind != Meitou.Simulation.SoundKind.Shot || !Ready || !LaserShooters.ContainsKey(e.Subject)) return true;

            Muted++;
            return false;
        }
        catch
        {
            return true;
        }
    }
}

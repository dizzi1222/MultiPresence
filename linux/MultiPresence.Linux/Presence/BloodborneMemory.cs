using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MultiPresence.Presence;

/// <summary>What the running game says about the local hunter.</summary>
/// <param name="Map">Packed map id: area in bits 24..31, block in bits 16..23 (0x18010000 is m24_01).</param>
/// <param name="Boss">NpcName id on the boss health bar, or 0 outside a boss fight.</param>
internal sealed record BloodborneStatus(
    uint Map, int Hp, int MaxHp, int Level, long Echoes, int Insight, int Boss);

/// <summary>
/// Reads Bloodborne 1.09 running under bbport, which loads the game image at its PS4 address
/// without relocating it. Read-only.
///
/// The 1.09 layout was documented by bbhost (github.com/droogie/bbhost), Lantern Engine
/// (github.com/Awakenchan/LanternEngine) and Hunter's Atlas (github.com/MikeTat1988/HuntersAtlas).
/// This reader is written from those facts; no code of theirs is included.
/// </summary>
internal static class BloodborneMemory
{
    public const ulong Image = 0x8_0000_0000;

    /// <summary>Reads exactly destination.Length bytes of the game, or returns false.</summary>
    public delegate bool Reader(ulong address, Span<byte> destination);

    //Singletons, relative to the image

    private const ulong WorldChrMan = 0x553e878;
    private const ulong GameDataMan = 0x553b130;
    private const ulong BossGauge = 0x5562878;

    //Fields

    private const ulong MainPlayer = 0x60;
    private const ulong ChrModules = 0x3b0;
    private const ulong ChrMap = 0x3f8;
    private const ulong DataModule = 0x20;
    private const ulong LiveHp = 0xf8;
    private const ulong LiveMaxHp = 0xfc;
    private const ulong LocalRecord = 0x08;
    private const ulong RecordLevel = 0x90;
    private const ulong RecordEchoes = 0x94;
    private const ulong RecordInsight = 0x84;
    private const ulong GaugeId = 0x1658;
    private const ulong GaugeTarget = 0x165c;
    private const ulong GaugeStride = 0x14;
    private const int GaugeSlots = 3;

    /// <summary>
    /// The instructions that fill the boss gauge. They only match the 1.09 executable, so a
    /// different version is never read with these offsets.
    /// </summary>
    private static readonly (ulong Offset, byte[] Bytes)[] Fingerprint =
    [
        (0x131ef44, [0x4c, 0x8b, 0x3d, 0x2d, 0x39, 0x24, 0x04]),
        (0x131ef59, [0x48, 0x63, 0xcb, 0x8b, 0x40, 0x08, 0x48, 0x8d, 0x0c, 0x89, 0x41, 0x89, 0x84, 0x8f, 0x5c, 0x16, 0x00, 0x00])
    ];

    public static bool IsSupported(Reader read)
    {
        foreach (var (offset, expected) in Fingerprint)
        {
            var actual = new byte[expected.Length];
            if (!read(Image + offset, actual) || !actual.AsSpan().SequenceEqual(expected))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Null at the title screen, in a loading screen, or when the values make no sense.</summary>
    public static BloodborneStatus? Read(Reader read)
    {
        var player = Pointer(read, Pointer(read, Image + WorldChrMan) + MainPlayer);
        var record = Pointer(read, Pointer(read, Image + GameDataMan) + LocalRecord);
        if (player == 0 || record == 0)
        {
            return null;
        }

        var data = Pointer(read, Pointer(read, player + ChrModules) + DataModule);
        var map = Value<uint>(read, player + ChrMap);
        var hp = Value<int>(read, data + LiveHp);
        var maxHp = Value<int>(read, data + LiveMaxHp);
        var level = Value<int>(read, record + RecordLevel);
        var echoes = Value<uint>(read, record + RecordEchoes);
        var insight = Value<int>(read, record + RecordInsight);
        if (map is not { } place || hp is not { } health || maxHp is not { } maximum ||
            level is not { } rank || echoes is not { } blood || insight is not { } sight)
        {
            return null;
        }

        var area = place >> 24;
        if (area is < 21 or > 36 || rank is < 1 or > 999 || maximum is < 1 or > 100_000 ||
            health < 0 || health > maximum || sight is < 0 or > 999)
        {
            return null;
        }

        return new BloodborneStatus(place, health, maximum, rank, blood, sight, Boss(read));
    }

    /// <summary>The first used slot of the boss health bar the HUD is showing.</summary>
    private static int Boss(Reader read)
    {
        var gauge = Pointer(read, Image + BossGauge);
        if (gauge == 0)
        {
            return 0;
        }

        for (var slot = 0UL; slot < GaugeSlots; slot++)
        {
            var target = Value<int>(read, gauge + GaugeTarget + slot * GaugeStride);
            var id = Value<int>(read, gauge + GaugeId + slot * GaugeStride);
            if (target is { } entity && entity != -1 && id is > 0)
            {
                return id.Value;
            }
        }

        return 0;
    }

    private static ulong Pointer(Reader read, ulong address) => Value<ulong>(read, address) ?? 0;

    private static T? Value<T>(Reader read, ulong address)
        where T : unmanaged
    {
        if (address < 0x10000)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[Unsafe.SizeOf<T>()];
        return read(address, bytes) ? MemoryMarshal.Read<T>(bytes) : null;
    }
}

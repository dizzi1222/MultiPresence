using DiscordRPC;
using MultiPresence;
using MultiPresence.App;
using MultiPresence.Linux.Tests;
using MultiPresence.Platform;
using MultiPresence.Presence;
using MultiPresence.Runtime;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("linux")]

// Everything runs in a temporary home: no real configuration, and no real Discord, since the
// IPC library looks for its socket under XDG_RUNTIME_DIR.
var temporary = Directory.CreateTempSubdirectory("multipresence-tests-").FullName;
var runtime = Path.Combine(temporary, "run");
Directory.CreateDirectory(runtime);
foreach (var (name, value) in new[]
{
    ("HOME", Path.Combine(temporary, "home")), ("XDG_DATA_HOME", Path.Combine(temporary, "home/.local/share")),
    ("XDG_CONFIG_HOME", Path.Combine(temporary, "home/.config")), ("XDG_RUNTIME_DIR", runtime),
    ("TMPDIR", runtime), ("TMP", runtime), ("TEMP", runtime)
})
{
    Environment.SetEnvironmentVariable(name, value);
}

var failures = 0;
var passed = 0;
var children = new List<System.Diagnostics.Process>();

async Task Check(string name, Func<Task> test)
{
    try
    {
        await test();
        passed++;
        Console.WriteLine($"ok    {name}");
    }
    catch (Exception exception)
    {
        failures++;
        Console.WriteLine($"FAIL  {name}: {exception.GetType().Name}: {exception.Message}");
    }
}

static void Expect(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static async Task Until(Func<bool> condition, string message, int seconds = 12)
{
    for (var attempt = 0; attempt < seconds * 20; attempt++)
    {
        if (condition())
        {
            return;
        }

        await Task.Delay(50);
    }

    throw new TimeoutException(message);
}

// A stand-in game: the "sleep" program under the game's file name.
System.Diagnostics.Process Spawn(string fileName, IDictionary<string, string>? environment = null)
{
    var folder = Path.Combine(temporary, "Fake Games");
    Directory.CreateDirectory(folder);
    var program = Path.Combine(folder, fileName);
    if (!File.Exists(program))
    {
        File.Copy("/usr/bin/sleep", program);
        File.SetUnixFileMode(program, (UnixFileMode)0b111_101_101);
    }

    var start = new System.Diagnostics.ProcessStartInfo(program, "60");
    foreach (var (key, value) in environment ?? new Dictionary<string, string>())
    {
        start.Environment[key] = value;
    }

    var child = System.Diagnostics.Process.Start(start)!;
    children.Add(child);
    Thread.Sleep(150);
    ProcFs.Invalidate();
    return child;
}

static void Stop(System.Diagnostics.Process child)
{
    child.Kill();
    child.WaitForExit();
    ProcFs.Invalidate();
}

// A stand-in for VIctory xmem: Wine names the process after victory.exe (argv[0]) and the game
// is only an argument. "tail -f" stays alive and ignores the file that does not exist.
System.Diagnostics.Process SpawnVictory()
{
    var start = new System.Diagnostics.ProcessStartInfo("/bin/bash");
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("exec -a \"$0\" tail -f /dev/null \"$1\" >/dev/null 2>&1");
    start.ArgumentList.Add(@"Z:\Fake Games\VIctory xmem\release\victory.exe");
    start.ArgumentList.Add(@"Z:\Fake Games\GTA6\game_scarlett_master.exe");
    var child = System.Diagnostics.Process.Start(start)!;
    children.Add(child);
    Thread.Sleep(300);
    ProcFs.Invalidate();
    return child;
}

// A stand-in for the Nadare launch of Azur Promilia (JP): Wine names the process after the Windows
// path it was started with, and that path has spaces. "tail" only keeps the process alive.
System.Diagnostics.Process SpawnAzurPromilia()
{
    var start = new System.Diagnostics.ProcessStartInfo("/bin/bash");
    start.ArgumentList.Add("-c");
    start.ArgumentList.Add("exec -a \"$0\" tail -f /dev/null >/dev/null 2>&1");
    start.ArgumentList.Add(@"S:\Nadare\Azur Promilia (JP)\install\AzurPromiliaJP.exe");
    var child = System.Diagnostics.Process.Start(start)!;
    children.Add(child);
    Thread.Sleep(300);
    ProcFs.Invalidate();
    return child;
}

// Sets the AppId of the Azur Promilia (JP) template in the data folder, as the player does by hand.
static void SetAzurAppId(string appId)
{
    Paths.Prepare();
    var config = Path.Combine(Paths.ConfigFolder, "Azur Promilia (JP).json");
    File.WriteAllText(config, Regex.Replace(File.ReadAllText(config), "\"AppId\": \"[^\"]*\"", $"\"AppId\": \"{appId}\""));
}

static string RepositoryRoot([CallerFilePath] string source = "") =>
    Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", ".."));

var alreadyRunning = PresenceController.Detect();
Paths.Prepare();

await Check("process names follow Windows", () =>
{
    Expect(ProcFs.NameFor(@"C:\Games\KINGDOM HEARTS III.exe") == "KINGDOM HEARTS III", "Windows path");
    Expect(ProcFs.NameFor(@"S:\Nadare\Azur Promilia (JP)\install\AzurPromiliaJP.exe") == "AzurPromiliaJP", "Windows path with spaces");
    Expect(ProcFs.NameFor("/games/Sekiro/sekiro.exe") == "sekiro", "Unix path");
    Expect(ProcFs.NameFor("bin/bb-probe") == "bb-probe", "native");
    var region = ProcFs.ParseRegion("7ff600000000-7ff600001000 r-xp 00000000 08:01 12  /a b/Game.exe")!.Value;
    Expect(region.Path == "/a b/Game.exe" && region.Executable && region.Start == 0x7ff600000000, "maps line");
    return Task.CompletedTask;
});

await Check("VIctory xmem: only the process that runs the game answers to its name", () =>
{
    const string victory = @"Z:\games\VIctory\release\victory.exe";
    const string game = @"Z:\games\GTA6\game_scarlett_master.exe";
    static bool Answers(params string[] argv) => ProcFs.IsVictoryGame(ProcFs.NameFor(argv[0]), argv);
    Expect(Answers(victory, "run", game, "--execute", "--console", "series-x"), "the game process");
    Expect(!Answers(victory, "warm", "--these", "83799,78411"), "warm worker: same name, no game");
    Expect(!Answers("start.exe", "/exec", victory, "run", game), "start.exe wrapper");
    Expect(!Answers("systemd-inhibit", "--what=sleep:idle", "--", victory, "run", game), "inhibitor wrapper");
    Expect(!Answers("bash", "-c", "pgrep -af game_scarlett_master"), "a shell that only mentions the game");
    return Task.CompletedTask;
});

await Check("a process start time is the boot time plus its clock ticks", () =>
{
    var boot = new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
    Expect(ProcFs.StartedAt(360_050, boot) == new DateTime(2026, 12, 5, 11, 0, 0, 500, DateTimeKind.Utc), "100 ticks a second");
    Expect(ProcFs.TryStat(Environment.ProcessId, out _, out var ticks), "own stat unreadable");
    var own = System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
    Expect(ProcFs.StartedAt(ticks) is { } started && Math.Abs((started - own).TotalSeconds) < 3, "start time of this very process");
    return Task.CompletedTask;
});

await Check("no shared code reaches the .NET Process class", () =>
{
    // Upstream merges must keep resolving "Process" to the Linux one.
    using var stream = File.OpenRead(typeof(PresenceController).Assembly.Location);
    using var image = new PEReader(stream);
    var metadata = image.GetMetadataReader();
    var allowed = new[] { "Start", "GetProcessById", "Kill", "get_StandardOutput", "WaitForExit" };
    var used = metadata.MemberReferences
        .Select(metadata.GetMemberReference)
        .Where(member => member.Parent.Kind == HandleKind.TypeReference)
        .Select(member => (Type: metadata.GetTypeReference((TypeReferenceHandle)member.Parent), Member: metadata.GetString(member.Name)))
        .Where(pair => metadata.GetString(pair.Type.Namespace) == "System.Diagnostics" &&
            metadata.GetString(pair.Type.Name) is "Process" or "ProcessModule")
        .Select(pair => pair.Member)
        .Distinct()
        .ToArray();
    Expect(used.All(allowed.Contains), "unexpected members: " + string.Join(", ", used.Except(allowed)));
    return Task.CompletedTask;
});

await Check("reads another process like Windows does", () =>
{
    var child = Spawn("sekiro.exe");
    try
    {
        var game = MultiPresence.Process.GetProcessesByName("sekiro").Single(candidate => candidate.Id == child.Id);
        var module = game.MainModule ?? throw new InvalidOperationException("no main module");
        Expect(module.ModuleName == "sekiro.exe", module.ModuleName);
        Expect(module.FileName.EndsWith(@"\Fake Games\sekiro.exe", StringComparison.Ordinal), module.FileName);
        Expect(module.ModuleMemorySize > 0x1000, "size");

        Hypervisor.AttachProcess(game);
        Expect(Hypervisor.Read<uint>(0) == 0x464C457F, "module header");
        var found = (ulong)Hypervisor.FindSignature("7F 45 4C 46 02 ?? 01").ToInt64();
        Expect(found != 0 && Hypervisor.Read<byte>(found, true) == 0x7F, "signature scan");
        Expect(!Hypervisor.TryRead<int>(16, out _, absolute: true), "unmapped address must fail");
        try
        {
            Hypervisor.Write(0, 0);
            throw new InvalidOperationException("writing must be refused");
        }
        catch (UnauthorizedAccessException)
        {
        }

        Stop(child);
        Expect(game.HasExited && !Hypervisor.IsAttached, "exit not seen");
    }
    finally
    {
        Hypervisor.DetachProcess();
    }

    return Task.CompletedTask;
});

await Check("PE image size and version info", () =>
{
    var path = Path.Combine(temporary, "mapped.dll");
    var image = new byte[0x2000];
    image[0] = (byte)'M';
    image[1] = (byte)'Z';
    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), 0x80);
    BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x80 + 0x50), 0x7000);
    File.WriteAllBytes(path, image);
    using var mapping = MemoryMappedFile.CreateFromFile(path, FileMode.Open);
    using var view = mapping.CreateViewAccessor(0, image.Length);
    var module = MultiPresence.Process.GetProcessById(Environment.ProcessId).Modules.Single(m => m.ModuleName == "mapped.dll");
    Expect(module.ModuleMemorySize == 0x7000, $"SizeOfImage read as 0x{module.ModuleMemorySize:X}");

    var version = PeVersionInfo.Read(typeof(PresenceController).Assembly.Location).ProductVersion;
    Expect(version?.StartsWith(Updater.Current.ToString(), StringComparison.Ordinal) == true, $"version '{version}'");
    return Task.CompletedTask;
});

await Check("every template the integrations ask for exists", () =>
{
    var missing = Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "MultiPresence"), "*.cs", SearchOption.AllDirectories)
        .SelectMany(file => Regex.Matches(File.ReadAllText(file), "\"(Assets/[Cc]onfig/[^\"]+\\.json)\""))
        .Select(static match => match.Groups[1].Value)
        .Distinct()
        .Where(static relative => !File.Exists(Path.GetFullPath(relative, AppContext.BaseDirectory)))
        .ToArray();
    // Upstream names this template "Ys I Chronicles+.json": it is missing on Windows too.
    var unexpected = missing.Where(static name => !name.EndsWith("/Ys I Chronicles.json", StringComparison.Ordinal)).ToArray();
    Expect(unexpected.Length == 0, string.Join(", ", unexpected));
    return Task.CompletedTask;
});

foreach (var (label, folder) in new[] { ("native", runtime), ("Flatpak", Path.Combine(runtime, "app/com.discordapp.Discord")) })
{
    await Check($"publishes to a {label} Discord socket and takes the card down", async () =>
    {
        using var discord = new FakeDiscord(folder);
        Expect(Session.DiscordSocket()?.StartsWith(folder, StringComparison.Ordinal) == true, "socket not found");
        var client = new MultiPresence.DiscordRpcClient("1559032305669115985");
        client.Initialize();
        client.SetPresence(new RichPresence { Details = "Test", State = label });
        await Until(() => discord.States.Contains(label), "no activity received");
        await Until(() => PresenceStatus.Link == DiscordLink.Connected, "never connected");
        Expect(PresenceStatus.Card?.State == label, "card not recorded");
        PresenceStatus.ClearAll();
        Expect(PresenceStatus.Card is null, "card kept");
    });
}

await Check("edition from the variables or the data folder", () =>
{
    Expect(BB.EditionFrom("oficial", null) == "oficial", "variable");
    Expect(BB.EditionFrom(null, "/home/a/.local/share/bbport-atlas/out/boot.bin") == "atlas", "atlas folder");
    Expect(BB.EditionFrom(null, "/home/a/.local/share/bbport") == "oficial", "official folder");
    Expect(BB.EditionFrom(null, "--patches") is null, "unrelated");
    return Task.CompletedTask;
});

// A fake game memory with the 1.09 shape: the same chain of pointers the reader follows.
static FakeMemory Hunter(uint map, int hp, int boss)
{
    const ulong image = BloodborneMemory.Image;
    var memory = new FakeMemory();
    memory.Put(image + 0x131ef44, [0x4c, 0x8b, 0x3d, 0x2d, 0x39, 0x24, 0x04]);
    memory.Put(image + 0x131ef59, [0x48, 0x63, 0xcb, 0x8b, 0x40, 0x08, 0x48, 0x8d, 0x0c, 0x89, 0x41, 0x89, 0x84, 0x8f, 0x5c, 0x16, 0x00, 0x00]);
    memory.Put(image + 0x553e878, 0x1000_0000UL);   // WorldChrMan
    memory.Put(0x1000_0060UL, 0x2000_0000UL);         // main player
    memory.Put(image + 0x553b130, 0x3000_0000UL);   // GameDataMan
    memory.Put(0x3000_0008UL, 0x3100_0000UL);         // local record
    memory.Put(0x2000_03b0UL, 0x4000_0000UL);         // modules
    memory.Put(0x4000_0020UL, 0x4100_0000UL);         // data module
    memory.Put(0x2000_03f8UL, map);
    memory.Put(0x4100_00f8UL, hp);
    memory.Put(0x4100_00fcUL, 600);
    memory.Put(0x3100_0090UL, 12);
    memory.Put(0x3100_0094UL, 12480u);
    memory.Put(0x3100_0084UL, 9);
    memory.Put(image + 0x5562878, 0x5000_0000UL);   // HUD gauge
    memory.Put(0x5000_165cUL, -1);                    // slot 0 free
    memory.Put(0x5000_1658UL, 0);
    memory.Put(0x5000_165cUL + 0x14, boss > 0 ? 2410800 : -1);
    memory.Put(0x5000_1658UL + 0x14, boss);
    return memory;
}

await Check("reads area, health and the boss bar from the 1.09 layout", () =>
{
    var memory = Hunter(0x18010000, 320, 500000);
    Expect(BloodborneMemory.IsSupported(memory.Read), "1.09 not recognised");
    var status = BloodborneMemory.Read(memory.Read) ?? throw new InvalidOperationException("nothing read");
    Expect(status == new BloodborneStatus(0x18010000, 320, 600, 12, 12480, 9, 500000), status.ToString());
    Expect(BloodborneMemory.Read(Hunter(0x18010000, 320, 0).Read)!.Boss == 0, "boss without a bar");
    Expect(BloodborneMemory.Read(Hunter(0x18010000, 700, 0).Read) is null, "hp above the maximum accepted");
    Expect(BloodborneMemory.Read(Hunter(0xffffffff, 320, 0).Read) is null, "bad map accepted");
    Expect(BloodborneMemory.Read(new FakeMemory().Read) is null, "read without a player");
    memory.Put(BloodborneMemory.Image + 0x131ef44, [0x90]);
    Expect(!BloodborneMemory.IsSupported(memory.Read), "another version accepted");
    return Task.CompletedTask;
});

await Check("card for each situation, rendered with the new templates", () =>
{
    var updater = new DiscordStatusUpdater("Assets/config/Bloodborne.json");
    (string Details, string State) Render(bool inGame, bool readable, BloodborneStatus? status)
    {
        var card = BB.Describe(inGame, readable, status, "Hunter's Atlas");
        return (updater.UpdateDetails("Bloodborne", card.Placeholders, card.Template),
            updater.UpdateState("Bloodborne", card.Placeholders, card.Template));
    }

    var world = new BloodborneStatus(0x18010000, 320, 600, 12, 12480, 9, 0);
    Expect(Render(true, true, world) == ("Central Yharnam", "Level 12 · HP 320/600 · Hunter's Atlas"), Render(true, true, world).ToString());
    var fight = world with { Boss = 271000 };
    Expect(Render(true, true, fight) == ("Fighting Father Gascoigne", "Central Yharnam · HP 320/600 · Level 12"), Render(true, true, fight).ToString());
    Expect(Render(true, true, world with { Boss = 12345 }).Details == "Fighting a foe", "unknown boss");
    Expect(Render(true, true, null) == ("Bloodborne", "In Menus · Hunter's Atlas"), "menus");
    Expect(Render(true, false, null) == ("Bloodborne", "In Game · Hunter's Atlas"), "unreadable");
    Expect(Render(false, false, null) == ("Bloodborne", "At Launcher · Hunter's Atlas"), "launcher");
    Expect(BloodborneNames.Area(0x15000000) == "Hunter's Dream" && BloodborneNames.Area(0x15010000) == "Abandoned Old Workshop", "areas");
    return Task.CompletedTask;
});

await Check("changes of place publish at once, health only every few seconds", () =>
{
    var throttle = new PresenceThrottle(TimeSpan.FromSeconds(5));
    Expect(throttle.Allows("a", 0) && !throttle.Allows("a", 3000), "same place twice");
    Expect(throttle.Allows("b", 3500), "new place held back");
    Expect(throttle.Allows("b", 9000), "never refreshed");
    return Task.CompletedTask;
});

await Check("the untouched 1.0.0 template is replaced, an edited one kept", () =>
{
    var installed = Path.Combine(Paths.ConfigFolder, "Bloodborne.json");
    var old = File.ReadAllBytes(Path.Combine(RepositoryRoot(), "linux/MultiPresence.Linux.Tests/Fixtures/Bloodborne-1.0.0.json"));
    File.WriteAllBytes(installed, old);
    Paths.Prepare();
    Expect(File.ReadAllText(installed).Contains("\"Boss\""), "old default kept");
    var edited = old.Append((byte)' ').ToArray();
    File.WriteAllBytes(installed, edited);
    Paths.Prepare();
    Expect(File.ReadAllBytes(installed).SequenceEqual(edited), "player's template replaced");
    File.Delete(installed);
    Paths.Prepare();
    return Task.CompletedTask;
});

if (alreadyRunning is null)
{
    foreach (var (data, label) in new[] { ("bbport-atlas", "In Game · Hunter's Atlas"), ("bbport", "In Game · Official") })
    {
        await Check($"detects Bloodborne and publishes '{label}'", async () =>
        {
            using var discord = new FakeDiscord(runtime);
            using var controller = new PresenceController(static _ => { });
            var game = Spawn("bb-probe", new Dictionary<string, string>
            {
                ["BB_DATA_DIR"] = Path.Combine(temporary, "home/.local/share", data)
            });
            await controller.TickAsync();
            Expect(controller.Game?.GameName == "Bloodborne", controller.Game?.GameName ?? "nothing detected");
            await Until(() => discord.States.Contains(label), "states: " + string.Join(" | ", discord.States));
            Stop(game);
            await Until(() => !PresenceRuntime.HasActiveLoops && PresenceStatus.Card is null, "card not taken down after exit");
        });
    }

    await Check("a blacklisted game is not published", async () =>
    {
        using var discord = new FakeDiscord(runtime);
        using var controller = new PresenceController(static _ => { });
        controller.SetBlocked("Bloodborne", true);
        var game = Spawn("bb-probe");
        await controller.TickAsync();
        await Task.Delay(500);
        Expect(controller.Game?.GameName == "Bloodborne" && !PresenceRuntime.HasActiveLoops && discord.States.Count == 0, "published anyway");
        controller.SetBlocked("Bloodborne", false);
        Stop(game);
    });

    await Check("GTA VI under VIctory xmem: detected, kept publishing while it runs, card taken down on exit", async () =>
    {
        // Polling fast, so a loop that dies at once cannot hide inside the wait below.
        var interval = PresenceRuntime.PollInterval;
        PresenceRuntime.PollInterval = TimeSpan.FromMilliseconds(250);
        System.Diagnostics.Process? game = null;
        try
        {
            using var discord = new FakeDiscord(runtime);
            using var controller = new PresenceController(static _ => { });
            game = SpawnVictory();
            await controller.TickAsync();
            Expect(controller.Game?.GameName == "Grand Theft Auto VI", controller.Game?.GameName ?? "nothing detected");
            await Until(() => discord.States.Any(static state => state is not null), "nothing published");
            await Task.Delay(2000);
            Expect(PresenceRuntime.HasActiveLoops && PresenceStatus.Card is not null, "the loop stopped while the game was running");
            Expect(discord.States.Contains("In Game · VIctory xmem"), "states: " + string.Join(" | ", discord.States));
            Expect(discord.States.All(static state => state?.Contains('{') != true), "placeholder left unfilled: " + string.Join(" | ", discord.States));
            Stop(game);
            await Until(() => !PresenceRuntime.HasActiveLoops && PresenceStatus.Card is null, "card not taken down after exit");
        }
        finally
        {
            PresenceRuntime.PollInterval = interval;
            if (game is { HasExited: false })
            {
                // A failed check must not leave the stand-in for the next one to detect.
                Stop(game);
            }
        }
    });

    await Check("Azur Promilia (JP) under Nadare: detected, nothing published without an AppId", async () =>
    {
        SetAzurAppId("");
        using var discord = new FakeDiscord(runtime);
        using var controller = new PresenceController(static _ => { });
        var game = SpawnAzurPromilia();
        try
        {
            await controller.TickAsync();
            Expect(controller.Game?.GameName == "Azur Promilia (JP)", controller.Game?.GameName ?? "nothing detected");
            await Task.Delay(500);
            Expect(!PresenceRuntime.HasActiveLoops && discord.States.Count == 0, "published without an AppId");
        }
        finally
        {
            if (!game.HasExited)
            {
                Stop(game);
            }
        }
    });

    await Check("Azur Promilia (JP) with an AppId: publishes 'In Game', card taken down on exit", async () =>
    {
        // The AppId the player sets in the data folder; this check uses a stand-in value.
        SetAzurAppId("1562392149192871977");
        var config = Path.Combine(Paths.ConfigFolder, "Azur Promilia (JP).json");
        using var discord = new FakeDiscord(runtime);
        using var controller = new PresenceController(static _ => { });
        var game = SpawnAzurPromilia();
        try
        {
            await controller.TickAsync();
            Expect(controller.Game?.GameName == "Azur Promilia (JP)", controller.Game?.GameName ?? "nothing detected");
            await Until(() => discord.States.Contains("In Game"), "states: " + string.Join(" | ", discord.States));
            Stop(game);
            await Until(() => !PresenceRuntime.HasActiveLoops && PresenceStatus.Card is null, "card not taken down after exit");
        }
        finally
        {
            if (!game.HasExited)
            {
                Stop(game);
            }

            File.Delete(config);
            Paths.Prepare();
        }
    });

    await Check("detects a Steam game by its .exe, and not Elden Ring under anti-cheat", () =>
    {
        var elden = Spawn("eldenring.exe");
        var guard = Spawn("start_protected_game.exe");
        Expect(PresenceController.Detect() is null, "Elden Ring detected while protected");
        Stop(guard);
        Expect(PresenceController.Detect()?.GameName == "Elden Ring", "Elden Ring not detected");
        Stop(elden);
        var sekiro = Spawn("sekiro.exe");
        Expect(PresenceController.Detect()?.GameName == "Sekiro", "Sekiro not detected");
        Stop(sekiro);
        return Task.CompletedTask;
    });
}
else
{
    Console.WriteLine($"skip  detection tests: {alreadyRunning.GameName} is running (close it to run them)");
}

await Check("only one instance; the second asks the first to show", async () =>
{
    var shown = 0;
    using var first = SingleInstance.TryAcquire() ?? throw new InvalidOperationException("first refused");
    first.ShowRequested += () => shown++;
    Expect(SingleInstance.TryAcquire() is null, "second accepted");
    await Until(() => shown == 1, "not asked to show");
});

await Check("update selection and checksums", () =>
{
    const string releases = """
        [{"tag_name":"bloodborne-presence-v0.1.0","draft":false,"html_url":"x","assets":[]},
         {"tag_name":"linux-v1.2.0","draft":false,"html_url":"page","assets":[
            {"name":"MultiPresence-x86_64.AppImage","browser_download_url":"https://example.invalid/a"},
            {"name":"SHA256SUMS.txt","browser_download_url":"https://example.invalid/s"}]},
         {"tag_name":"linux-v1.3.0","draft":true,"html_url":"x","assets":[]},
         {"tag_name":"01.11.2026","draft":false,"html_url":"x","assets":[]}]
        """;
    using var document = JsonDocument.Parse(releases);
    Expect(Updater.Newest(document.RootElement, new Version(1, 0, 0))?.Version == new Version(1, 2, 0), "newest");
    Expect(Updater.Newest(document.RootElement, new Version(1, 2, 0)) is null, "not newer");
    Expect(Updater.ChecksumFor("abc  other\ndef  MultiPresence-x86_64.AppImage\n", "MultiPresence-x86_64.AppImage") == "def", "checksum");
    return Task.CompletedTask;
});

await Check("menu entries keep what the player hid", () =>
{
    var path = Path.Combine(temporary, "entry.desktop");
    File.WriteAllText(path, "[Desktop Entry]\nName=Old\nNoDisplay=true\n");
    Desktop.WriteEntry(path, "[Desktop Entry]\nName=New\n");
    Expect(File.ReadAllText(path) == "[Desktop Entry]\nName=New\nNoDisplay=true\n", File.ReadAllText(path));
    Expect(Desktop.Quote("/a b/$x") == "\"/a b/\\$x\"", Desktop.Quote("/a b/$x"));
    return Task.CompletedTask;
});

await Check("menu entries keep the desktop actions the player added", () =>
{
    var path = Path.Combine(temporary, "actions.desktop");
    File.WriteAllText(path, "[Desktop Entry]\nName=Old\nActions=Game;\n\n[Desktop Action Game]\nName=Game\nExec=game\nNoDisplay=true\n");
    Desktop.WriteEntry(path, "[Desktop Entry]\nName=New\n");
    var expected = "[Desktop Entry]\nName=New\nActions=Game;\n\n[Desktop Action Game]\nName=Game\nExec=game\nNoDisplay=true\n";
    Expect(File.ReadAllText(path) == expected, File.ReadAllText(path));
    return Task.CompletedTask;
});

await Check("autostart, uninstall and replacing the old presence with nothing there yet", () =>
{
    Desktop.SetAutostart(false);
    Desktop.Uninstall();
    if (Desktop.OldPresenceFound)
    {
        // A real one is running: replacing it would stop it.
        Console.WriteLine("skip  replacing: Bloodborne Presence is running on this machine");
        return Task.CompletedTask;
    }

    var old = Path.Combine(temporary, "home/.config/autostart/bloodborne-presence.desktop");
    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
    File.WriteAllText(old, "[Desktop Entry]\nName=Bloodborne Presence\n");
    Expect(Desktop.OldPresenceFound, "old presence not found");
    Desktop.ReplaceOldPresence();
    Expect(!File.Exists(old) && Desktop.AutostartEnabled, "autostart not carried over");
    Desktop.SetAutostart(false);
    Expect(!Desktop.AutostartEnabled && !Desktop.OldPresenceFound, "still enabled");
    return Task.CompletedTask;
});

foreach (var child in children.Where(static child => !child.HasExited))
{
    child.Kill();
}

PresenceStatus.ClearAll();
Directory.Delete(temporary, recursive: true);
Console.WriteLine($"{passed} passed, {failures} failed");
return failures == 0 ? 0 : 1;

/// <summary>A sparse address space standing in for the game's.</summary>
internal sealed class FakeMemory
{
    private readonly Dictionary<ulong, byte> bytes = [];

    public void Put(ulong address, byte[] data)
    {
        for (var index = 0; index < data.Length; index++)
        {
            bytes[address + (ulong)index] = data[index];
        }
    }

    public void Put<T>(ulong address, T value)
        where T : unmanaged =>
        Put(address, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)).ToArray());

    public bool Read(ulong address, Span<byte> destination)
    {
        for (var index = 0; index < destination.Length; index++)
        {
            if (!bytes.TryGetValue(address + (ulong)index, out destination[index]))
            {
                return false;
            }
        }

        return true;
    }
}

using System.IO.Compression;
using Newtonsoft.Json.Linq;
using Th3Essentials.Sombreterre;

namespace Tests;

public class SombreterreGateTests
{
    private static readonly DateTime Now = new(2026, 11, 3, 12, 0, 0, DateTimeKind.Utc);
    private const ulong Alice = 1001;
    private const ulong Bob = 1002;
    private static readonly TimeSpan Session = TimeSpan.FromHours(12);

    private static Func<ulong, MembershipStatus> Everyone(MembershipStatus status) => _ => status;

    [Fact]
    public void TicketBindsToTheFirstGameAccountAndExpires()
    {
        var book = new TicketBook();
        var ticket = book.Issue(Alice, Now, TimeSpan.FromMinutes(10));

        // First use binds it; the same account may come back with it for the session.
        Assert.Equal(Alice, book.Redeem(ticket, "uid-alice", Now, Session));
        Assert.Equal(Alice, book.Redeem(ticket, "uid-alice", Now.AddHours(11), Session));
        Assert.Null(book.Redeem(ticket, "uid-alice", Now.AddHours(13), Session));

        // Read off the wire, a bound ticket is worthless to any other account.
        var other = book.Issue(Bob, Now, TimeSpan.FromMinutes(10));
        Assert.Equal(Bob, book.Redeem(other, "uid-bob", Now, Session));
        Assert.Null(book.Redeem(other, "uid-thief", Now, Session));
        Assert.Equal(Bob, book.Redeem(other, "uid-bob", Now, Session));

        // An unused ticket still expires after its lifetime; a forged one never works.
        var late = book.Issue(Alice, Now, TimeSpan.FromMinutes(10));
        Assert.Null(book.Redeem(late, "uid-alice", Now.AddMinutes(11), Session));
        Assert.Null(book.Redeem("forged", "uid-alice", Now, Session));
    }

    [Fact]
    public void FirstValidTicketLinksWithoutAnyCommand()
    {
        var store = new GateStore(null);
        var book = new TicketBook();

        var outcome = GateDecision.Evaluate("uid-alice", book.Issue(Alice, Now, TimeSpan.FromMinutes(3)), store, book, Everyone(MembershipStatus.Whitelisted), Now, Session);

        Assert.Equal(GateOutcome.Admitted, outcome);
        Assert.Equal(Alice, store.LinkOf("uid-alice"));
        Assert.Equal(GateOutcome.Admitted, GateDecision.Evaluate("uid-alice", book.Issue(Alice, Now, TimeSpan.FromMinutes(3)), store, book, Everyone(MembershipStatus.Whitelisted), Now, Session));
    }

    [Fact]
    public void NobodyCanTakeOverAnotherAccount()
    {
        var store = new GateStore(null);
        var book = new TicketBook();
        store.Link("uid-alice", Alice);

        // Bob's ticket used from Alice's game account, and Alice's Discord from a second game account.
        Assert.Equal(GateOutcome.PlayerLinkedElsewhere, GateDecision.Evaluate("uid-alice", book.Issue(Bob, Now, TimeSpan.FromMinutes(3)), store, book, Everyone(MembershipStatus.Whitelisted), Now, Session));
        Assert.Equal(GateOutcome.DiscordLinkedElsewhere, GateDecision.Evaluate("uid-other", book.Issue(Alice, Now, TimeSpan.FromMinutes(3)), store, book, Everyone(MembershipStatus.Whitelisted), Now, Session));
        Assert.Equal(Alice, store.LinkOf("uid-alice"));
        Assert.Null(store.LinkOf("uid-other"));
    }

    [Theory]
    [InlineData(MembershipStatus.NotMember, GateOutcome.NotMember)]
    [InlineData(MembershipStatus.MemberWithoutRole, GateOutcome.NotWhitelisted)]
    [InlineData(MembershipStatus.Unknown, GateOutcome.DiscordUnavailable)]
    public void RefusesWithoutTheRoleAndLinksNothing(MembershipStatus status, GateOutcome expected)
    {
        var store = new GateStore(null);
        var book = new TicketBook();
        Assert.Equal(expected, GateDecision.Evaluate("uid-alice", book.Issue(Alice, Now, TimeSpan.FromMinutes(3)), store, book, Everyone(status), Now, Session));
        Assert.Null(store.LinkOf("uid-alice"));
    }

    [Fact]
    public void StoreKeepsOnlyTokenDigestsAndSurvivesRestart()
    {
        var path = Path.Combine(Path.GetTempPath(), $"gate-store-{Guid.NewGuid():N}.json");
        try
        {
            var store = new GateStore(path);
            var token = store.IssueToken(Alice, "alice", Now);
            store.Link("uid-alice", Alice);

            Assert.DoesNotContain(token, File.ReadAllText(path));
            var reloaded = new GateStore(path);
            Assert.Equal(Alice, reloaded.FindToken(token, Now, TimeSpan.FromDays(60))?.DiscordId);
            Assert.Equal("uid-alice", reloaded.PlayerOf(Alice));
            Assert.True(reloaded.RevokeToken(token));
            Assert.Null(new GateStore(path).FindToken(token, Now, TimeSpan.FromDays(60)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IdleTokensExpireAndRevokeAllClearsAnAccount()
    {
        var store = new GateStore(null);
        var idle = TimeSpan.FromDays(60);
        var old = store.IssueToken(Alice, "alice", Now);
        var other = store.IssueToken(Alice, "alice", Now);
        var bob = store.IssueToken(Bob, "bob", Now);

        Assert.NotNull(store.FindToken(old, Now.AddDays(59), idle));
        Assert.NotNull(store.FindToken(old, Now.AddDays(100), idle)); // used on day 59, so still fresh
        Assert.Null(store.FindToken(bob, Now.AddDays(61), idle));
        Assert.Null(store.FindToken(bob, Now, idle)); // dropped for good

        Assert.Equal(2, store.RevokeAllFor(Alice));
        Assert.Null(store.FindToken(other, Now, idle));
    }

    [Fact]
    public void OneDiscordAccountHoldsOneTicketAtATime()
    {
        var book = new TicketBook();
        var first = book.Issue(Alice, Now, TimeSpan.FromMinutes(10));
        var second = book.Issue(Alice, Now, TimeSpan.FromMinutes(10));
        var bob = book.Issue(Bob, Now, TimeSpan.FromMinutes(10));

        Assert.Null(book.Redeem(first, "uid-alice", Now, Session));
        Assert.Equal(Alice, book.Redeem(second, "uid-alice", Now, Session));
        Assert.Equal(Bob, book.Redeem(bob, "uid-bob", Now, Session));
    }

    [Theory]
    [InlineData("0.1.2", "0.1.2")]
    [InlineData("1.0.0-beta.3", "1.0.0")]
    [InlineData("0.1", null)]
    [InlineData("nope", null)]
    [InlineData("", null)]
    public void LauncherVersionsParseAsThreePartVersions(string value, string? expected)
    {
        Assert.Equal(expected, GateHttpApi.ParseVersion(value)?.ToString());
    }

    [Fact]
    public void OptionalFoldersAreListedApartWithTheirDescription()
    {
        var root = Directory.CreateTempSubdirectory("gate-optional-").FullName;
        var required = Directory.CreateDirectory(Path.Combine(root, "required")).FullName;
        var optional = Directory.CreateDirectory(Path.Combine(root, "optional")).FullName;
        void Mod(string folder, string id, string extra = "")
        {
            using var archive = ZipFile.Open(Path.Combine(folder, id + ".zip"), ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry("modinfo.json").Open());
            writer.Write("{\"modid\":\"" + id + "\",\"version\":\"1.0.0\"" + extra + "}");
        }
        Mod(required, "core");
        Mod(optional, "core");
        Mod(optional, "shaders", ",\"name\":\"Nice shaders\",\"description\":\"Pretty light\"");

        var pack = PackBuilder.Build("p", "1.22.7", new[] { required }, Array.Empty<string>(), new[] { optional });
        var manifest = JObject.Parse(pack.ManifestJson);

        Assert.Single(manifest["mods"]!);
        var entry = Assert.Single(manifest["optional"]!);
        Assert.Equal("shaders", entry["modid"]!.ToString());
        Assert.Equal("Nice shaders", entry["name"]!.ToString());
        Assert.Equal("Pretty light", entry["description"]!.ToString());
        Assert.Equal(new[] { "shaders" }, pack.OptionalModIds);
        Assert.True(pack.PrivateFiles.ContainsKey("shaders.zip"));
        Directory.Delete(root, true);
    }

    [Fact]
    public void OptionalModsTakeTheirSubfolderAsCategoryAndOptimumIncompatibleOnesAreMarked()
    {
        var optional = Directory.CreateTempSubdirectory("gate-categories-").FullName;
        void Mod(string folder, string id)
        {
            Directory.CreateDirectory(folder);
            using var archive = ZipFile.Open(Path.Combine(folder, id + ".zip"), ZipArchiveMode.Create);
            using var writer = new StreamWriter(archive.CreateEntry("modinfo.json").Open());
            writer.Write("{\"modid\":\"" + id + "\",\"version\":\"1.0.0\"}");
        }
        Mod(optional, "loose");
        Mod(Path.Combine(optional, "Shaders"), "vspt");
        Mod(Path.Combine(optional, "Shaders"), "otherlight");
        Mod(Path.Combine(optional, "Interface"), "hud");

        var pack = PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), new[] { optional }, optimumIncompatibleModIds: new[] { "VSPT" });
        var entries = JObject.Parse(pack.ManifestJson)["optional"]!.ToDictionary(e => e["modid"]!.ToString());

        Assert.Null(entries["loose"]["category"]);
        Assert.Equal("Interface", entries["hud"]["category"]!.ToString());
        Assert.Equal("Shaders", entries["vspt"]["category"]!.ToString());
        Assert.False((bool)entries["vspt"]["optimumCompatible"]!);
        Assert.Null(entries["otherlight"]["optimumCompatible"]);
        Assert.True(pack.PrivateFiles.ContainsKey("vspt.zip"));
        Directory.Delete(optional, true);
    }

    [Fact]
    public void TheManifestNamesTheOptimumVersionOnlyWhenOneIsSet()
    {
        var folder = Directory.CreateTempSubdirectory("gate-optimum-").FullName;
        Assert.Null(JObject.Parse(PackBuilder.Build("p", "1.22.7", new[] { folder }, Array.Empty<string>()).ManifestJson)["optimum"]);
        Assert.Equal("0.4.2", JObject.Parse(PackBuilder.Build("p", "1.22.7", new[] { folder }, Array.Empty<string>(), null, "0.4.2").ManifestJson)["optimum"]!.ToString());
        Assert.Equal("latest", JObject.Parse(PackBuilder.Build("p", "1.22.7", new[] { folder }, Array.Empty<string>(), null, "latest").ManifestJson)["optimum"]!.ToString());
        Assert.Null(JObject.Parse(PackBuilder.Build("p", "1.22.7", new[] { folder }, Array.Empty<string>(), null, "v0.4").ManifestJson)["optimum"]);
        Assert.False(PackBuilder.IsOptimumVersion("0.4"));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void TheManifestOffersExactTestVersionsBesideTheStableOne()
    {
        PackBuilder.Result Build(params string[] testing) => PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "0.4.6", optimumTestVersions: testing);

        var pack = Build("0.4.8", " 0.4.7 ", "0.4.8", "0.4.6", "latest", "v0.5", "");
        var manifest = JObject.Parse(pack.ManifestJson);
        Assert.Equal("0.4.6", manifest["optimum"]!.ToString());
        Assert.Equal(new[] { "0.4.8", "0.4.7" }, manifest["optimumTest"]!.Select(v => v.ToString()));
        Assert.Equal(2, pack.Skipped.Count);

        Assert.Null(JObject.Parse(Build("0.4.6").ManifestJson)["optimumTest"]);
        Assert.Null(JObject.Parse(Build().ManifestJson)["optimumTest"]);
    }

    [Fact]
    public void BackgroundsAreListedWithTheirDigestAndOddFilesAreSkipped()
    {
        var folder = Directory.CreateTempSubdirectory("gate-bg-").FullName;
        File.WriteAllBytes(Path.Combine(folder, "eos-01.png"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(folder, "Village au soir.jpg"), new byte[] { 4 });
        File.WriteAllBytes(Path.Combine(folder, "notes.txt"), new byte[] { 5 });
        File.WriteAllBytes(Path.Combine(folder, "empty.png"), Array.Empty<byte>());

        var pack = PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "", folder);
        var listed = JObject.Parse(pack.ManifestJson)["backgrounds"]!.Select(b => b["file"]!.ToString()).ToList();

        Assert.Equal(new[] { "eos-01.png", "Village au soir.jpg" }, listed);
        Assert.True(pack.Backgrounds.ContainsKey("eos-01.png"));
        Assert.Equal(2, pack.Skipped.Count(s => s.StartsWith("background")));
        Assert.Null(JObject.Parse(PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>()).ManifestJson)["backgrounds"]);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void TheLogoIsListedOnlyWhenItIsAPng()
    {
        var folder = Directory.CreateTempSubdirectory("gate-logo-").FullName;
        var png = Path.Combine(folder, "SombreterreLogo.png");
        File.WriteAllBytes(png, new byte[] { 1, 2 });
        var pack = PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "", null, png);
        Assert.NotNull(JObject.Parse(pack.ManifestJson)["logo"]?["sha256"]);
        Assert.NotNull(pack.Logo);

        Assert.Null(JObject.Parse(PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "", null, Path.Combine(folder, "missing.png")).ManifestJson)["logo"]);
        var jpg = Path.Combine(folder, "logo.jpg");
        File.WriteAllBytes(jpg, new byte[] { 1 });
        Assert.Null(JObject.Parse(PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "", null, jpg).ManifestJson)["logo"]);
        Directory.Delete(folder, true);
    }

    [Fact]
    public void MenuTextsAreListedAndOtherFilesSkipped()
    {
        var folder = Directory.CreateTempSubdirectory("gate-menu-").FullName;
        File.WriteAllText(Path.Combine(folder, "tips.txt"), "One\nTwo");
        File.WriteAllText(Path.Combine(folder, "tips.fr.txt"), "Un");
        File.WriteAllText(Path.Combine(folder, "panel.en.txt"), "<strong>Hi</strong>");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "panel.french.txt"), "x");

        var pack = PackBuilder.Build("p", "1.22.7", Array.Empty<string>(), Array.Empty<string>(), null, "", null, null, folder);
        var listed = JObject.Parse(pack.ManifestJson)["menu"]!.Select(m => m["file"]!.ToString()).ToList();

        Assert.Equal(new[] { "panel.en.txt", "tips.fr.txt", "tips.txt" }, listed);
        Assert.Equal(2, pack.Skipped.Count(s => s.StartsWith("menu")));
        Directory.Delete(folder, true);
    }

    [Fact]
    public void ClaimDoesNotOverrideALink()
    {
        var store = new GateStore(null);
        store.Link("uid-alice", Alice);

        Assert.Equal(GateStore.ClaimOutcome.PlayerLinkedElsewhere, store.Claim(Alice + 1, "uid-alice", "Alice", out _));
        Assert.Equal(GateStore.ClaimOutcome.DiscordLinkedElsewhere, store.Claim(Alice, "uid-other", "Other", out _));
        Assert.Equal(GateStore.ClaimOutcome.Claimed, store.Claim(Alice, "uid-alice", "Alice", out var dropped));
        Assert.Null(dropped);
        Assert.Equal("Alice", store.AccountOf(Alice)!.PlayerName);
    }

    [Fact]
    public void AnewClaimDropsThePreviousAccountAndTheLatestClaimOnAnAccountWins()
    {
        var store = new GateStore(null);
        store.Claim(Alice, "uid-one", "One", out _);

        store.Claim(Alice, "uid-two", "Two", out var dropped);
        Assert.Equal("uid-one", dropped);
        Assert.Equal("uid-two", store.AccountOf(Alice)!.PlayerUid);

        store.Claim(Alice + 1, "uid-two", "Two", out dropped);
        Assert.Null(dropped);
        Assert.Null(store.AccountOf(Alice));
        Assert.Equal("uid-two", store.AccountOf(Alice + 1)!.PlayerUid);
    }

    [Fact]
    public void AccountHoldersCoverLinksAndClaimsAndUnlinkClearsTheClaim()
    {
        var store = new GateStore(null);
        store.Link("uid-alice", Alice);
        store.Claim(Alice, "uid-alice", "Alice", out _);
        store.Claim(Alice + 1, "uid-bob", "Bob", out _);
        Assert.Equal(new[] { Alice, Alice + 1 }, store.AccountHolders().OrderBy(id => id));

        store.Unlink("uid-alice");
        Assert.Null(store.AccountOf(Alice));
    }

    [Fact]
    public void UnlinkReportsTheDiscordAccountItFreed()
    {
        var store = new GateStore(null);
        store.Link("uid-alice", Alice);
        Assert.Equal(Alice, store.Unlink("uid-alice"));
        Assert.Null(store.Unlink("uid-alice"));
    }

    [Fact]
    public void PackListsClientModsAndKeepsServerModsPrivateToTheServer()
    {
        var folder = Directory.CreateTempSubdirectory("gate-pack-").FullName;
        try
        {
            Zip(folder, "core.zip", "{\"modid\":\"sombreterrecore\",\"version\":\"0.1.0\",\"side\":\"universal\"}");
            Zip(folder, "secret.zip", "{\"ModID\":\"sombreterreserver\",\"Version\":\"1.0.0\",\"Side\":\"Server\"}");
            Zip(folder, "carryon.zip", "{\"modid\":\"carryon\",\"version\":\"1.10.4\"}");
            Zip(folder, "noinfo.zip", null);
            File.WriteAllText(Path.Combine(folder, "loose.dll"), "x");

            var pack = PackBuilder.Build("Sombreterre", "1.22.7", new[] { folder }, new[] { "carryon" });
            var mods = (JArray)JObject.Parse(pack.ManifestJson)["mods"]!;

            Assert.Equal(2, mods.Count);
            var carryon = mods.Single(m => (string?)m["modid"] == "carryon");
            Assert.Equal("moddb", (string?)carryon["source"]);
            Assert.Equal(64, ((string?)carryon["sha256"])?.Length);
            var core = mods.Single(m => (string?)m["modid"] == "sombreterrecore");
            Assert.Equal("private", (string?)core["source"]);
            Assert.Equal(64, ((string?)core["sha256"])?.Length);
            Assert.Equal(new[] { "core.zip" }, pack.PrivateFiles.Keys);
            Assert.Equal(2, pack.Skipped.Count);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static void Zip(string folder, string name, string? modinfo)
    {
        using var archive = ZipFile.Open(Path.Combine(folder, name), ZipArchiveMode.Create);
        var entry = archive.CreateEntry(modinfo == null ? "readme.txt" : "modinfo.json");
        using var writer = new StreamWriter(entry.Open());
        writer.Write(modinfo ?? "nothing");
    }
}

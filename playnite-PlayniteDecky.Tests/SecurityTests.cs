using Newtonsoft.Json;
using NUnit.Framework;
using PlayniteDeckyExtension.Services;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PlayniteDeckyExtension.Tests
{
    [TestFixture]
    public class SecurityTests
    {
        private const string HostId = "8e2f1c6e-6a6a-4f0d-9b5c-7a0d1f8b2c44";
        private const string DeckId = "22222222-3333-4444-5555-666666666666";
        private static readonly string DeckNonce = new string('1', 64);
        private static readonly string Fingerprint = string.Concat(System.Linq.Enumerable.Repeat("ab", 32));
        private string _directory = null!;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), $"PlayniteDecky.Tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
        }

        [TearDown]
        public void TearDown() => Directory.Delete(_directory, recursive: true);

        [Test]
        public void ProofMatchesTheDeckProtocol()
        {
            Assert.That(Handshake.GetProof("token", DeckId, DeckNonce, HostId, Fingerprint),
                Is.EqualTo("0ef02e2eb61e56047fb6fc2e86d2963413b0001fdfd02606308fa044bbfcc064"));
        }

        [Test]
        public void EachDeckHasItsOwnProtectedCredentialAndRevocationPersists()
        {
            var decks = new PairedDecks(_directory);
            var first = decks.Register(Guid.NewGuid(), "First Deck");
            var second = decks.Register(Guid.NewGuid(), "Second Deck");
            Assert.That(first.Id, Is.Not.EqualTo(second.Id));
            Assert.That(first.Token, Is.Not.EqualTo(second.Token));
            Assert.That(Handshake.IsHex(first.Token, 64, 64), Is.True);
            var stored = File.ReadAllText(Path.Combine(_directory, "paired-decks.json"));
            Assert.That(stored, Does.Not.Contain(first.Token).And.Not.Contain(second.Token));

            decks = new PairedDecks(_directory);
            Assert.That(decks.IsAuthorized(first.Id, first.Token), Is.True);
            Assert.That(decks.IsAuthorized(second.Id, first.Token), Is.False);
            Assert.That(decks.GetProof(first.Id, DeckNonce, HostId, Fingerprint),
                Is.EqualTo(Handshake.GetProof(first.Token, first.Id, DeckNonce, HostId, Fingerprint)));
            Assert.That(decks.GetProof(DeckId, DeckNonce, HostId, Fingerprint), Is.Null);
            Assert.That(decks.Revoke(first.Id), Is.True);
            Assert.That(decks.IsAuthorized(first.Id, first.Token), Is.False);
            Assert.That(decks.GetProof(first.Id, DeckNonce, HostId, Fingerprint), Is.Null);
            Assert.That(decks.IsAuthorized(second.Id, second.Token), Is.True);
            Assert.That(new PairedDecks(_directory).List(), Is.EqualTo(new[] { (second.Id, "Second Deck") }));
        }

        [Test]
        public void SettingsCanSaveWithNoDecksAndCancelDoesNotUndoPairing()
        {
            var settings = JsonConvert.DeserializeObject<PluginSettings>("{\"BearerToken\":\"old secret\",\"ApiPort\":19822}")!;
            var decks = new PairedDecks(_directory);
            Assert.That(settings.VerifySettings(out _), Is.True);
            Assert.That(decks.List(), Is.Empty);
            Assert.That(settings.HadLegacyToken, Is.True);
            Assert.That(JsonConvert.SerializeObject(settings), Does.Not.Contain("BearerToken").And.Not.Contain("old secret"));
            settings.BeginEdit();
            settings.ApiPort = 19823;
            var paired = decks.Register(Guid.NewGuid(), "Steam Deck");
            settings.CancelEdit();
            Assert.That(settings.ApiPort, Is.EqualTo(19822));
            Assert.That(decks.IsAuthorized(paired.Id, paired.Token), Is.True);
        }

        [Test]
        public void PairingTheSameDeckRotatesItsTokenWithoutAddingAnotherEntry()
        {
            var decks = new PairedDecks(_directory);
            var id = Guid.Parse(DeckId);
            var first = decks.Register(id, "Steam Deck");
            var second = decks.Register(id, "Steam Deck");
            Assert.That(decks.List(), Has.Length.EqualTo(1));
            Assert.That(decks.IsAuthorized(first.Id, first.Token), Is.False);
            Assert.That(decks.IsAuthorized(second.Id, second.Token), Is.True);
            Assert.That(decks.GetProof(second.Id, DeckNonce, HostId, Fingerprint),
                Is.EqualTo(Handshake.GetProof(second.Token, second.Id, DeckNonce, HostId, Fingerprint)));
        }

        [Test]
        public void ACorruptDeckFileIsBackedUpAndPairingCanResume()
        {
            var path = Path.Combine(_directory, "paired-decks.json");
            File.WriteAllText(path, "[");
            var decks = new PairedDecks(_directory);
            Assert.That(decks.List(), Is.Empty);
            Assert.That(decks.Problem, Is.Not.Null);
            var backup = Directory.GetFiles(_directory, "paired-decks.json.corrupt-*");
            Assert.That(backup, Has.Length.EqualTo(1));
            Assert.That(File.ReadAllText(backup[0]), Is.EqualTo("["));
            decks.Register(Guid.Parse(DeckId), "Steam Deck");
            Assert.That(new PairedDecks(_directory).List(), Has.Length.EqualTo(1));
        }

        [Test]
        public void AnUnreadableDeckFileIsPreserved()
        {
            var path = Path.Combine(_directory, "paired-decks.json");
            File.WriteAllText(path, "[]");
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var decks = new PairedDecks(_directory);
                Assert.That(decks.Problem, Is.Not.Null);
                Assert.Throws<IOException>(() => decks.Register(Guid.Parse(DeckId), "Steam Deck"));
            }
            Assert.That(File.ReadAllText(path), Is.EqualTo("[]"));
        }

        [Test]
        public void InvalidDeckRowsDoNotHideValidPairings()
        {
            var path = Path.Combine(_directory, "paired-decks.json");
            var decks = new PairedDecks(_directory);
            var deck = decks.Register(Guid.Parse(DeckId), "Steam Deck");
            var contents = File.ReadAllText(path);
            File.WriteAllText(path, "[null,{\"Id\":\"short\"}," + contents.Substring(1));
            decks = new PairedDecks(_directory);
            Assert.That(decks.List(), Has.Length.EqualTo(1));
            Assert.That(decks.IsAuthorized(deck.Id, deck.Token), Is.True);
        }

        [TestCase("deny")]
        [TestCase("cancel")]
        [TestCase("expire")]
        public void ARejectedPairingCannotImmediatelyOpenAnotherPrompt(string ending)
        {
            var now = DateTime.UtcNow;
            var manager = new PairingManager(() => now);
            var request = manager.TryStart("Deck", Handshake.GetCommitment(DeckNonce))!;
            Assert.That(manager.Confirm(request.RequestId, DeckNonce, Fingerprint, Guid.Parse(DeckId)), Is.SameAs(request));
            Assert.That(request.Code, Has.Length.EqualTo(4));
            Assert.That(manager.TryStart("Other Deck", request.Commitment), Is.Null);
            switch (ending)
            {
                case "deny":
                    manager.Answer(request, false);
                    Assert.That(manager.Collect(request.RequestId, out _), Is.EqualTo(PairingState.Denied));
                    break;
                case "cancel":
                    manager.Cancel(request.RequestId);
                    Assert.That(request.IsClosed, Is.True);
                    break;
                case "expire":
                    now = request.ExpiresAt;
                    Assert.That(manager.Collect(request.RequestId, out _), Is.EqualTo(PairingState.Expired));
                    Assert.That(request.IsClosed, Is.True);
                    break;
            }
            Assert.That(manager.TryStart("Other Deck", request.Commitment), Is.Null);
            now += PairingManager.Cooldown;
            Assert.That(manager.TryStart("Other Deck", request.Commitment), Is.Not.Null);
        }

        [Test]
        public void ApprovedPairingCanOnlyBeCollectedOnce()
        {
            var manager = new PairingManager();
            var request = manager.TryStart("Deck", Handshake.GetCommitment(DeckNonce))!;
            manager.Confirm(request.RequestId, DeckNonce, Fingerprint, Guid.Parse(DeckId));
            manager.Answer(request, true);
            Assert.That(manager.TryStart("Other Deck", request.Commitment), Is.Null);
            Assert.That(manager.Collect(request.RequestId, out var approved), Is.EqualTo(PairingState.Approved));
            Assert.That(approved?.DeviceName, Is.EqualTo("Deck"));
            Assert.That(approved?.DeckId, Is.EqualTo(Guid.Parse(DeckId)));
            Assert.That(manager.Collect(request.RequestId, out _), Is.EqualTo(PairingState.Expired));
        }

        [TestCase(RequestBody.PublicLimit)]
        [TestCase(RequestBody.AuthenticatedLimit)]
        public async Task BodyLimitsCountBytesAcrossReadsWhenLengthIsMissing(int limit)
        {
            using var exact = new SmallReads(new byte[limit]);
            Assert.That(await RequestBody.Read(exact, -1, limit), Has.Length.EqualTo(limit));
            using var oversized = new SmallReads(new byte[limit * 2]);
            Assert.ThrowsAsync<RequestBodyTooLargeException>(async () => await RequestBody.Read(oversized, -1, limit));
            Assert.That(oversized.Position, Is.EqualTo(limit + 1));
            using var declared = new SmallReads(new byte[limit]);
            Assert.ThrowsAsync<RequestBodyTooLargeException>(async () => await RequestBody.Read(declared, limit + 1, limit));
            Assert.That(declared.Position, Is.Zero);
        }

        [Test]
        public void WindowsSetupHashMatchesThePackagedScript()
        {
            var bytes = File.ReadAllBytes(WindowsSetup.ScriptPath);
            Assert.That(WindowsSetup.ScriptHash, Is.EqualTo(Handshake.GetFingerprint(bytes)).IgnoreCase);
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void BootstrapChecksTheBytesAndPassesTheOriginalAccountAndArguments(int exitCode)
        {
            var scriptPath = Path.Combine(_directory, "sétup '$.ps1");
            const string user = "EXAMPLE\\Stándard '$ user";
            File.WriteAllText(scriptPath, "param([int]$Port, [string]$User, [switch]$FromPlaynite)\n" +
                "if ($Port -ne 19822 -or $User -cne 'EXAMPLE\\Stándard ''$ user' -or !$FromPlaynite) { exit 23 }\n" +
                $"exit {exitCode}");
            var hash = Handshake.GetFingerprint(File.ReadAllBytes(scriptPath));
            var command = WindowsSetup.EncodeCommand(scriptPath, 19822, user, hash);
            Assert.That(RunPowerShell(command), Is.EqualTo(exitCode));
            File.WriteAllText(scriptPath, "exit 99");
            Assert.That(RunPowerShell(command), Is.EqualTo(3));
        }

        private static int RunPowerShell(string encodedCommand)
        {
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            using var process = Process.Start(new ProcessStartInfo(powershell, $"-NoProfile -EncodedCommand {encodedCommand}")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })!;
            if (!process.WaitForExit(15000))
            {
                process.Kill();
                Assert.Fail("The setup bootstrap did not exit.");
            }
            return process.ExitCode;
        }

        private sealed class SmallReads : MemoryStream
        {
            public SmallReads(byte[] bytes) : base(bytes) { }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                base.ReadAsync(buffer, offset, Math.Min(count, 211), cancellationToken);
        }
    }
}

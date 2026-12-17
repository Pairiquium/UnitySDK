using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Pairiquium.Messages;

namespace Pairiquium.Core.Tests
{
    /// <summary>
    /// Persistent parties: create with persistent, survive drops and matches, resume with
    /// resume_party. See Pairiquium docs/DocumentedBehaviour/Party.md.
    /// </summary>
    [TestFixture]
    public class PersistentPartyTests
    {
        private static string PartyUpdate(bool persistent, string status = "LOBBY", string bobOnline = "true") =>
            "{\"action\":\"PARTY_UPDATE\",\"data\":{\"party\":{\"partyId\":\"p-1\",\"joinCode\":\"K7M2QX\"," +
            "\"leaderUserId\":\"alice\",\"members\":[{\"userId\":\"alice\",\"online\":true}," +
            $"{{\"userId\":\"bob\",\"online\":{bobOnline}}}],\"status\":\"{status}\"" +
            (persistent ? ",\"persistent\":true" : "") + "}}}";

        private const string MatchFound =
            "{\"action\":\"MATCH_FOUND\",\"data\":{\"metadata\":{\"matchId\":\"m-1\",\"team\":0}}}";

        private const string PartyLeft = "{\"action\":\"PARTY_LEFT\",\"data\":{\"reason\":\"LEFT\"}}";

        private static async Task<TestHarness> InPartyAsync(bool persistent, TestHarness harness = null)
        {
            harness ??= new TestHarness(new Fakes.FakeTicketProvider(
                Fakes.FakeTicketProvider.MakeTicket("1"),
                Fakes.FakeTicketProvider.MakeTicket("2"),
                Fakes.FakeTicketProvider.MakeTicket("3")));
            await harness.Client.ConnectAsync();
            harness.CurrentTransport.EnqueueMessage(PartyUpdate(persistent));
            await TestHarness.Pump();
            return harness;
        }

        [Test]
        public async Task CreatePartyAsync_Persistent_SendsThePayload()
        {
            using var harness = new TestHarness();
            await harness.Client.ConnectAsync();

            await harness.Client.CreatePartyAsync(persistent: true);
            await harness.Client.CreatePartyAsync(persistent: false);
            await harness.Client.CreatePartyAsync();

            Assert.That(harness.CurrentTransport.SentMessages, Is.EqualTo(new[]
            {
                "{\"action\":\"create_party\",\"payload\":{\"persistent\":true}}",
                "{\"action\":\"create_party\"}",
                "{\"action\":\"create_party\"}"
            }));
        }

        [Test]
        public async Task PartyUpdate_ParsesPersistentAndOnline_AndDefaultsWhenMissing()
        {
            using var harness = await InPartyAsync(persistent: true);
            harness.CurrentTransport.EnqueueMessage(PartyUpdate(true, bobOnline: "false"));
            await TestHarness.Pump();

            Assert.That(harness.Client.Party.Persistent, Is.True);
            Assert.That(harness.Client.Party.Members.Select(m => m.Online), Is.EqualTo(new[] { true, false }));

            // A legacy payload carries neither field.
            harness.CurrentTransport.EnqueueMessage(
                "{\"action\":\"PARTY_UPDATE\",\"data\":{\"party\":{\"partyId\":\"p-1\",\"joinCode\":\"K\"," +
                "\"leaderUserId\":\"alice\",\"members\":[{\"userId\":\"alice\"}],\"status\":\"LOBBY\"}}}");
            await TestHarness.Pump();

            Assert.That(harness.Client.Party.Persistent, Is.False);
            Assert.That(harness.Client.Party.Members[0].Online, Is.True);
        }

        [Test]
        public async Task ResumePartyAsync_WithoutAConnection_ConnectsWithAFreshTicketThenSendsResume()
        {
            using var harness = new TestHarness(new Fakes.FakeTicketProvider(
                Fakes.FakeTicketProvider.MakeTicket("1"), Fakes.FakeTicketProvider.MakeTicket("2")));

            await harness.Client.ResumePartyAsync();

            Assert.That(harness.TicketProvider.CallCount, Is.EqualTo(1));
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
            Assert.That(harness.CurrentTransport.SentMessages, Is.EqualTo(new[] { "{\"action\":\"resume_party\"}" }));
        }

        [Test]
        public async Task ResumePartyAsync_OnAnOpenConnection_JustSendsResume()
        {
            using var harness = await InPartyAsync(persistent: true);

            await harness.Client.ResumePartyAsync();

            Assert.That(harness.Transports.Count, Is.EqualTo(1));
            Assert.That(harness.CurrentTransport.SentMessages.Last(), Is.EqualTo("{\"action\":\"resume_party\"}"));
        }

        [Test]
        public async Task ResumePartyAsync_OnAnOpenConnection_RemembersThePreferredRegionForReconnects()
        {
            using var harness = await InPartyAsync(persistent: true);

            await harness.Client.ResumePartyAsync("eu-west-1");
            harness.CurrentTransport.EnqueueClose();
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(harness.Transports.Count, Is.EqualTo(2));
            Assert.That(harness.TicketProvider.RequestedRegions.Last(), Is.EqualTo("eu-west-1"));
        }

        [Test]
        public async Task ResumePartyAsync_OnAnOpenConnection_MakesItALobbyConnection()
        {
            using var harness = new TestHarness();
            await harness.Client.ConnectAsync(); // no party yet

            await harness.Client.ResumePartyAsync();
            harness.CurrentTransport.EnqueueMessage(PartyUpdate(true));
            await TestHarness.Pump();

            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
        }

        [Test]
        public async Task ResumePartyAsync_WhenTicketFails_ThrowsAndCloses()
        {
            var tickets = new Fakes.FakeTicketProvider();
            tickets.EnqueueFailure(new System.InvalidOperationException("backend down"));
            using var harness = new TestHarness(tickets);

            Assert.ThrowsAsync<System.InvalidOperationException>(() => harness.Client.ResumePartyAsync());
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
        }

        [Test]
        public async Task MatchFound_InAPersistentParty_ClosesTheSocketAndKeepsTheParty()
        {
            using var harness = await InPartyAsync(persistent: true);
            MatchFoundMetadata match = null;
            harness.Client.MatchFound += m => match = m;
            await harness.Client.BeginSearchAsync("3v3");

            harness.CurrentTransport.EnqueueMessage(MatchFound);
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(match.MatchId, Is.EqualTo("m-1"));
            Assert.That(harness.CurrentTransport.State, Is.Not.EqualTo(Pairiquium.Transport.TransportState.Open));
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
            Assert.That(harness.Client.Party, Is.Not.Null);
            Assert.That(harness.Transports.Count, Is.EqualTo(1), "must not reconnect");
            Assert.That(harness.CurrentTransport.SentMessages.Count(m => m.Contains("begin_search")), Is.EqualTo(1));
        }

        [Test]
        public async Task MatchFound_WhenTheSocketCloseNeverCompletes_StillRaisesMatchFound()
        {
            using var harness = await InPartyAsync(persistent: true);
            MatchFoundMetadata match = null;
            harness.Client.MatchFound += m => match = m;
            await harness.Client.BeginSearchAsync("3v3");
            harness.CurrentTransport.HangOnClose = true;

            harness.CurrentTransport.EnqueueMessage(MatchFound);
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(match, Is.Not.Null);
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
        }

        [Test]
        public async Task MatchFound_HandlerThatResumesImmediately_ReconnectsOnAFreshSocket()
        {
            using var harness = await InPartyAsync(persistent: true);
            harness.Client.MatchFound += _ => _ = harness.Client.ResumePartyAsync();
            await harness.Client.BeginSearchAsync("3v3");
            var first = harness.CurrentTransport;

            first.EnqueueMessage(MatchFound);
            await TestHarness.Pump();
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(harness.Transports.Count, Is.EqualTo(2));
            Assert.That(first.SentMessages.Any(m => m.Contains("resume_party")), Is.False);
            Assert.That(harness.CurrentTransport.SentMessages, Is.EqualTo(new[] { "{\"action\":\"resume_party\"}" }));
        }

        [Test]
        public async Task MatchFound_InALegacyParty_KeepsTheSocketOpen()
        {
            using var harness = await InPartyAsync(persistent: false);
            await harness.Client.BeginSearchAsync("3v3");

            harness.CurrentTransport.EnqueueMessage(MatchFound);
            await TestHarness.Pump();

            Assert.That(harness.CurrentTransport.State, Is.EqualTo(Pairiquium.Transport.TransportState.Open));
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
            Assert.That(harness.Client.Party, Is.Not.Null);
        }

        [Test]
        public async Task ResumeAfterMatch_ReconnectsWithANewTicket()
        {
            using var harness = await InPartyAsync(persistent: true);
            await harness.Client.BeginSearchAsync("3v3");
            harness.CurrentTransport.EnqueueMessage(MatchFound);
            await TestHarness.Pump();
            await TestHarness.Pump();

            await harness.Client.ResumePartyAsync();
            harness.CurrentTransport.EnqueueMessage(PartyUpdate(true));
            await TestHarness.Pump();

            Assert.That(harness.Transports.Count, Is.EqualTo(2));
            Assert.That(harness.TicketProvider.CallCount, Is.EqualTo(2));
            Assert.That(harness.CurrentTransport.SentMessages, Is.EqualTo(new[] { "{\"action\":\"resume_party\"}" }));
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
            Assert.That(harness.Client.Party.Persistent, Is.True);
        }

        [Test]
        public async Task UnexpectedDrop_InAPersistentParty_ReconnectsAndResumes()
        {
            using var harness = await InPartyAsync(persistent: true);
            await harness.Client.BeginSearchAsync("3v3");

            harness.CurrentTransport.EnqueueClose();
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(harness.Transports.Count, Is.EqualTo(2));
            Assert.That(harness.CurrentTransport.SentMessages, Is.EqualTo(new[] { "{\"action\":\"resume_party\"}" }),
                "a resumed party does not get begin_search resent");
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
            Assert.That(harness.Client.Party, Is.Not.Null);
        }

        [Test]
        public async Task UnexpectedDrop_InALegacyParty_StillClearsAndCloses()
        {
            using var harness = await InPartyAsync(persistent: false);

            harness.CurrentTransport.EnqueueClose();
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(harness.Transports.Count, Is.EqualTo(1));
            Assert.That(harness.Client.Party, Is.Null);
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
        }

        [Test]
        public async Task PartyLeft_ClearsTheParty_AndAFollowingCloseDoesNotReconnect()
        {
            using var harness = await InPartyAsync(persistent: true);

            harness.CurrentTransport.EnqueueMessage(PartyLeft); // e.g. resume takeover on another device
            await TestHarness.Pump();
            harness.CurrentTransport.EnqueueClose();
            await TestHarness.Pump();
            await TestHarness.Pump();

            Assert.That(harness.Client.Party, Is.Null);
            Assert.That(harness.Transports.Count, Is.EqualTo(1), "must not loop back into the party");
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
        }

        [Test]
        public async Task ResumeDropLoop_IsCappedByMaxReconnectAttempts()
        {
            var options = new MatchmakingClientOptions { MaxReconnectAttempts = 2 };
            using var harness = new TestHarness(
                new Fakes.FakeTicketProvider(
                    Fakes.FakeTicketProvider.MakeTicket("1"), Fakes.FakeTicketProvider.MakeTicket("2"),
                    Fakes.FakeTicketProvider.MakeTicket("3"), Fakes.FakeTicketProvider.MakeTicket("4")),
                options);
            await InPartyAsync(persistent: true, harness);

            // Each resumed connection drops again before the server answers, so backoff never resets.
            for (int i = 0; i < 4; i++)
            {
                harness.CurrentTransport.EnqueueClose();
                await TestHarness.Pump();
                await TestHarness.Pump();
            }

            Assert.That(harness.Transports.Count, Is.EqualTo(3), "1 original + 2 resume attempts");
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Closed));
            Assert.That(harness.Client.Party, Is.Not.Null);
        }

        [Test]
        public async Task NotInParty_AnsweringAResume_ClearsTheParty()
        {
            using var harness = await InPartyAsync(persistent: true);
            ErrorData error = null;
            harness.Client.ErrorReceived += (e, _) => error = e;
            await harness.Client.ResumePartyAsync();

            harness.CurrentTransport.EnqueueMessage(
                "{\"action\":\"ERROR\",\"data\":{\"code\":\"NOT_IN_PARTY\",\"message\":\"gone\"}}");
            await TestHarness.Pump();

            Assert.That(error.Code, Is.EqualTo("NOT_IN_PARTY"));
            Assert.That(harness.Client.Party, Is.Null);
        }

        [Test]
        public async Task CloseAsync_KeepsAPersistentParty_ButNotALegacyOne()
        {
            using var persistent = await InPartyAsync(persistent: true);
            await persistent.Client.CloseAsync();
            Assert.That(persistent.Client.Party, Is.Not.Null);

            using var legacy = await InPartyAsync(persistent: false);
            await legacy.Client.CloseAsync();
            Assert.That(legacy.Client.Party, Is.Null);
        }

        [Test]
        public async Task PartyMemberOffline_OnBeginSearch_ResetsThePendingSearch()
        {
            using var harness = await InPartyAsync(persistent: true);
            PairiquiumErrorCode? code = null;
            harness.Client.ErrorReceived += (e, _) => code = ErrorCodes.Parse(e.Code);
            await harness.Client.BeginSearchAsync("3v3");

            harness.CurrentTransport.EnqueueMessage(
                "{\"action\":\"ERROR\",\"data\":{\"code\":\"PARTY_MEMBER_OFFLINE\",\"message\":\"bob is offline\"}}");
            await TestHarness.Pump();

            Assert.That(code, Is.EqualTo(PairiquiumErrorCode.PartyMemberOffline));
            Assert.That(ErrorCodes.IsTerminal("PARTY_MEMBER_OFFLINE"), Is.False);
            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
        }

        [Test]
        public async Task PartySkillSpreadTooWide_OnBeginSearch_ResetsThePendingSearch()
        {
            using var harness = await InPartyAsync(persistent: true);
            await harness.Client.BeginSearchAsync("3v3");

            harness.CurrentTransport.EnqueueMessage(
                "{\"action\":\"ERROR\",\"data\":{\"code\":\"PARTY_SKILL_SPREAD_TOO_WIDE\",\"message\":\"too wide\"}}");
            await TestHarness.Pump();

            Assert.That(harness.Client.State, Is.EqualTo(MatchmakingConnectionState.Connected));
        }
    }
}

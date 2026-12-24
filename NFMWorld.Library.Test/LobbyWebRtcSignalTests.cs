using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using TightPack;
using NFMWorldLibrary.Multiplayer;
using NFMWorldLibrary.Multiplayer.Archive;
using NFMWorldLibrary.Multiplayer.HttpMessages;
using NFMWorldLibrary.Multiplayer.Packets.C2S;
using NFMWorldLibrary.Multiplayer.Packets.S2C;
using NFMWorldLibrary.Cosmetics;
using NFMWorldLibrary.Gamemodes;
using NFMWorldLibrary.Util;


namespace NFMWorld.Library.Test;

/// The lobby-relayed browser WebRTC signaling path, against a stub game master on loopback.
/// The browser never reaches the game master: only offers the lobby validated and signed
/// (entitled account, session, issued token, bounded SDP) may cross this HTTP hop.
[TestClass]
public class LobbyWebRtcSignalTests
{
    private sealed class StubTransport : IMultiplayerServerTransport
    {
        public IReadOnlyCollection<uint> Connections => [];
        public event EventHandler<(uint ClientIndex, IPacketClientToServer Packet)>? PacketReceived;
        public event EventHandler<uint>? ClientConnecting;
        public event EventHandler<uint>? ClientConnected;
        public event EventHandler<uint>? ClientDisconnected;
        public ConcurrentQueue<(uint Client, object Packet)> Sent { get; } = new();
        public ConcurrentQueue<uint> Disconnected { get; } = new();

        public void Connect(uint client)
        {
            ClientConnecting?.Invoke(this, client);
            ClientConnected?.Invoke(this, client);
        }

        public void Receive(uint client, IPacketClientToServer packet) => PacketReceived?.Invoke(this, (client, packet));

        public void SendPacketToClient<T>(uint clientIndex, T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
            => Sent.Enqueue((clientIndex, packet));

        public void DisconnectClient(uint clientIndex)
        {
            Disconnected.Enqueue(clientIndex);
            ClientDisconnected?.Invoke(this, clientIndex);
        }

        public void SendPacketToClients<T>(ReadOnlySpan<uint> clientIndices, T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
        {
            foreach (var client in clientIndices)
                SendPacketToClient(client, packet, reliable);
        }

        public void BroadcastPacket<T>(T packet, bool reliable = true)
            where T : IPacketServerToClient<T>
            => Sent.Enqueue((0, packet));

        public void Start()
        {
        }

        public void Stop()
        {
        }
    }

    private sealed class StubArchive : HttpMessageHandler
    {
        public MatchReport? Report { get; private set; }
        public CosmeticItem[] Items { get; set; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;

            if (path == "/results/match")
                Report = await request.Content!.ReadFromJsonAsync<MatchReport>(ct);

            if (path.StartsWith("/inventory/account/", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(
                        new EntitlementsResponse(Items),
                        InventoryJsonContext.Default.EntitlementsResponse
                    )
                };

            var token = request.Headers.Authorization?.ToString().Split(' ')[^1] ?? "";
            var account = token switch
            {
                "token-1" => new ArchiveAccount(11, "racer", UserRole.User, 0, false, null, null, null, false, null, null),
                "token-2" => new ArchiveAccount(22, "spectator", UserRole.User, 0, false, null, null, null, false, null, null),
                _ => new ArchiveAccount(33, "stranger", UserRole.User, 0, false, null, null, null, false, null, null)
            };

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(account)
            };
        }
    }

    private sealed class StubGameMaster : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _cts = new();

        public ushort Port { get; }
        public Guid MatchKey { get; private set; }
        public ConcurrentQueue<C2S_WebRtcOffer> Offers { get; } = new();
        public Guid SpectatorToken { get; } = Guid.NewGuid();
        public string AnswerSdp { get; set; } = "v=0 answer";
        public string? OfferError { get; set; }
        public bool WrongCorrelation { get; set; }
        public bool LastOfferWasSigned { get; private set; }
        public TaskCompletionSource? OfferGate { get; set; }
        public HttpStatusCode CreateRaceStatus { get; set; } = HttpStatusCode.OK;
        public string CreateRaceError { get; set; } = "";

        private static readonly byte[] Secret = new byte[32];

        public StubGameMaster()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = (ushort)((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            _listener.Prefixes.Add($"http://localhost:{Port}/");
            _listener.Start();
            _ = RunAsync();
        }

        private async Task RunAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                HttpListenerContext context;

                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch
                {
                    return;
                }

                await HandleAsync(context);
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                var path = context.Request.Url?.AbsolutePath ?? "";
                using var memory = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(memory);
                var nonce = SecureHttpBody.ParseNonce(context.Request.Headers[SecureHttpBody.NonceHeader])!;
                var body = SecureHttpBody.OpenRequest(Secret, path, nonce, memory.ToArray())!;

                if (path == "/create-race")
                {
                    if (CreateRaceStatus != HttpStatusCode.OK)
                    {
                        var error = SecureHttpBody.SealResponse(
                            Secret,
                            path,
                            nonce,
                            (int)CreateRaceStatus,
                            Encoding.UTF8.GetBytes(CreateRaceError)
                        );
                        context.Response.StatusCode = (int)CreateRaceStatus;
                        context.Response.ContentType = "text/plain";
                        context.Response.ContentLength64 = error.Length;
                        await context.Response.OutputStream.WriteAsync(error);
                        context.Response.Close();

                        return;
                    }

                    var request = TightPackSerializer.Deserialize<Lobby2RaceServer_CreateRace>(body);
                    MatchKey = request.MatchKey;
                    var tokens = request.MatchGameplayInfo.Players.Keys
                        .ToDictionary(slot => slot, _ => Guid.NewGuid());
                    await RespondAsync(
                        context,
                        TightPackSerializer.Serialize(
                            new Lobby2RaceServer_CreateRaceResponse { PlayerSecretIds = tokens, SpectatorToken = SpectatorToken }
                        )
                    );

                    return;
                }

                if (path == "/register-spectator")
                {
                    await RespondAsync(
                        context,
                        TightPackSerializer.Serialize(
                            new Lobby2RaceServer_RegisterSpectatorResponse { JoinToken = SpectatorToken }
                        )
                    );

                    return;
                }

                if (path == "/webrtc/offer")
                {
                    LastOfferWasSigned =
                        context.Request.Headers["Authorization"] is { Length: > 0 }
                        && context.Request.Headers[Protocol.HeaderName] == Protocol.Version.ToString();
                    var offer = TightPackSerializer.Deserialize<C2S_WebRtcOffer>(body);
                    Offers.Enqueue(offer);
                    if (OfferGate is { } gate)
                        await gate.Task;
                    var answer = new S2C_WebRtcAnswer
                    {
                        RequestId = WrongCorrelation ? Guid.NewGuid() : offer.RequestId,
                        Sdp = OfferError is null ? AnswerSdp : null,
                        Error = OfferError
                    };
                    await RespondAsync(context, TightPackSerializer.Serialize(answer));

                    return;
                }

                context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                context.Response.Close();
            }
            catch
            {
                try
                {
                    context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;
                    context.Response.Close();
                }
                catch
                {
                }
            }
        }

        private static async Task RespondAsync(HttpListenerContext context, byte[] body)
        {
            var path = context.Request.Url!.AbsolutePath;
            var nonce = SecureHttpBody.ParseNonce(context.Request.Headers[SecureHttpBody.NonceHeader])!;
            body = SecureHttpBody.SealResponse(Secret, path, nonce, 200, body);
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength64 = body.Length;
            await context.Response.OutputStream.WriteAsync(body);
            context.Response.Close();
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _listener.Close();
        }
    }

    private sealed class Rig : IDisposable
    {
        public StubTransport Transport { get; } = new();
        public StubGameMaster GameMaster { get; } = new();
        public StubArchive Archive { get; } = new();
        public GameOrchestrator Lobby { get; }

        public Rig()
        {
            Lobby = new GameOrchestrator(
                Transport,
                new ArchiveClient(
                    "https://archive.invalid/",
                    "lobby",
                    Convert.ToBase64String(new byte[32]),
                    new HttpClient(Archive)
                ),
                new GameMasterRegistry([$"localhost:7000+{GameMaster.Port}"]),
                new GameMasterHttpClient("test", Convert.ToBase64String(new byte[32]))
            )
            {
                DropKeyIds = GameOrchestrator.ResolveDropKeyIds("trusted", null)
            };
        }

        public void Dispose()
        {
            Lobby.Stop();
            GameMaster.Dispose();
        }

        public async Task ConnectAndAuthenticateAsync(uint client, string token)
        {
            Transport.Connect(client);
            Transport.Receive(client, new C2S_Authenticate { Token = token });
            await WaitForPacketAsync<S2C_Authenticated>(client, packet => packet.Accepted);
        }

        public async Task<T> WaitForPacketAsync<T>(uint client, Func<T, bool> matches)
        {
            var deadline = Environment.TickCount64 + 5000;

            while (Environment.TickCount64 < deadline)
            {
                foreach (var entry in Transport.Sent)
                    if (entry.Client == client && entry.Packet is T packet && matches(packet))
                        return packet;
                await Task.Delay(10);
            }

            throw new AssertFailedException($"{typeof(T).Name} never arrived for client {client}");
        }

        /// Connects client 1, starts a solo race, and returns the session and issued join token.
        public async Task<(uint SessionId, Guid JoinToken)> StartRaceAsync()
        {
            await ConnectAndAuthenticateAsync(1, "token-1");
            Transport.Receive(1, new C2S_CreateSession
            {
                StageName = "nfm2/1_introductory", MaxPlayers = 4, GameMode = DefaultGamemodes.PvP,
                GameModeParameters = []
            });

            var state = await WaitForPacketAsync<S2C_LobbyState>(1, packet => packet.ActiveSessions.Count > 0);
            var session = state.ActiveSessions[0];
            Transport.Receive(1, new C2S_LobbyPlayerReadyState
            {
                SessionId = session.Id, IsReady = true, ReadyRevision = session.ReadyRevision
            });
            Transport.Receive(1, new C2S_LobbyStartRace { SessionId = session.Id });

            var started = await WaitForPacketAsync<S2C_RaceStarted>(1, packet => !packet.Spectator);

            return (session.Id, started.JoinInfo.JoinToken);
        }
    }

    [TestMethod]
    public async Task Identity_RelaysOnlyOwnedCosmetics()
    {
        using var rig = new Rig();
        rig.Archive.Items =
        [
            new CosmeticItem(1, "Red outline", CosmeticKind.OutlineColor, "", [0xFF0000], false, ItemRarity.Rare)
        ];
        await rig.ConnectAndAuthenticateAsync(1, "token-1");

        rig.Transport.Receive(1, new C2S_PlayerIdentity
        {
            PlayerName = "racer", SelectedVehicle = "nfmm/radicalone", Color = default,
            Cosmetics = new CarCosmetics { OutlineColor = new Color3(0, 0, 255), Trail = TrailStyle.Bubbles }
        });

        var state = await rig.WaitForPacketAsync<S2C_LobbyState>(
            1,
            packet => packet.Players.Any(p => p.Cosmetics?.OutlineColor is not null)
        );
        var cosmetics = state.Players.Single().Cosmetics!;
        Assert.AreEqual(new Color3(255, 0, 0), cosmetics.OutlineColor);
        Assert.AreEqual(TrailStyle.None, cosmetics.Trail);
    }

    [TestMethod]
    [DataRow("trusted", true)]
    [DataRow("other", false)]
    [DataRow(null, false)]
    public async Task MatchReport_DropsOnlyFromListedGameMasters(string? keyId, bool eligible)
    {
        using var rig = new Rig();
        await rig.StartRaceAsync();
        var player = rig.Transport.Sent.Select(p => p.Packet).OfType<S2C_RaceStarted>().First()
            .MatchGameplayInfo.Players.Values.Single();

        await rig.Lobby.ReportMatchResultsAsync(
            rig.GameMaster.MatchKey,
            new RaceResults
            {
                GamemodeId = DefaultGamemodes.PvP,
                RaceDuration = TimeSpan.FromMinutes(1),
                Standings =
                [
                    new RaceStanding { PlayerId = player.Id, FinishPosition = 0, Checkpoints = 7, Killed = [player.Id] },
                    new RaceStanding { PlayerId = player.Id, FinishPosition = 1 }
                ]
            },
            null,
            keyId,
            CancellationToken.None
        );

        var report = rig.Archive.Report!;
        Assert.AreEqual(eligible, report.DropEligible);
        var reported = report.Players.Single();
        Assert.AreEqual(11, reported.AccountId);
        Assert.AreEqual(7, reported.Checkpoints);
        Assert.AreEqual(0, reported.Killed!.Length);
    }

    [TestMethod]
    public async Task RefusedRaceCreation_DoesNotTakeTheOnlyGameMasterOutOfRotation()
    {
        using var rig = new Rig();
        rig.GameMaster.CreateRaceStatus = HttpStatusCode.BadRequest;
        rig.GameMaster.CreateRaceError = "Stage 'elo/Zero Margin' is not available online.";

        await rig.ConnectAndAuthenticateAsync(1, "token-1");
        rig.Transport.Receive(1, new C2S_CreateSession
        {
            StageName = "nfm2/1_introductory", MaxPlayers = 4, GameMode = DefaultGamemodes.PvP,
            GameModeParameters = []
        });
        var state = await rig.WaitForPacketAsync<S2C_LobbyState>(1, packet => packet.ActiveSessions.Count > 0);
        var session = state.ActiveSessions[0];

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var revision = state.ActiveSessions.Single(active => active.Id == session.Id).ReadyRevision;
            rig.Transport.Sent.Clear();
            rig.Transport.Receive(1, new C2S_LobbyPlayerReadyState
            {
                SessionId = session.Id, IsReady = true, ReadyRevision = revision
            });
            rig.Transport.Receive(1, new C2S_LobbyStartRace { SessionId = session.Id });

            await rig.WaitForPacketAsync<S2C_RaceFailedToStart>(1, _ => true);
            state = await rig.WaitForPacketAsync<S2C_LobbyState>(
                1,
                packet => packet.ActiveSessions.Any(active => active.Id == session.Id && active.ReadyRevision > revision)
            );
        }

        rig.GameMaster.CreateRaceStatus = HttpStatusCode.OK;
        var retryRevision = state.ActiveSessions.Single(active => active.Id == session.Id).ReadyRevision;
        rig.Transport.Sent.Clear();
        rig.Transport.Receive(1, new C2S_LobbyPlayerReadyState
        {
            SessionId = session.Id, IsReady = true, ReadyRevision = retryRevision
        });
        rig.Transport.Receive(1, new C2S_LobbyStartRace { SessionId = session.Id });

        await rig.WaitForPacketAsync<S2C_RaceStarted>(1, packet => !packet.Spectator);
    }

    private static C2S_WebRtcOffer Offer(Guid requestId, uint sessionId, Guid token, string sdp = "v=0 offer")
        => new() { RequestId = requestId, SessionId = sessionId, JoinToken = token, Sdp = sdp };

    [TestMethod]
    public async Task MemberOffer_IsForwardedToTheSelectedGameMasterAndCorrelates()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        var requestId = Guid.NewGuid();

        rig.Transport.Receive(1, Offer(requestId, sessionId, token));
        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);

        Assert.AreEqual("v=0 answer", answer.Sdp);
        Assert.IsNull(answer.Error);
        Assert.IsTrue(rig.GameMaster.LastOfferWasSigned, "the lobby must sign the GM call and declare its protocol");
        var forwarded = rig.GameMaster.Offers.Single();
        Assert.AreEqual(requestId, forwarded.RequestId);
        Assert.AreEqual(sessionId, forwarded.SessionId);
        Assert.AreEqual(token, forwarded.JoinToken);
        Assert.AreEqual("v=0 offer", forwarded.Sdp);
    }

    [TestMethod]
    public async Task Offer_WithWrongTokenWrongSessionOrAnotherAccount_IsRefusedAndNotForwarded()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        await rig.ConnectAndAuthenticateAsync(3, "token-3");

        var wrongToken = Guid.NewGuid();
        rig.Transport.Receive(1, Offer(wrongToken, sessionId, Guid.NewGuid()));
        var refusedToken = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == wrongToken);
        Assert.IsNotNull(refusedToken.Error);
        Assert.IsNull(refusedToken.Sdp);

        var wrongSession = Guid.NewGuid();
        rig.Transport.Receive(1, Offer(wrongSession, sessionId + 999, token));
        var refusedSession = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == wrongSession);
        Assert.IsNotNull(refusedSession.Error);

        var stranger = Guid.NewGuid();
        rig.Transport.Receive(3, Offer(stranger, sessionId, token));
        var refusedStranger = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(3, packet => packet.RequestId == stranger);
        Assert.IsNotNull(refusedStranger.Error);
        Assert.IsNull(refusedStranger.Sdp);

        Assert.AreEqual(0, rig.GameMaster.Offers.Count, "no refused offer may reach the game master");
    }

    [TestMethod]
    public async Task MemberOffer_AfterLeavingRace_IsRefused()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        rig.Transport.Receive(1, new C2S_LeaveSession { SessionId = sessionId });
        var requestId = Guid.NewGuid();
        rig.Transport.Receive(1, Offer(requestId, sessionId, token));
        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);
        Assert.IsNotNull(answer.Error);
        Assert.IsEmpty(rig.GameMaster.Offers);
    }

    [TestMethod]
    public async Task SpectatorOffer_IsForwardedWithTheSpectatorTokenAndCorrelates()
    {
        using var rig = new Rig();
        var (sessionId, _) = await rig.StartRaceAsync();
        await rig.ConnectAndAuthenticateAsync(2, "token-2");
        rig.Transport.Receive(2, new C2S_SpectateSession { SessionId = sessionId });

        var watching = await rig.WaitForPacketAsync<S2C_RaceStarted>(2, packet => packet.Spectator);
        var requestId = Guid.NewGuid();
        rig.Transport.Receive(2, Offer(requestId, sessionId, watching.JoinInfo.JoinToken));

        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(2, packet => packet.RequestId == requestId);
        Assert.AreEqual("v=0 answer", answer.Sdp);
        Assert.IsNull(answer.Error);
        Assert.AreEqual(watching.JoinInfo.JoinToken, rig.GameMaster.Offers.Single().JoinToken);
    }

    [TestMethod]
    public async Task Offer_WithMultibyteSdpOverTheByteBound_IsRefusedBeforeForwarding()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();

        // Fewer chars than the cap, more UTF-8 bytes: the bound is bytes, not chars.
        var sdp = new string('é', GameOrchestrator.MaxWebRtcSdpBytes / 2 + 1);
        Assert.IsTrue(sdp.Length < GameOrchestrator.MaxWebRtcSdpBytes);
        var requestId = Guid.NewGuid();
        rig.Transport.Receive(1, Offer(requestId, sessionId, token, sdp));

        var refused = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);
        Assert.IsNotNull(refused.Error);
        Assert.IsNull(refused.Sdp);
        Assert.AreEqual(0, rig.GameMaster.Offers.Count);
    }

    [TestMethod]
    public async Task OffersBeyondThePerConnectionInFlightBound_AreRefusedWhileEarlierOnesComplete()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.GameMaster.OfferGate = gate;

        var requestIds = Enumerable.Range(0, GameOrchestrator.MaxWebRtcRequestsPerConnection + 1)
            .Select(_ => Guid.NewGuid()).ToArray();
        foreach (var requestId in requestIds)
            rig.Transport.Receive(1, Offer(requestId, sessionId, token));

        var refused = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestIds[^1]);
        Assert.IsNotNull(refused.Error, "the offer beyond the bound is refused at once, not queued");

        gate.TrySetResult();

        foreach (var requestId in requestIds[..^1])
        {
            var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);
            Assert.AreEqual("v=0 answer", answer.Sdp);
        }

        Assert.AreEqual(GameOrchestrator.MaxWebRtcRequestsPerConnection, rig.GameMaster.Offers.Count);
    }

    [TestMethod]
    public async Task DisconnectWhileForwarding_NeverDeliversTheStaleAnswerToTheReusedIndex()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.GameMaster.OfferGate = gate;
        var requestId = Guid.NewGuid();
        rig.Transport.Receive(1, Offer(requestId, sessionId, token));

        // The game master has the offer; the asking connection then goes away and its
        // index is handed to a different account.
        var deadline = Environment.TickCount64 + 5000;
        while (rig.GameMaster.Offers.IsEmpty && Environment.TickCount64 < deadline)
            await Task.Delay(10);
        Assert.AreEqual(1, rig.GameMaster.Offers.Count);

        rig.Transport.DisconnectClient(1);
        await rig.ConnectAndAuthenticateAsync(1, "token-3");
        gate.TrySetResult();
        await Task.Delay(300);

        Assert.IsFalse(
            rig.Transport.Sent.Any(entry => entry.Packet is S2C_WebRtcAnswer answer && answer.RequestId == requestId),
            "a disconnected or replaced connection must not complete its stale answer"
        );
    }

    [TestMethod]
    public async Task ReconnectWithTheIssuedToken_CanOfferAgainOnTheNewConnection()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        rig.Transport.DisconnectClient(1);
        await rig.ConnectAndAuthenticateAsync(9, "token-1");

        var requestId = Guid.NewGuid();
        rig.Transport.Receive(9, Offer(requestId, sessionId, token));
        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(9, packet => packet.RequestId == requestId);

        Assert.AreEqual("v=0 answer", answer.Sdp);
        Assert.AreEqual(token, rig.GameMaster.Offers.Single().JoinToken);
    }

    [TestMethod]
    public async Task GameMasterError_CorrelatesToTheBrowserAsAnErrorAnswer()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        rig.GameMaster.OfferError = "invalid SDP";
        var requestId = Guid.NewGuid();

        rig.Transport.Receive(1, Offer(requestId, sessionId, token));
        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);

        Assert.AreEqual("invalid SDP", answer.Error);
        Assert.IsNull(answer.Sdp);
    }

    [TestMethod]
    public async Task GameMasterAnswerForAnotherRequest_IsNeverDeliveredAsThisOnesAnswer()
    {
        using var rig = new Rig();
        var (sessionId, token) = await rig.StartRaceAsync();
        rig.GameMaster.WrongCorrelation = true;
        var requestId = Guid.NewGuid();

        rig.Transport.Receive(1, Offer(requestId, sessionId, token));
        var answer = await rig.WaitForPacketAsync<S2C_WebRtcAnswer>(1, packet => packet.RequestId == requestId);

        Assert.IsNotNull(answer.Error);
        Assert.IsNull(answer.Sdp);
    }
}

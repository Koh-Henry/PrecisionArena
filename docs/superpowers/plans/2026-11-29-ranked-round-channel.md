# Ranked Round Channel Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ranked rounds travel over UDP, encrypted with DTLS 1.2 from BouncyCastle, with every message repeated until acknowledged. WSS keeps sign-in and the lobby, and carries rounds whenever UDP can't. The network gate then reruns over the channel.

**Architecture:**
- **Delivery:** a sans-I/O delivery layer in `shared/Protocol` frames messages, repeats them and delivers them once, in order. Both ends share it.
- **Server side:** in `server/PrecisionArena.Server/Channel/`:
  - a UDP listener with DTLS sessions and cookie checks;
  - a binder that ties a session to the `PlayerConnection` that issued its token.
  - `PlayerConnection` then routes round messages and pings by the path in use.
- **Game side:** a new engine-free project, `shared/ClientCore.Channel`, holds the DTLS link and `ChannelRankedTransport`, a composite `IRankedTransport` over WSS and the channel. `RankedConnection` and `RankedSessionClient` don't change.

**Tech Stack:**
- .NET 10 (SDK 10.0.403) with Kestrel WebSockets.
- BouncyCastle.Cryptography 2.7.0 (`Org.BouncyCastle.Tls`: `DtlsServerProtocol`, `DtlsClientProtocol`, `DtlsVerifier`, `DatagramTransport`, `DefaultTlsServer`, `DefaultTlsClient`, `BcTlsCrypto`).
- System.Text.Json source generation and xUnit 2.9.3.
- `tc netem` in WSL2 for the gate.

**Spec:**
- `docs/superpowers/specs/2026-11-29-ranked-round-channel-design.md` (the channel spec, which wins where the two differ);
- `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md` (the foundation spec).

**Where this plan sits:**
- **Before it:** plan 1 (`docs/superpowers/plans/2026-11-28-ranked-round-and-network-gate.md`) has Tasks 1–13 done. Its gate failed over WSS.
- **Plan 1's Task 14 is superseded.** The executor writes `Task 14: superseded by 2026-11-29-ranked-round-channel Task 11` in plan 1's ledger, and this plan's Task 11 records the decision instead.
- **Stop points:**
  - Task 3 is the spike's stop point. If DTLS handshakes don't hold up under loss, stop and report.
  - Task 11 is the gate's stop point.
- **After it:** plans 2–4 keep their scope. Plan 4 adds `ClientCore.Channel` to the game, with its DLL in the export allowlist.

## Global Constraints

Plan 1's Global Constraints all still apply, and the executor reads them there. In particular: toolchain, shared code, ruleset, timing rules v1, messages, error codes, boundaries, login, test projects, secrets, installs, commits, locking and vocabulary.

These are new or changed:
- **Packages:**
  - `BouncyCastle.Cryptography` `[2.7.0]` goes in exactly two projects: `server/PrecisionArena.Server` and `shared/ClientCore.Channel`.
  - Both set `RestorePackagesWithLockFile` to true and commit `packages.lock.json`.
  - `shared/Simulation`, `shared/Protocol`, `shared/ClientCore` and the game project (`client/`) stay package-free.
  - The game doesn't reference `ClientCore.Channel` in this plan.
- **DTLS:**
  - DTLS 1.2 only (`ProtocolVersion.DTLSv12.Only()`).
  - Cipher suites `TLS_ECDHE_ECDSA_WITH_AES_128_GCM_SHA256` and `TLS_ECDHE_ECDSA_WITH_AES_256_GCM_SHA384`, and nothing else.
  - No renegotiation. The cookie exchange is required.
  - Handshake timeout 5,000 ms (`GetHandshakeTimeoutMillis`).
  - The handshake resend timer starts at 250 ms (`GetHandshakeResendTimeMillis`; BouncyCastle's default is 1 s). This is a plan-time call: it keeps a handshake with three lost flights under 5 s at profile C.
  - The server uses the WSS certificate and key, which is ECDSA P-256.
  - The game checks the presented key with `CertificatePin.Matches`.
  - Each handshake gets a fresh `BcTlsCrypto`.
  - No call passes `waitMillis` 0 to BouncyCastle, because 0 means wait forever. Receive loops use 100 ms.
- **Channel numbers (`ChannelLimits`):**

  | Value | Setting |
  |---|---|
  | Plaintext datagram | ≤ 1,200 bytes |
  | One message | ≤ 1,100 bytes |
  | Resend interval | 16,667 µs (2 ticks) |
  | Unacknowledged messages | ≤ 64; the 65th overflows |
  | Held out of order | ≤ 64 ahead of the next expected message |
  | Datagrams from one peer | > 250 per second is a flood |
  | Sessions | ≤ 64 in total, ≤ 4 per IP address |
  | Token | 32 random bytes as 64 lowercase hex; single use; valid 10,000 ms |
  | Switch window | 10,000 ms |
  | Game gives up | 5,000 ms after `channelOffer`; no retry |
  | UDP payload limit given to DTLS | 1,472 bytes |

- **Paths:**
  - **Always WSS:** `hello`, `welcome`, `channelOffer`, and an `error` that closes the connection.
  - **On the channel once switched:**
    - `bind` and `bound`;
    - `startRound`, `roundStarting`, `targetSpawned`, `targetChanged`, `shot`, `shotDecided`, `stopRound` and `roundEnded`;
    - `ping` and `pong`;
    - a non-closing `error`.
  - A round message (`startRound`, `shot`, `stopRound`) on the path not in use is `protocolViolation`.
  - A `pong` is matched by its id on either path.
  - `hello` on the channel, and `bind` on WSS, are `protocolViolation`.
- **Switching:**
  - The connection switches when the game acknowledges `bound`.
  - A datagram's acknowledgement is handled before its messages.
  - A `bind` is refused (the session is closed) while a round is running, before `welcome`, or when the connection already has a channel.
- **Failures:**
  - A pin mismatch on the channel closes the whole game connection. There's no fallback.
  - Losing a switched channel loses the connection: `connectionLost`, and the round is aborted.
  - A switched peer that floods or sends a malformed frame or message gets `protocolViolation`.
- **WSS keep-alive:** ping frames every 5,000 ms, and close after 15,000 ms without an answer (`WebSocketOptions.KeepAliveInterval` and `KeepAliveTimeout`).
- **Config (`RankedServerOptions`):**

  | Setting | Default |
  |---|---|
  | `ChannelEnabled` | true |
  | `ChannelPort` | null, meaning the same number as `Port` |
  | `ChannelAdvertisedPort` | null, meaning the bound UDP port |
  | `ChannelSwitchWindowMs` | 10000 |
  | `KeepAliveIntervalMs` | 5000 |
  | `KeepAliveTimeoutMs` | 15000 |

- **Protocol:** `RankedProtocol.Version` is 2.
- **Records:**
  - The envelope gains `Transport`, either `"channel"` or `"wss"`.
  - `RankedEnvelope.CurrentFormatVersion` is 2.
  - Rounds over WSS count for the board.
- **Clocks:**
  - Server times come from `ServerClock.NowUs`, game times from `ISessionClock`.
  - A message's arrival time is that of the datagram that first carried it.

## Review Focus

1. **The gate silently measuring WSS.** If UDP is blocked inside WSL, every bot falls back and the gate would score TCP as the channel. Expected: the gate fails when any round ran on another transport than the one asked for.
   - Covered by Task 10: `A_round_on_another_transport_than_asked_fails_the_gate`.
2. **UDP blocked on a player's network, with the 3 s pong timeout shorter than the 5 s give-up.** Expected: pongs keep flowing over WSS while the channel is tried, and the round starts over WSS after the give-up.
   - Covered by Task 9: `With_udp_blocked_the_round_starts_over_wss_after_the_give_up_time_and_pongs_keep_flowing`.
3. **The server on Windows, where a UDP socket reports a vanished peer's ICMP "port unreachable" as a receive error.** Expected: one game that disappears never stops the listener for everyone else.
   - Covered by Task 2: `A_game_that_vanishes_does_not_stop_the_listener_for_others`.
4. **The game on Windows at the default 15.6 ms timer resolution.** A send loop that sleeps would hold every shot and pong up to 15 ms, aging shots and inflating RTT. Expected: sends leave at once.
   - Covered by Task 9: `Loopback_rtt_over_the_channel_stays_under_five_milliseconds`.
5. **Copies of one message.** A shot that arrives twice, or after a lost first copy, must be decided once and judged by its earliest arrival.
   - Covered by Task 4: `A_repeated_message_is_delivered_once_with_its_first_arrival_time` and `A_message_held_out_of_order_keeps_its_first_arrival_time`.
   - Covered by Task 8: `A_message_sent_twice_is_handled_once`.

---

## File Structure

```
shared/
├── Protocol/Ranked/Channel/          # package-free, shared by both ends
│   ├── ChannelLimits.cs              # the numbers above
│   ├── ChannelFrame.cs               # datagram framing (ChannelMessage, ChannelFrameDecodeResult)
│   └── ChannelDelivery.cs            # repeat-until-acknowledged state (ChannelDelivered, ChannelReceipt)
├── Protocol/Ranked/                  # + ChannelOfferMessage, BoundMessage, BindMessage; Version 2
└── ClientCore.Channel/               # NEW project: ClientCore + Protocol + BouncyCastle
    ├── ChannelDtlsClient.cs          # Connect; RankedDtlsClient, PinnedServerAuthentication (internal)
    ├── ChannelPinMismatchException.cs
    ├── UdpDatagramTransport.cs       # internal, connected UDP socket
    ├── ChannelLink.cs                # a DTLS link to the server's channel
    └── ChannelRankedTransport.cs     # IRankedTransport over WSS + channel; ChannelState, ChannelTransportOptions
server/
├── PrecisionArena.Ranked/Replay/RankedTransports.cs   # "channel", "wss"
└── PrecisionArena.Server/Channel/
    ├── ChannelCredentials.cs         # the WSS certificate as BouncyCastle credentials
    ├── ChannelDtlsServer.cs          # Accept, CreateVerifier; RankedDtlsServer (internal)
    ├── ChannelListener.cs            # UDP socket, cookies, sessions (ChannelListenerOptions, IChannelSessionSink, ChannelCloseReasons)
    ├── ChannelSession.cs             # one DTLS session; PeerDatagramTransport (internal)
    ├── ChannelTokens.cs              # single-use bind tokens
    ├── ChannelBinder.cs              # sessions → connections (internal)
    └── BoundChannel.cs               # a session + its ChannelDelivery (internal)
tests/
├── Protocol.Tests/                   # ChannelFrameTests, ChannelDeliveryTests, LossyLink
├── Server.Tests/                     # ChannelTokensTests, architecture
├── ClientCore.Tests/                 # architecture
├── Ranked.TestSupport/               # DatagramPipe, RecordingChannelSink, RawChannelClient; bot and gate changes
├── Ranked.IntegrationTests/          # ChannelDtlsTests, ChannelListenerTests, ChannelBindingTests, ChannelRoundTests, ChannelTransportTests
└── Ranked.NetworkGate/HandshakeRun.cs
tools/network_gate.sh, tools/network_gate.ps1
docs/ranked-network-gate.md, docs/decisions/0003-ranked-server-dotnet-round-channel.md
```

Commands used throughout:
- One class: `dotnet test <project.csproj> --filter "FullyQualifiedName~<Class>"`
- Everything: `pwsh tools/test.ps1`

---

### Task 1: DTLS peers over an in-memory pipe

**Files:**
- Create: `shared/Protocol/Ranked/Channel/ChannelLimits.cs`
- Create: `shared/ClientCore.Channel/PrecisionArena.ClientCore.Channel.csproj`, `ChannelDtlsClient.cs`, `ChannelPinMismatchException.cs`, `packages.lock.json`
- Create: `server/PrecisionArena.Server/Channel/ChannelCredentials.cs`, `ChannelDtlsServer.cs`
- Create: `tests/Ranked.TestSupport/DatagramPipe.cs`, `tests/Ranked.IntegrationTests/ChannelDtlsTests.cs`
- Modify: `PrecisionArena.sln`, `server/PrecisionArena.Server/PrecisionArena.Server.csproj` (+ `packages.lock.json`), `tests/Ranked.TestSupport/PrecisionArena.Ranked.TestSupport.csproj`, `tests/Ranked.TestSupport/TestCertificates.cs`, every test `packages.lock.json` that restore changes

**Interfaces:**
- Produces:
  - **`public static class ChannelLimits`** (in `PrecisionArena.Protocol`), the constants every later task uses:
    - `MaxDatagramBytes` 1200, `MaxMessageBytes` 1100, `ResendIntervalUs` 16_667;
    - `MaxUnacknowledged` 64, `MaxHeldOutOfOrder` 64, `MaxDatagramsPerSecond` 250;
    - `HandshakeTimeoutMs` 5000, `HandshakeResendMs` 250, `SwitchWindowMs` 10_000, `GiveUpMs` 5000;
    - `TokenBytes` 32, `MaxSessions` 64, `MaxSessionsPerAddress` 4, `UdpPayloadLimit` 1472;
    - `FrameVersion` (byte) 1.
  - `public sealed class ChannelCredentials` with `public static ChannelCredentials FromCertificate(X509Certificate2 certificate)`.
  - `public static class ChannelDtlsServer` with:
    - `public static DtlsTransport Accept(ChannelCredentials credentials, DatagramTransport transport, DtlsRequest? request)`;
    - `public static DtlsVerifier CreateVerifier()`.
  - `public static class ChannelDtlsClient` with `public static DtlsTransport Connect(DatagramTransport transport, string pin)`. It throws `ChannelPinMismatchException` when the key doesn't match.
  - `public sealed class DatagramPipe` (TestSupport):
    - `public static (DatagramTransport Client, DatagramTransport Server) Create(Func<int, bool>? dropClientToServer = null)`;
    - the predicate takes the datagram's index.

- [ ] **Step 1: Add the projects and the package**
  - Create `PrecisionArena.ClientCore.Channel.csproj`:
    - `net10.0`, RootNamespace `PrecisionArena.ClientCore.Channel`;
    - references `../ClientCore` and `../Protocol`;
    - `PackageReference Include="BouncyCastle.Cryptography" Version="[2.7.0]"` and `RestorePackagesWithLockFile` true;
    - a comment saying it's the only shared project with a package, and that the game takes it in plan 4.
  - Add the same reference and lock setting to `PrecisionArena.Server.csproj`.
  - Add the new project to `PrecisionArena.sln` under `shared`.
  - Reference it from `PrecisionArena.Ranked.TestSupport.csproj`.
- [ ] **Step 2: Restore and lock**

  Run: `dotnet restore PrecisionArena.sln --force-evaluate`
  Expected: success. New lock files exist for the two projects, and the test lock files that reach them gain `BouncyCastle.Cryptography` 2.7.0.

- [ ] **Step 3: Write the failing tests in `ChannelDtlsTests`**
  - **Setup:** each test runs `ChannelDtlsServer.Accept` on one thread and `ChannelDtlsClient.Connect` on another, over `DatagramPipe.Create()`.
  - **Certificates:** from `TestCertificates.CreateServer()`, with the pin from `CertificatePin.Compute`.
  - The tests:
    - `The_handshake_completes_and_records_flow_both_ways`: a 100-byte record each way arrives intact.
    - `A_wrong_pin_fails_the_handshake_as_a_pin_mismatch`:
      - `Connect` throws `ChannelPinMismatchException` when given a pin computed from a second `CreateServer()` certificate.
      - The server's `Accept` throws.
    - `A_client_offering_only_dtls_1_0_is_refused`: a test `DefaultTlsClient` subclass whose `GetSupportedVersions` is `ProtocolVersion.DTLSv10.Only()`. `Accept` throws.
    - `A_client_offering_no_allowed_cipher_suite_is_refused`: a test client offering only `TLS_ECDHE_ECDSA_WITH_CHACHA20_POLY1305_SHA256`. `Accept` throws.
    - `The_handshake_survives_a_lost_flight`: `dropClientToServer: i => i == 1` drops the client's second datagram, and the handshake still completes within 2 s.
    - `One_thread_sending_while_another_receives_loses_nothing`:
      - After the handshake, the client sends 10,000 numbered records while one thread on each side receives and the server sends 10,000 back.
      - All 20,000 arrive and no exception is thrown.
    - `Credentials_refuse_a_key_that_is_not_ecdsa_p256`: an RSA 2048 self-signed certificate gives `ArgumentException`, with "ECDSA P-256" in the message.

- [ ] **Step 4: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~ChannelDtlsTests"`
  Expected: FAIL with a build error, because `ChannelDtlsServer`, `ChannelDtlsClient` and `DatagramPipe` don't exist yet.

- [ ] **Step 5: Implement**
  - **`ChannelLimits`:** the values in Interfaces.
  - **`DatagramPipe`:** two queues of byte arrays.
    - `Receive` waits up to `waitMillis` (0 means forever) and returns −1 on timeout.
    - The send and receive limits are `ChannelLimits.UdpPayloadLimit`.
  - **`ChannelCredentials.FromCertificate`:**
    - It takes the key from `GetECDsaPrivateKey()`. That key must be on curve `nistP256`, or it throws `ArgumentException`.
    - It converts the key with `PrivateKeyFactory.CreateKey(key.ExportPkcs8PrivateKey())`.
    - It converts the certificate from `certificate.RawData` into a BouncyCastle `Certificate` of one `BcTlsCertificate`.
    - A key that won't export gives `ArgumentException`, saying to load the PFX with `X509KeyStorageFlags.Exportable`.
  - **`RankedDtlsServer`:** internal, deriving from `DefaultTlsServer`.
    - It overrides `GetSupportedVersions`, `GetSupportedCipherSuites`, `GetHandshakeTimeoutMillis` (`HandshakeTimeoutMs`) and `GetHandshakeResendTimeMillis` (`HandshakeResendMs`).
    - `GetECDsaSignerCredentials` returns a `BcDefaultTlsCredentialedSigner` with `new SignatureAndHashAlgorithm(HashAlgorithm.sha256, SignatureAlgorithm.ecdsa)`.
  - **`ChannelDtlsServer.Accept`:** `new DtlsServerProtocol().Accept(server, transport, request)`. When `request` is null, the protocol runs the cookie exchange itself.
  - **`CreateVerifier`:** `new DtlsVerifier(new BcTlsCrypto())`.
  - **`RankedDtlsClient`:** internal, with the same four overrides. `GetAuthentication` returns a `PinnedServerAuthentication`, which:
    - loads `serverCertificate.Certificate.GetCertificateAt(0).GetEncoded()` with `X509CertificateLoader.LoadCertificate`;
    - checks it with `CertificatePin.Matches`;
    - on a mismatch, sets `Mismatched` and throws `new TlsFatalAlert(AlertDescription.bad_certificate)`.
    - `Connect` turns any exception after `Mismatched` into `ChannelPinMismatchException`. The flag, not the exception type, decides.
  - **`TestCertificates.CreateServer`:** loads with `X509KeyStorageFlags.Exportable`.
  - **If the concurrency test fails,** don't weaken it. Rule in the ledger that each session's `DtlsTransport` is owned by one thread, which also sends from a queue, and carry that into Task 2.
- [ ] **Step 6: Run the tests to see them pass**

  Run: the Step 4 command.
  Expected: PASS, 7 tests.

- [ ] **Step 7: Commit**

```bash
git add shared/ClientCore.Channel/PrecisionArena.ClientCore.Channel.csproj shared/ClientCore.Channel/packages.lock.json PrecisionArena.sln server/PrecisionArena.Server/PrecisionArena.Server.csproj server/PrecisionArena.Server/packages.lock.json tests/*/packages.lock.json tests/Ranked.TestSupport/PrecisionArena.Ranked.TestSupport.csproj
git commit -m "build: add bouncycastle for the ranked round channel"
git add shared/Protocol/Ranked/Channel server/PrecisionArena.Server/Channel tests/Ranked.TestSupport tests/Ranked.IntegrationTests/ChannelDtlsTests.cs shared/ClientCore.Channel
git commit -m "feat: add dtls 1.2 peers for the ranked round channel"
```

---

### Task 2: The UDP listener and the game's link

**Files:**
- Create: `server/PrecisionArena.Server/Channel/ChannelListener.cs`, `ChannelSession.cs`
- Create: `shared/ClientCore.Channel/UdpDatagramTransport.cs`, `ChannelLink.cs`
- Create: `tests/Ranked.TestSupport/RecordingChannelSink.cs`, `tests/Ranked.IntegrationTests/ChannelListenerTests.cs`

**Interfaces:**
- Consumes: Task 1's `ChannelCredentials`, `ChannelDtlsServer`, `ChannelDtlsClient` and `ChannelPinMismatchException`.
- Produces:
  - **Listener types:**
    - `public sealed record ChannelListenerOptions(IPAddress Address, int Port, int MaxSessions = ChannelLimits.MaxSessions, int MaxSessionsPerAddress = ChannelLimits.MaxSessionsPerAddress, int MaxDatagramsPerSecond = ChannelLimits.MaxDatagramsPerSecond)`.
    - `public interface IChannelSessionSink`, with `void OnEstablished(ChannelSession session)`, `void OnDatagram(ChannelSession session, byte[] datagram, long arrivalUs)` and `void OnClosed(ChannelSession session, string reason)`. Calls come from session threads, never under a listener lock.
    - `public static class ChannelCloseReasons`, with `Flooded = "flooded"`, `Closed = "closed"`, `Failed = "failed"` and `Stopped = "stopped"`.
    - `public sealed class ChannelListener : IDisposable`:
      - constructor `(ChannelListenerOptions options, ChannelCredentials credentials, IChannelSessionSink sink, ILogger logger)`;
      - `void Start()`;
      - `int Port { get; }`, the bound port, valid after `Start`;
      - `int SessionCount { get; }`, counting handshaking and established sessions.
    - `public sealed class ChannelSession`:
      - `IPEndPoint Remote { get; }` and `long EstablishedUs { get; }`;
      - `void Send(ReadOnlySpan<byte> datagram)`, which is thread-safe and a no-op once closed;
      - `void Close(string reason)`, which is idempotent, raises `OnClosed` once, and sends a DTLS close.
  - **Game side:** `public sealed class ChannelLink : IDisposable`:
    - `public static Task<ChannelLink> ConnectAsync(string host, int port, string pin, ISessionClock clock, CancellationToken cancellationToken)`;
    - `void Start(Action<byte[], long> received, Action<string> closed)`;
    - `void Send(ReadOnlySpan<byte> datagram)`, which is thread-safe;
    - `Dispose()`.
    - `received` gets each plaintext datagram with its arrival time. `closed` is raised once, never after `Dispose`.
  - **`RecordingChannelSink` (TestSupport):** records `Established`, a list of `(ChannelSession, byte[], long)` datagrams and `Closed` reasons, with `Task WaitForAsync(Func<bool> condition, TimeSpan timeout)`.

- [ ] **Step 1: Write the failing tests in `ChannelListenerTests`**
  - **Setup:** each starts a listener on 127.0.0.1 port 0 with `TestCertificates` and a `RecordingChannelSink`.
  - The tests:
    - `A_link_reaches_an_established_session_and_datagrams_flow_both_ways`:
      - `ConnectAsync` returns, and the sink sees one `Established` whose `Remote` port is the link's local port.
      - A 50-byte datagram reaches the sink, and one sent back by `session.Send` reaches the link's `received`.
      - Both carry arrival times within 50 ms of now.
    - `A_hello_without_a_cookie_gets_one_small_reply_and_no_session`:
      - A recording `DatagramTransport` captures the first datagram `ChannelDtlsClient.Connect` sends, its ClientHello.
      - A raw UDP socket sends those bytes to the listener and gets exactly one reply within 1 s, shorter than the ClientHello.
      - `SessionCount` stays 0, and there's no `Established`.
    - `A_fifth_link_from_one_address_is_ignored`:
      - Four links connect.
      - A fifth `ConnectAsync`, with a 1 s cancellation, throws `OperationCanceledException`.
      - `SessionCount` is 4.
    - `A_peer_over_the_datagram_rate_is_closed_as_flooded`: a link sends 400 datagrams in under a second, and the sink records `Closed` with `ChannelCloseReasons.Flooded`.
    - `A_game_that_vanishes_does_not_stop_the_listener_for_others`:
      - Link A is disposed, and the server sends to A's session 20 times.
      - Link B then exchanges 10 datagrams both ways.
      - This runs on Windows and Linux.
    - `Datagrams_after_a_session_closed_get_no_state`:
      - The test closes the session, and the link keeps sending 20 datagrams.
      - `SessionCount` stays 0, there's no second `Established`, and nothing comes back to the link.
    - `A_wrong_pin_fails_the_link_with_a_pin_mismatch`: `ConnectAsync` with another certificate's pin throws `ChannelPinMismatchException`.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~ChannelListenerTests"`
  Expected: FAIL with a build error, because `ChannelListener` and `ChannelLink` don't exist yet.

- [ ] **Step 3: Implement `ChannelListener` and `ChannelSession`**
  - **The socket:** one UDP socket bound to the options' address and port.
    - On Windows, turn off ICMP connection resets with `IOControl(unchecked((int)0x9800000C), new byte[4], null)`.
    - Also catch `SocketError.ConnectionReset` in the receive loop and carry on.
  - **The receive loop:** one thread stamps `ServerClock.NowUs` on each datagram.
    - **Known endpoint:** the datagram goes to that session's `PeerDatagramTransport` queue and counts toward its datagrams in the current second. Over the limit, the session is closed with `Flooded`.
    - **Unknown endpoint, over either session limit:** the datagram is dropped.
    - **Unknown endpoint, within the limits:** `verifier.VerifyRequest(clientId: the endpoint's address and port bytes, data, 0, length, sender)` is called. The sender only sends to that endpoint.
      - A non-null `DtlsRequest` creates a session. Its thread runs `ChannelDtlsServer.Accept(credentials, peerTransport, request)`, raises `OnEstablished`, then loops on `DtlsTransport.Receive(buffer, 0, length, 100)`.
      - Each record goes to `OnDatagram`, stamped with the arrival of the last datagram the peer transport handed to DTLS.
  - **Sessions:**
    - A handshake failure or a receive exception closes the session with `Failed`.
    - A closed session leaves the map at once.
    - `Dispose` closes every session with `Stopped` and joins the threads.
  - **Sending:** under a per-session lock, unless Task 1 ruled otherwise.
- [ ] **Step 4: Implement `UdpDatagramTransport` and `ChannelLink`**
  - **`UdpDatagramTransport`:** a connected UDP socket.
    - `Receive` uses `Socket.Poll`, and returns −1 on timeout or on `ConnectionReset`.
    - It sets `LastArrivalUs` from the `ISessionClock` on each datagram.
  - **`ChannelLink.ConnectAsync`:**
    - It resolves the host and runs `ChannelDtlsClient.Connect` on a dedicated thread.
    - Cancelling closes the socket, which aborts the handshake.
  - **`Start`:** begins a receive thread with the 100 ms wait.
- [ ] **Step 5: Run the tests to see them pass**

  Run: the Step 2 command.
  Expected: PASS, 7 tests.

- [ ] **Step 6: Commit**

```bash
git add shared/ClientCore.Channel
git commit -m "feat: add the game's dtls link to the ranked channel"
git add server/PrecisionArena.Server/Channel tests/Ranked.TestSupport/RecordingChannelSink.cs tests/Ranked.IntegrationTests/ChannelListenerTests.cs
git commit -m "feat: add the ranked channel udp listener with dtls cookies"
```

---

### Task 3: Handshakes under loss (spike stop point)

**Files:**
- Create: `tests/Ranked.NetworkGate/HandshakeRun.cs`
- Modify: `tests/Ranked.NetworkGate/Program.cs`, `tests/Ranked.TestSupport/GateScoring.cs`, `tests/Ranked.IntegrationTests/GateScoringTests.cs`, `tools/network_gate.sh`, `tools/network_gate.ps1`

**Interfaces:**
- Consumes: Task 2's `ChannelListener` and `ChannelLink`.
- Produces:
  - `public sealed record HandshakeReport(string Profile, int Attempts, int Completed, int P50Ms, int P95Ms, int MaxMs, IReadOnlyList<string> Failures)`, in `GateScoring.cs`, with `bool Passed => Completed == Attempts && MaxMs <= ChannelLimits.HandshakeTimeoutMs`.
  - `public static HandshakeReport GateScoring.ScoreHandshakes(string profile, IReadOnlyList<int?> durationsMs, IReadOnlyList<string> failures)`. A null duration is a failed handshake. Percentiles are nearest-rank over the completed ones.
  - `NetworkGate --profile A|B|C --handshakes <n> [--parallel 4] [--out <file>]`.

- [ ] **Step 1: Write the failing tests in `GateScoringTests`**
  - `Handshakes_pass_only_when_every_one_finished_within_five_seconds`:
    - `[100, 200, 4999]` passes.
    - `[100, null]` fails, with Completed 1.
    - `[100, 5001]` fails.
  - `Handshake_percentiles_use_nearest_rank`: durations 1..20 give P50 10, P95 19 and Max 20.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~GateScoringTests"`
  Expected: FAIL with a build error, because `ScoreHandshakes` doesn't exist yet.

- [ ] **Step 3: Implement `ScoreHandshakes`, `HandshakeRun` and the `--handshakes` option**
  - **`HandshakeRun.RunAsync(string profile, int attempts, int parallel)`:**
    - It starts a `ChannelListener` on 127.0.0.1 port 0 with `TestCertificates` and a sink that does nothing.
    - It runs the attempts, `parallel` at once. Each is a `ChannelLink.ConnectAsync` with a 6 s cancellation, timed with a `Stopwatch` and disposed once it connects.
  - **Output:** `Program` writes the report as JSON to `--out`, and prints one line: `handshakes <profile>: PASS|FAIL completed n/m p50 p95 max`.
  - **Exit code:** 0 only when `Passed`.
- [ ] **Step 4: Run the tests to see them pass**

  Run: the Step 2 command.
  Expected: PASS.

- [ ] **Step 5: Add the mode to the scripts**
  - **`network_gate.sh`:** takes an optional fourth argument, the mode `rounds` (the default), `wss` or `handshakes`.
    - `handshakes` runs `--profile "$profile" --handshakes 200 --parallel 4 --out "$reports/handshakes-$profile.json"`.
    - `wss` passes `--transport wss` and writes `"$reports/wss-$profile.json"`. Task 10 adds `--transport`; until then the `wss` mode isn't used.
  - **`network_gate.ps1`:** prints three commands: `handshakes` for `all`, `rounds` for `all`, and `wss` for `all`.
- [ ] **Step 6: Commit**

```bash
git add tests/Ranked.NetworkGate tests/Ranked.TestSupport/GateScoring.cs tests/Ranked.IntegrationTests/GateScoringTests.cs tools/network_gate.sh tools/network_gate.ps1
git commit -m "test: measure ranked channel handshakes under the network emulator"
```

- [ ] **Step 7: Run the handshakes in WSL**
  - The owner approved gate runs in WSL as root. This run uses the same script and touches only WSL's loopback, for the length of the run.
  - Run `pwsh tools/network_gate.ps1`, then the printed `handshakes` command.
  - Expected: all three profiles PASS, each with 200/200 completed and `MaxMs` ≤ 5000. The reports land in `artifacts/gate/reports/handshakes-{A,B,C}.json`.
- [ ] **Step 8: Stop if any profile failed**
  - Stop and report every number to the owner: attempts, completed, p50, p95, max and the failures.
  - Name the options left: approach B, or a revised budget on WSS.
  - Build nothing further.
  - If every profile passed, ledger the numbers and continue.

---

### Task 4: The delivery layer

**Files:**
- Create: `shared/Protocol/Ranked/Channel/ChannelFrame.cs`, `ChannelDelivery.cs`
- Create: `tests/Protocol.Tests/ChannelFrameTests.cs`, `ChannelDeliveryTests.cs`, `LossyLink.cs`

**Interfaces:**
- Consumes: Task 1's `ChannelLimits`.
- Produces:
  - **Framing:**
    - `public sealed record ChannelMessage(uint Sequence, byte[] Payload)`.
    - `public readonly record struct ChannelFrameDecodeResult(uint Acknowledged, IReadOnlyList<ChannelMessage> Messages, string? Error)`, with `bool Ok`.
    - `public static class ChannelFrame`, with `static byte[] Encode(uint acknowledged, IReadOnlyList<ChannelMessage> messages)` and `static ChannelFrameDecodeResult Decode(ReadOnlySpan<byte> datagram)`.
  - **Delivery:**
    - `public sealed record ChannelDelivered(byte[] Payload, long ArrivalUs)`.
    - `public readonly record struct ChannelReceipt(IReadOnlyList<ChannelDelivered> Delivered, bool AcknowledgementAdvanced, string? Error)`, with `bool Ok`.
    - `public sealed class ChannelDelivery`:
      - `bool TryEnqueue(byte[] payload, out uint sequence)`;
      - `ChannelReceipt Receive(ReadOnlySpan<byte> datagram, long arrivalUs)`;
      - `byte[]? Poll(long nowUs)`;
      - `long NextPollUs { get; }`;
      - `uint Sent`, `uint AcknowledgedByPeer`, `uint Received`, `int Unacknowledged` and `bool Overflowed`.
    - It isn't thread-safe: its owner locks.

**The framing (plan-time call: the spec leaves it to the builder):**
- **Header:**
  - byte 0 is `FrameVersion`;
  - bytes 1–4 are `Acknowledged`, big-endian: how many of the peer's messages the sender has received in order;
  - byte 5 is the message count, 0–255.
- **Each message:** a big-endian u32 sequence, a big-endian u16 length of 1–1100, then the payload.
- **Decode refuses** each of these with an error, never an exception:
  - more than 1,200 bytes;
  - another version;
  - a truncated header or message;
  - trailing bytes;
  - a length out of range;
  - sequences that don't increase within one datagram.
- **Encode throws `ArgumentException`** for a result over 1,200 bytes, or a payload outside 1–1,100 bytes.

**The delivery rules:**
- **Poll returns a datagram when any of these is true:**
  - (a) it would carry a message that no earlier datagram carried;
  - (b) an acknowledgement is owed;
  - (c) messages are unacknowledged and at least `ResendIntervalUs` has passed since the last datagram.
- **What the datagram carries:** `Received`, then the unacknowledged messages, oldest first, as many as fit in 1,200 bytes.
- **When an acknowledgement is owed:** when `Receive` delivered or held a new message, or saw a duplicate. Sending any datagram clears it.
- **`NextPollUs`** is `long.MinValue` when (a) or (b) holds, the last send time plus `ResendIntervalUs` when only (c) can hold, and `long.MaxValue` when nothing is unacknowledged.
- **What `Receive` does, in this order:**
  - It decodes the datagram.
  - It applies the acknowledgement. Acknowledging more than `Sent` is the error "acknowledges unsent messages", and an acknowledgement that goes backwards is ignored.
  - For each message:
    - below `Received`, it's a duplicate;
    - at or beyond `Received + MaxHeldOutOfOrder`, it's the error "sequence too far ahead";
    - otherwise it's held with its first arrival time.
  - Then it delivers the consecutive run from `Received`.
- **`TryEnqueue`:**
  - It throws `ArgumentException` for a payload outside 1–1,100 bytes.
  - With 64 already unacknowledged, it sets `Overflowed` and returns false.

- [ ] **Step 1: Write the failing tests**
  - **`LossyLink` (test helper):**
    - two `ChannelDelivery` ends, a virtual clock stepped 1 ms at a time, and a one-way delay;
    - `Func<int, bool> drop` over datagram indices, per direction;
    - each step polls both ends;
    - delivered messages are collected with their arrival times.
  - **`ChannelFrameTests`:**
    - `A_frame_round_trips`: acknowledged 7, with messages 3 and 4.
    - `Malformed_frames_are_refused`, a Theory over each refusal above, with `Assert.False(result.Ok)`.
    - `Encoding_more_than_1200_bytes_throws`.
  - **`ChannelDeliveryTests`:**
    - `Messages_arrive_once_and_in_order_over_a_clean_link`: 100 messages.
    - `A_lost_datagram_is_recovered_one_resend_interval_later`: with a 50 ms delay and the first datagram dropped, message 0 arrives at 50 ms + 16.667 ms, give or take 1 ms.
    - `A_repeated_message_is_delivered_once_with_its_first_arrival_time`: the same datagram received at 10,000 and 30,000 µs is delivered once, with `ArrivalUs` 10,000.
    - `A_message_held_out_of_order_keeps_its_first_arrival_time`:
      - A hand-built frame with message 1 is received at 5,000, then one with message 0 at 9,000.
      - Both are delivered at the second `Receive`, in order, with arrival times 9,000 and 5,000.
    - `The_sender_repeats_every_resend_interval_until_acknowledged`:
      - Polls at 0, 10,000 and 16,667 µs return a datagram, null, and a datagram.
      - `NextPollUs` after the first poll is 16,667.
    - `Acknowledged_messages_are_no_longer_repeated`.
    - `An_acknowledgement_is_sent_on_the_next_poll_after_new_messages_arrive`: the datagram has Acknowledged 1 and no messages.
    - `A_duplicate_makes_the_receiver_acknowledge_again`.
    - `The_sixty_fifth_unacknowledged_message_overflows`.
    - `A_message_sixty_four_ahead_is_an_error`.
    - `An_acknowledgement_of_unsent_messages_is_an_error`.
    - `Large_messages_go_one_per_datagram_without_a_busy_loop`:
      - Three 1,100-byte messages: the first poll carries sequence 0 only, and an immediate second poll returns null.
      - After 0 is acknowledged, the next poll carries 1.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj --filter "FullyQualifiedName~Channel"`
  Expected: FAIL with a build error.

- [ ] **Step 3: Implement `ChannelFrame` and `ChannelDelivery` to the rules above**
- [ ] **Step 4: Run the tests to see them pass**

  Run: the Step 2 command.
  Expected: PASS, and the Protocol project keeps its 80% line coverage in `pwsh tools/test.ps1`.

- [ ] **Step 5: Commit**

```bash
git add shared/Protocol/Ranked/Channel tests/Protocol.Tests
git commit -m "feat: add repeat-until-acknowledged delivery for the ranked channel"
```

---

### Task 5: Channel messages and protocol version 2

**Files:**
- Modify: `shared/Protocol/Ranked/RankedProtocol.cs`, `RankedClientMessages.cs`, `RankedServerMessages.cs`, `RankedPayloadLimits.cs`
- Modify: `tests/Protocol.Tests/RankedCodecTests.cs`, `RankedPayloadLimitsTests.cs`, `RankedSamples.cs`, `tests/ClientCore.Tests/RankedSessionTests.cs`

**Interfaces:**
- Produces:
  - `RankedProtocol.Version = 2` and `RankedProtocol.ChannelTokenHexLength = 64`.
  - Server messages:
    - `ChannelOfferMessage { required int Port; required string Token }`, discriminator `channelOffer`;
    - `BoundMessage`, discriminator `bound`, with no fields.
  - Client message: `BindMessage { required string Token }`, discriminator `bind`.

- [ ] **Step 1: Write the failing tests**
  - `Channel_messages_round_trip`: one case each for `channelOffer`, `bound` and `bind`.
  - `Channel_offer_ports_outside_1_to_65535_are_refused`: 0 and 65536.
  - `Tokens_must_be_64_lowercase_hex`: 63 or 65 characters, uppercase, or a non-hex character are all refused, for both `channelOffer` and `bind`.
  - `Every_server_round_message_fits_in_one_channel_message`:
    - Each of `roundStarting`, `targetSpawned`, `targetChanged`, `shotDecided`, `roundEnded`, `ping`, `bound` and a non-closing `error`, at maximal field values, encodes to at most `ChannelLimits.MaxMessageBytes`.
    - Maximal values are the largest the validators allow, with the error message at `PayloadLimits.MaxMessageLength`.
  - `Every_client_round_message_fits_in_one_channel_message`: the same check for `startRound`, `shot`, `stopRound`, `pong` and `bind`.
  - `A_channel_offer_reaching_the_session_is_ignored` (ClientCore, `RankedSessionTests`): a `channelOffer` before `roundStarting` changes neither the phase nor any stats.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj --filter "FullyQualifiedName~Ranked"`
  Expected: FAIL with a build error.

- [ ] **Step 3: Add the messages, their `JsonDerivedType` entries and validators, and set Version to 2**
- [ ] **Step 4: Run the Protocol, ClientCore and integration tests**

  Run: `dotnet test tests/Protocol.Tests/PrecisionArena.Protocol.Tests.csproj`, `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj`, then `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
  Expected: PASS. Hello now carries 2 everywhere, through `RankedProtocol.Version`.

- [ ] **Step 5: Commit**

```bash
git add shared/Protocol tests/Protocol.Tests tests/ClientCore.Tests/RankedSessionTests.cs
git commit -m "feat: add the ranked channel offer, bind and bound messages"
```

---

### Task 6: The record names its transport

**Files:**
- Create: `server/PrecisionArena.Ranked/Replay/RankedTransports.cs`
- Modify: `server/PrecisionArena.Ranked/Round/RankedRoundSetup.cs`, `RankedRound.cs`, `Replay/RankedEnvelope.cs`, `Replay/RankedAudit.cs`, `server/PrecisionArena.Server/Connections/PlayerConnection.cs`
- Modify: `tests/Ranked.Tests` (scenario setups, `RankedAuditTests.cs`), `tests/fixtures/ranked_rounds/*.json` (rewritten), `tests/Ranked.IntegrationTests/RoundWiringTests.cs`

**Interfaces:**
- Produces:
  - `public static class RankedTransports`, with `Channel = "channel"`, `Wss = "wss"` and `static bool IsKnown(string? transport)`.
  - `RankedRoundSetup(..., IReadOnlyList<PingSample> RecentPings, string Transport)`, a new last parameter.
  - `RankedEnvelope(..., ClientClaims Claims, string Transport, IReadOnlyList<PingSample> Pings, ...)`.
  - `CurrentFormatVersion = 2`.

- [ ] **Step 1: Write the failing tests**
  - `A_round_records_the_transport_it_ran_on` (Ranked.Tests): a setup with `Channel` gives an envelope with `Transport == "channel"`.
  - `A_round_setup_with_an_unknown_transport_is_refused`: `ArgumentException`.
  - Add `"transport"` to the audit tamper Theory: `e with { Transport = "carrier" }` must fail the audit, under the item name `transport`.
  - `RoundWiringTests`: the existing envelope assertion also checks `envelope.Transport == RankedTransports.Wss`.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`
  Expected: FAIL with a build error.

- [ ] **Step 3: Implement**
  - The round copies `setup.Transport` into the envelope.
  - The audit checks `IsKnown`.
  - `PlayerConnection` passes `RankedTransports.Wss` for now; Task 8 makes it follow the path.
- [ ] **Step 4: Rewrite the ranked golden fixtures**

  Run: `$env:PA_WRITE_FIXTURES='1'; dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj --filter "FullyQualifiedName~RankedFixtureWriter"; Remove-Item Env:PA_WRITE_FIXTURES`
  Expected: both fixtures now have `"formatVersion": 2` and `"transport": "wss"`. Check the diff: nothing else changes except the claims' `protocolVersion` 2.

- [ ] **Step 5: Run the Ranked and integration tests**

  Run: `dotnet test tests/Ranked.Tests/PrecisionArena.Ranked.Tests.csproj`, then `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
  Expected: PASS, including the golden fixtures auditing.

- [ ] **Step 6: Commit**

```bash
git add server/PrecisionArena.Ranked server/PrecisionArena.Server/Connections/PlayerConnection.cs tests/Ranked.Tests tests/Ranked.IntegrationTests/RoundWiringTests.cs tests/fixtures/ranked_rounds
git commit -m "feat: record which transport a ranked round ran on"
```

---

### Task 7: Binding on the server

**Files:**
- Create: `server/PrecisionArena.Server/Channel/ChannelTokens.cs`, `ChannelBinder.cs`, `BoundChannel.cs`
- Create: `tests/Server.Tests/ChannelTokensTests.cs`, `tests/Ranked.TestSupport/RawChannelClient.cs`, `tests/Ranked.IntegrationTests/ChannelBindingTests.cs`
- Modify: `server/PrecisionArena.Server/RankedServerOptions.cs`, `RankedServerHost.cs`, `Program.cs`, `Connections/PlayerConnection.cs`
- Modify: `tests/Ranked.TestSupport/TestServer.cs`, `RawRankedClient.cs`, `tests/Server.Tests/ArchitectureTests.cs`

**Interfaces:**
- Consumes:
  - Task 2's `ChannelListener`, `ChannelSession` and `IChannelSessionSink`;
  - Task 4's `ChannelDelivery`;
  - Task 5's messages.
- Produces:
  - **`ChannelTokens<TOwner> where TOwner : class`** (public sealed, thread-safe):
    - `string Issue(TOwner owner, long nowUs)`;
    - `bool TryRedeem(string token, long nowUs, [NotNullWhen(true)] out TOwner? owner)`;
    - `void Revoke(TOwner owner)`.
  - **`BoundChannel`** (internal): `ChannelSession Session`, `bool TryEnqueue(byte[] payload, out uint sequence)`, `void Flush(long nowUs)`, `uint AcknowledgedByPeer` and `bool Overflowed`. It locks around its `ChannelDelivery`.
  - **`ChannelBinder : IChannelSessionSink, ITickable`** (internal), registered with the `RoundScheduler`.
  - **On `PlayerConnection`** (internal, each taking `_gate`):
    - `bool AttachChannel(BoundChannel channel)`;
    - `void OnChannelReceipt(BoundChannel channel, ChannelReceipt receipt)`;
    - `void OnChannelClosed(BoundChannel channel, string reason)`.
  - **`TestServer`:** `int ChannelPort { get; }`, the bound UDP port, or 0 when the channel is disabled.
  - **`RawRankedClient`:** `Task<ChannelOfferMessage> OfferAsync(TimeSpan timeout)`. The receive loop diverts `channelOffer` here, so no existing test sees it.
  - **`RawChannelClient`** (public sealed, `IAsyncDisposable`):
    - `static Task<RawChannelClient> ConnectAsync(string host, int port, string pin)`;
    - `Task SendAsync(RankedClientMessage message)`;
    - `Task SendTwiceAsync(RankedClientMessage message)`: the same frame, sent as two DTLS records;
    - `Task SendRawAsync(byte[] plaintext)`: bytes sent through the link as they are, bypassing the delivery layer;
    - `Task<T> ReceiveAsync<T>(TimeSpan timeout)`, strict like `RawRankedClient`;
    - `bool Acknowledge { get; set; }`, default true; false never acknowledges;
    - `bool AutoPong { get; set; }`, default true;
    - `bool Silent { get; set; }`: sends nothing at all.
    - It polls its `ChannelDelivery` on its own thread every 1 ms.

- [ ] **Step 1: Write the failing token tests (`ChannelTokensTests`)**
  - `A_token_redeems_once_for_its_owner`.
  - `A_token_expires_ten_seconds_after_issue`: redeeming at `nowUs + 10_000_001` fails, at `+ 9_999_999` succeeds.
  - `A_revoked_owner_s_token_never_redeems`.
  - `Tokens_are_64_lowercase_hex_and_distinct`: 1,000 issued, all distinct.
  - Architecture: `Server_references_neither_ClientCore_nor_test_assemblies` also refuses `PrecisionArena.ClientCore.Channel`.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Server.Tests/PrecisionArena.Server.Tests.csproj --filter "FullyQualifiedName~ChannelTokensTests"`
  Expected: FAIL with a build error.

- [ ] **Step 3: Implement `ChannelTokens`, using `RandomNumberGenerator` and `Convert.ToHexStringLower`**
- [ ] **Step 4: Run them to see them pass**

  Run: the Step 2 command.
  Expected: PASS.

- [ ] **Step 5: Write the failing binding tests (`ChannelBindingTests`)**
  - **Setup:** each signs in with `RawRankedClient`, reads `OfferAsync`, then opens a `RawChannelClient` to `127.0.0.1:offer.Port` with the server's pin and sends `bind`.
  - The tests:
    - `The_offer_follows_welcome_and_names_the_channel_port`: `offer.Port == server.ChannelPort`, and the token is 64 lowercase hex.
    - `A_bind_with_the_offered_token_is_answered_with_bound_on_the_channel`.
    - `Pings_move_to_the_channel_once_the_game_acknowledges_bound`: within 1 s of `bound`, a `ping` arrives on the channel, and no `ping` arrives on WSS for the next 1 s.
    - `A_game_that_never_acknowledges_bound_stays_on_wss`:
      - With `Acknowledge = false` and `ChannelSwitchWindowMs = 1000`, pings keep arriving on WSS for 2 s.
      - The session is then closed, and the WSS connection stays open.
    - `A_wrong_or_reused_token_is_refused_and_wss_carries_on`:
      - a token of 64 zeros;
      - then the right token used by a second channel client after the first bound.
      - Both channel clients see their session closed, and pings continue on the original path.
    - `Anything_but_bind_first_closes_the_session`.
    - `A_session_that_never_binds_is_closed_after_the_switch_window`: with `ChannelSwitchWindowMs = 1000`, a channel client that sends nothing after the handshake has its session closed within 2 s.
    - `A_bind_during_a_round_is_refused`: a round started over WSS keeps going on WSS, and the channel session closes.
    - `Closing_the_wss_connection_closes_the_channel`: within 1 s.
    - `Losing_a_switched_channel_loses_the_connection`: the channel client is disposed after the switch, and the WSS connection closes within `PongTimeoutMs` + 1 s.
    - `Bind_over_wss_is_a_protocol_violation`.
    - `With_the_channel_disabled_there_is_no_offer`: with `ChannelEnabled = false`, `OfferAsync(1 s)` times out and `ChannelPort` is 0.
- [ ] **Step 6: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~ChannelBindingTests"`
  Expected: FAIL with a build error.

- [ ] **Step 7: Implement the options, host, binder and connection side**
  - **Options:** add the six settings from Global Constraints.
  - **Keep-alive:** `UseWebSockets` takes the keep-alive values.
  - **`Program.cs`:** loads the PFX with `X509KeyStorageFlags.Exportable`.
  - **`RankedServerHost.Build`, when `ChannelEnabled`:**
    - it creates the `ChannelTokens<PlayerConnection>`, the binder and a `ChannelListener` (address `ListenAddress`, port `ChannelPort ?? Port`);
    - it starts the listener before returning;
    - it registers all three as singletons;
    - it disposes the listener on `ApplicationStopping`.
  - **`AcceptLocked`:** after `welcome`, posts `channelOffer`, with port `ChannelAdvertisedPort ?? listener.Port`, on WSS. It remembers the offer time.
  - **The binder:**
    - It creates a `BoundChannel` on `OnEstablished`.
    - On `OnDatagram` it runs the delivery's `Receive`:
      - An error closes an unowned session.
      - For an owned one, it calls `OnChannelReceipt`. Once the connection has switched, an error there is `protocolViolation`; before the switch, the connection detaches and closes the channel and stays on WSS.
    - For an unowned session, the first delivered message must decode as `BindMessage` with a redeemable token, and `AttachChannel` must return true. Otherwise the session closes.
    - It closes unowned sessions older than `ChannelSwitchWindowMs` on its tick.
  - **`AttachChannel`:**
    - It refuses unless the state is Ready, no round is running and no channel is attached.
    - It enqueues `bound` and remembers its sequence.
  - **`OnChannelReceipt`:**
    - It first switches if `AcknowledgedByPeer > boundSequence`.
    - Then it handles each delivered message through `OnReadyMessageLocked`, passing the path. Task 8 adds the round rules; this task handles `pong` on either path.
  - **Tick:**
    - `OnTick` flushes the channel and posts pings on the path in use.
    - An attached channel that hasn't switched within the window of the offer is closed, and the connection stays on WSS.
  - **Closing:**
    - `BeginCloseLocked` closes the channel and revokes the token.
    - `OnChannelClosed` of a switched channel calls `LoseLocked("channel lost: " + reason)`, or `FailLocked(protocolViolation, "channel flooded")` for `Flooded`. An unswitched one is just detached.
- [ ] **Step 8: Run the binding and existing integration tests**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
  Expected: PASS, with the earlier WSS tests unchanged.

- [ ] **Step 9: Commit**

```bash
git add server/PrecisionArena.Server/Channel/ChannelTokens.cs tests/Server.Tests
git commit -m "feat: add single-use tokens for binding a ranked channel"
git add server/PrecisionArena.Server tests/Ranked.TestSupport tests/Ranked.IntegrationTests/ChannelBindingTests.cs
git commit -m "feat: bind a ranked channel to its signed-in connection"
```

---

### Task 8: Rounds on the channel

**Files:**
- Modify: `server/PrecisionArena.Server/Connections/PlayerConnection.cs`
- Create: `tests/Ranked.IntegrationTests/ChannelRoundTests.cs`

**Interfaces:**
- Consumes: Task 7's `BoundChannel`, binder and `RawChannelClient`, and Task 6's `RankedTransports`.
- Produces: no new types. `PostLocked` now routes, and inbound round messages check their path.

- [ ] **Step 1: Write the failing tests (`ChannelRoundTests`)**
  - **Setup:** each binds as in Task 7 and waits until pings arrive on the channel.
  - The tests:
    - `A_round_started_on_the_channel_runs_there_and_records_channel`:
      - `startRound` goes on the channel.
      - `roundStarting`, `targetSpawned` and a `shotDecided` for one shot all arrive on the channel, and nothing but keep-alive reaches WSS.
      - After `stopRound`, the stored envelope has `Transport == "channel"` and audits.
    - `A_round_message_over_wss_after_the_switch_is_a_protocol_violation`: `startRound` on WSS gives `error protocolViolation` on WSS, then close.
    - `A_message_sent_twice_is_handled_once`: a `shot` sent with `SendTwiceAsync` gives exactly one `shotDecided` within 1 s, and the stored round has one shot record.
    - `Channel_silence_aborts_the_round_as_connection_lost`: `Silent = true` mid-round, and the stored round ends aborted with `connectionLost` within `PongTimeoutMs` + 1 s.
    - `A_busy_answer_goes_back_on_the_channel`: a second `startRound` on the channel gets `error busy` on the channel.
    - `A_flooding_switched_peer_is_closed_with_a_protocol_violation`: 400 datagrams in under a second; the WSS connection gets `error protocolViolation`.
    - `A_malformed_frame_after_the_switch_is_a_protocol_violation`: raw bytes `[9, 0, 0, 0, 0, 0]` sent through the link.
    - `A_channel_overflow_loses_the_connection`: `Acknowledge = false` and `AutoPong = false` during a round; past 64 unacknowledged server messages, the connection is lost and the round aborted `connectionLost`.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~ChannelRoundTests"`
  Expected: FAIL. Round messages still go over WSS, and the stored transport is `wss`.

- [ ] **Step 3: Implement the routing**
  - **Out:** `PostLocked` sends `roundStarting`, `targetSpawned`, `targetChanged`, `shotDecided`, `roundEnded`, `ping`, `bound` and non-closing `error` over the channel once switched, and everything else over WSS.
    - A failed channel enqueue sets an overflow that `CloseIfOverflowedLocked` turns into `LoseLocked("the channel overflowed")`.
  - **In:** `OnReadyMessageLocked(message, arrivalUs, via)` refuses:
    - `startRound`, `shot` or `stopRound` from the path not in use;
    - `hello` from the channel;
    - `bind` from WSS, or a second `bind`.
  - **Records:** `OnStartRoundLocked` passes `Channel` or `Wss` to the setup, by the path in use.
- [ ] **Step 4: Run all integration tests**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj`
  Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add server/PrecisionArena.Server/Connections/PlayerConnection.cs tests/Ranked.IntegrationTests/ChannelRoundTests.cs
git commit -m "feat: run ranked rounds and pings over the bound channel"
```

---

### Task 9: The game's channel transport

**Files:**
- Create: `shared/ClientCore.Channel/ChannelRankedTransport.cs`, `tests/Ranked.IntegrationTests/ChannelTransportTests.cs`
- Modify: `tests/ClientCore.Tests/ArchitectureTests.cs`

**Interfaces:**
- Consumes:
  - Task 2's `ChannelLink` and `ChannelPinMismatchException`;
  - Task 4's `ChannelDelivery`;
  - Task 5's messages;
  - plan 1's `WebSocketRankedTransport`, `IRankedTransport` and `RankedServerEndpoint`.
- Produces:
  - `public enum ChannelState { None, Attempting, Bound, GaveUp }`.
  - `public sealed record ChannelTransportOptions(int GiveUpMs = ChannelLimits.GiveUpMs)`.
  - `public sealed class ChannelRankedTransport : IRankedTransport`:
    - constructor `(ISessionClock clock, ChannelTransportOptions? options = null)`;
    - `ChannelState ChannelState { get; }`.

**Behaviour:**
- **Connecting:** `ConnectAsync` connects WSS only.
- **On `channelOffer` from WSS:** it isn't raised. The state becomes `Attempting`, and the transport:
  - connects a `ChannelLink` to the endpoint's host on `offer.Port` with the endpoint's pin;
  - enqueues `bind`;
  - starts a give-up timer of `GiveUpMs` from the offer's receipt.
- **`bound`:** it isn't raised either.
  - The first `bound` while `Attempting` makes the state `Bound`. The transport then sends the held round messages over the channel, in order.
  - Any other channel message is decoded with `RankedCodec.DecodeServer` and raised with its delivered `ArrivalUs`.
- **Routing in `SendAsync`:**
  - **`startRound`, `shot`, `stopRound`:** held while `Attempting`; on the channel when `Bound`; otherwise on WSS.
  - **`pong`:** on the channel when `Bound`, otherwise on WSS at once, so pongs are never held.
  - **Everything else:** on WSS.
- **Giving up:** at the timer, or on a link failure other than a pin mismatch.
  - The state becomes `GaveUp`, and the link is disposed, so a late `bound` can never be acknowledged.
  - The held messages go over WSS, in order.
- **Failures:**
  - **A pin mismatch:** raises `Closed("channel: the server's certificate does not match its pin")` and disposes WSS.
  - **A malformed frame or message, an overflow, or a link closing after `Bound`:** raises `Closed("channel lost: " + reason)`.
  - **WSS closing:** raises `Closed` with its reason and disposes the link.
  - `Closed` is raised once.
- **Sending without a busy loop:**
  - A dedicated pump thread owns the delivery's `Poll`.
  - It waits on an `AutoResetEvent` that `SendAsync` and each received datagram signal, with a timeout from `NextPollUs`, capped at 100 ms.
  - It never waits a fixed sleep.

- [ ] **Step 1: Write the failing tests (`ChannelTransportTests`)**
  - **Setup:** each uses `RankedConnection` over a `ChannelRankedTransport` against a `TestServer`.
  - The tests:
    - `Signing_in_binds_the_channel_and_a_round_runs_on_it`:
      - `ChannelState` is `Bound` within 2 s.
      - A `RankedBot`-style round of 3 shots, or `startRound` then `stopRound`, stores an envelope with `Transport == "channel"`.
    - `With_the_channel_disabled_rounds_run_over_wss`: `ChannelState` stays `None`, and the stored transport is `wss`.
    - `With_udp_blocked_the_round_starts_over_wss_after_the_give_up_time_and_pongs_keep_flowing`:
      - The server runs with `ChannelAdvertisedPort` set to a bound UDP socket that reads and drops everything.
      - `startRound` is posted right after sign-in.
      - `roundStarting` arrives between 5.0 and 7.0 s later, and the connection is never closed.
      - `ChannelState` is `GaveUp`, and the stored transport is `wss`.
    - `A_wrong_pin_on_the_channel_closes_the_whole_connection`:
      - `ChannelAdvertisedPort` points at a second `ChannelListener`, started in the test with another `TestCertificates.CreateServer()` certificate.
      - The connection's state becomes `Closed`, and its `CloseReason` contains "pin".
    - `After_giving_up_the_channel_never_carries_rounds`: with `GiveUpMs = 1`, the state is `GaveUp`, and a round stores `wss`.
    - `Loopback_rtt_over_the_channel_stays_under_five_milliseconds`: after `Bound` and 2 s of pings, `connection.LastRttMs` ≤ 5.
  - **Architecture tests in ClientCore.Tests:**
    - `ClientCore_references_no_package_assembly`: no referenced assembly name starts with "BouncyCastle".
    - `The_game_does_not_reference_the_channel_project_yet`: `client/PrecisionArena.Client.csproj` doesn't contain "ClientCore.Channel".
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~ChannelTransportTests"`
  Expected: FAIL with a build error.

- [ ] **Step 3: Implement `ChannelRankedTransport` to the behaviour above**
- [ ] **Step 4: Run the tests to see them pass**

  Run: the Step 2 command, then `dotnet test tests/ClientCore.Tests/PrecisionArena.ClientCore.Tests.csproj --filter "FullyQualifiedName~ArchitectureTests"`
  Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add shared/ClientCore.Channel tests/Ranked.IntegrationTests/ChannelTransportTests.cs tests/ClientCore.Tests/ArchitectureTests.cs
git commit -m "feat: add the game's ranked transport over wss and the channel"
```

---

### Task 10: The bot and the gate use the channel

**Files:**
- Modify: `tests/Ranked.TestSupport/RankedBot.cs`, `GateScoring.cs`, `tests/Ranked.NetworkGate/Program.cs`, `tests/Ranked.IntegrationTests/GateScoringTests.cs`, `FullRoundTests.cs`, `tools/network_gate.sh`

**Interfaces:**
- Consumes: Task 9's `ChannelRankedTransport` and `ChannelState`, and Task 6's `RankedTransports`.
- Produces:
  - `BotOptions(..., bool UseChannel = true)` and `BotRoundReport(..., string Transport)`. The transport is `"channel"` when the round ran while `Bound`, otherwise `"wss"`.
  - `GateScoring.Score(GateProfile profile, string expectedTransport, IReadOnlyList<BotRoundReport> rounds, IReadOnlyList<RankedRoundRecord> records, IReadOnlyList<string>? failures = null)`.
  - `GateReport` gains `string Transport` and `int OtherTransportRounds`, the records whose `Envelope.Transport` isn't the expected one. `Passed` also requires `OtherTransportRounds == 0`.
  - `NetworkGate --transport channel|wss`, defaulting to channel.

- [ ] **Step 1: Write the failing tests**
  - `A_round_on_another_transport_than_asked_fails_the_gate`: two stored records, one on `wss`, scored with `expectedTransport: Channel`, give `OtherTransportRounds` 1 and `Passed` false.
  - The existing `GateScoringTests` pass `RankedTransports.Wss`, the fixtures' transport, and keep their assertions.
  - `FullRoundTests`: the two bots' rounds report `Transport == "channel"` and are stored as `channel`.
- [ ] **Step 2: Run them to see them fail**

  Run: `dotnet test tests/Ranked.IntegrationTests/PrecisionArena.Ranked.IntegrationTests.csproj --filter "FullyQualifiedName~GateScoringTests|FullyQualifiedName~FullRoundTests"`
  Expected: FAIL with a build error.

- [ ] **Step 3: Implement**
  - **The bot:** builds a `ChannelRankedTransport` when `UseChannel` is set, otherwise a `WebSocketRankedTransport`. When using the channel, it waits up to `GiveUpMs` + 1 s, until the channel is `Bound` or `GaveUp`, before `Start`.
  - **`Program`:** parses `--transport`, passes `UseChannel`, and prints the transport and `OtherTransportRounds` in its summary line.
  - **`network_gate.sh`:** passes `--transport wss` in `wss` mode.
- [ ] **Step 4: Run the whole suite**

  Run: `pwsh tools/test.ps1`
  Expected: PASS, with coverage gates met.

- [ ] **Step 5: Commit**

```bash
git add tests/Ranked.TestSupport tests/Ranked.NetworkGate tests/Ranked.IntegrationTests tools/network_gate.sh
git commit -m "test: run the ranked bot and network gate over the round channel"
```

---

### Task 11: Run the gate (stop point) and record the decision

This replaces plan 1's Task 14.

**Files:**
- Create: `docs/ranked-network-gate.md`, `docs/decisions/0003-ranked-server-dotnet-round-channel.md`
- Modify: `GLOSSARY.md`, `docs/toolchain-manifest.md`, `docs/superpowers/specs/2026-11-27-ranked-foundation-design.md`

- [ ] **Step 1: Run the gate over the channel and over WSS**
  - Run `pwsh tools/network_gate.ps1`, then its `rounds` command (`all`) and its `wss` command (`all`).
  - Expected: about 40 minutes in all. The reports land in `artifacts/gate/reports/{A,B,C}.json` and `wss-{A,B,C}.json`.
- [ ] **Step 2: Stop if B failed over the channel**
  - If `B.json`'s `passed` is false, stop. Report every number to the owner:
    - accepted, mean and max lost, clock jumps, charged, RTT p50 and p95;
    - rejections, shot ages, `OtherTransportRounds`;
    - the WSS run beside it.
  - Write no ADR as accepted.
  - If only A or C failed, report them too and let the owner decide.
- [ ] **Step 3: Write `docs/ranked-network-gate.md`**
  - **The setup:** the date, the machine, WSL's kernel (`uname -r`), the commit and each profile's netem arguments.
  - **The results:** three tables, each row with its pass or fail:
    - handshakes, from Task 3;
    - rounds over WSS, from `wss-*.json`;
    - rounds over the channel.
  - **The verdict.**
  - **Notes:**
    - Charges come from the Cap, not the transport.
    - Clock jumps count as round time lost (plan 1 ruling R16).
    - Netem's jitter reorders packets on loopback.
- [ ] **Step 4: Write ADR-0003** (Status Accepted)
  - **Context:**
    - The roadmap's §5.1 default was a headless Godot server over ENet with DTLS.
    - The WSS gate failed, with its numbers.
  - **Decision:**
    - a .NET Kestrel server;
    - WSS with a pinned self-signed certificate for sign-in and the lobby;
    - rounds over the UDP round channel, with DTLS 1.2 from BouncyCastle.Cryptography 2.7.0 and the same pinned key;
    - repeat-until-acknowledged delivery, with fallback to WSS;
    - JSON messages and an engine-free round core;
    - SQLite in plan 3, and Steamworks.NET in plan 2.
  - **Consequences:**
    - both gate results;
    - the UDP port in the firewall;
    - the BouncyCastle DLL in the game from plan 4;
    - WSS rounds counting for the board, with their transport recorded;
    - approach B is no longer needed.
  - **Links:** both specs and the gate report.
- [ ] **Step 5: Update the foundation spec**
  - **Approaches:** A gains the round channel, with a pointer to the channel spec.
  - **"How it fits together":** add the channel steps.
  - **Messages:** add the three new messages.
  - **Validation and limits:** add the channel rows.
  - **Threats:** apply the channel spec's changes.
  - **Hosting:** the firewall opens the UDP port too.
  - **Testing and gates:** the gate runs over the channel.
- [ ] **Step 6: Update the glossary and toolchain manifest**
  - **`GLOSSARY.md`:**
    - **Ranked** now says server-owned play over WSS and the round channel, built in P2.
    - Add these terms, in the existing entry format:
      - **Round channel**: the DTLS-encrypted UDP path a ranked round's messages take once bound;
      - **Ranked round**;
      - **Round time**, as against wall time;
      - **Target clock**;
      - **Compensation window**;
      - **Start tick**, which is the charge;
      - **Uncounted gap**, which is wall time, not the **Gap tick**;
      - **Round key**;
      - **Official result**.
  - **`docs/toolchain-manifest.md`:** add
    - the ASP.NET Core shared framework, which is part of the pinned SDK;
    - BouncyCastle.Cryptography 2.7.0;
    - the self-contained `linux-x64` publish;
    - the gate's WSL2 Ubuntu with iproute2 `tc netem`.
- [ ] **Step 7: Run the full suite**

  Run: `pwsh tools/test.ps1`
  Expected: PASS.

- [ ] **Step 8: Commit**

```bash
git add docs/ranked-network-gate.md
git commit -m "docs: record the ranked network gate results"
git add docs/decisions/0003-ranked-server-dotnet-round-channel.md
git commit -m "docs: add adr 0003 for the ranked server and round channel"
git add docs/superpowers/specs/2026-11-27-ranked-foundation-design.md
git commit -m "docs: amend the ranked foundation spec for the round channel"
git add GLOSSARY.md docs/toolchain-manifest.md
git commit -m "docs: add the ranked round terms to the glossary"
```

This is the stop point. Plan 2 is written only after the owner has seen the numbers.

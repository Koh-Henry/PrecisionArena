# The Steam check (plan 2, Task 1)

2026-12-11 · the stop point before anything is built on Steamworks.NET · spec: `docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md`, "Testing and gates", items 1–9.

**Status: done. No stop.** All nine items are settled:
- Item 1 passes by the owner's ruling: accept the fork's package, pinned `[2026.165.3]`.
- Items 3 and 4 pass: Windows and Linux game servers both accept a ticket from the owner's Steam.
- A ticket naming no recipient is accepted (item 5).
- A corrupted ticket is refused, so Steam really checks tickets (items 3 and 9).

The work ran in two sittings:
1. **The first, 23:32–23:38Z, ran signed out.** Steam had signed the owner's client out at 23:05:57 UTC (`'Request revoked'`, no auto-reconnect), and no ticket could be issued.
2. **The second, 23:56Z–00:26Z, ran after the owner signed Steam back in (23:55:08Z)** and did every ticket check.

Times are UTC. The owner's Steam ID is redacted here as `<owner>`; no ticket bytes appear in this file. The run logs are in the git-ignored `artifacts/steam_check/run/` (first sitting) and `run2/` (second sitting). Ticket bytes were scrubbed from them afterwards.

| Item | Result |
|---|---|
| 1. Package provenance and version | **PASS by the owner's ruling** (2026-12-11). As worded, the provenance check failed: the package comes from a community fork. Pinned `Steamworks.NET.AnyCPU` **`[2026.165.3]`** (SDK 1.65, `net10.0`) with `ExcludeAssets="native"`. |
| 2. Native files' source | **Done.** Windows and Linux client natives come from the SDK 1.65 zip (hashes below). The package bundles byte-identical copies, excluded. Linux `steamclient.so` comes from SteamCMD app 1007. The Windows server uses the installed Steam client's DLLs. |
| 3. Windows client ticket → game server | **PASS.** A ticket from the owner's running Steam is accepted by a game server on the same PC: `BeginAuthSession` OK, then `k_EAuthSessionResponseOK` after 1.16 s. A corrupted copy, or the genuine ticket under another Steam ID, is refused with `InvalidTicket`. Pack-size check passes. |
| 4. Linux (WSL) game server | **PASS.** A Windows client's ticket is accepted by the server under WSL Ubuntu (OK after 1.28 s), using SteamCMD's `steamclient.so` in `~/.steam/sdk64/`. Pack-size check passes. |
| 5. Ticket timing and no recipient | **PASS.** A `default(SteamNetworkingIdentity)` ticket (no recipient) is accepted. A ticket used within 20 ms of being made, before `GetAuthSessionTicketResponse_t`, still validates OK; the server answers about 1.2 s after the ticket was made either way. One first ticket, 27 ms after `InitEx`, failed once with handle 0 and didn't recur. |
| 6. Second ticket for a signed-in Steam ID | **Done.** It's refused at once with `k_EBeginAuthSessionResultDuplicateRequest`, and session 1 carries on. After `EndAuthSession`, the same ticket begins OK. A corrupted ticket for that Steam ID gets `InvalidTicket`, not `DuplicateRequest` (Task 10). |
| 7. Ports | **Done** on Windows and Linux. No fixed port: one ephemeral UDP socket and one loopback-only TCP listener. Outbound TCP to Valve on 443 and 27018 and to Akamai on 80 and 443. The same with a session open. |
| 8. Withdrawal delay | **Done.** `CancelAuthTicket`: `AuthTicketCanceled` after 1.2 s. Graceful exit (`SteamAPI.Shutdown`): `AuthTicketCanceled` after 3.3–3.6 s (5 of 6; one wasn't reported within 10 min). Killed process: no callback within 10 min 44 s, and its tickets stayed valid (one was accepted 12 min after the kill). |
| 9. An account that has never run Spacewar | **Done: OK.** This account already held the App ID 480 license. An account without it was not checked; that becomes a plan 4 tester row, and the NoLicenseOrExpired-on-480 rule is built as written. A corrupted ticket is refused, so Steam checks the ticket and Steam ID. |

## How to run the spike

The spike is `research/spikes/steam_check/` (`SteamCheck.csproj`, `Program.cs`, `steam_appid.txt` = `480`). It isn't in `PrecisionArena.sln`, has no lock file, and builds under the repo's `Directory.Build.props` (warnings as errors).

```powershell
cd research/spikes/steam_check
dotnet build -c Debug                      # Build succeeded, 0 warnings
$sw = [Environment]::GetEnvironmentVariable('PRECISION_ARENA_STEAMWORKS','User')
Copy-Item "$sw\win64\steam_api64.dll" bin\Debug\net10.0\   # git-ignored output only

# Linux: self-contained, run from the mounted Windows drive in WSL (no .NET install in WSL)
dotnet publish -c Release -r linux-x64 --self-contained true -o bin/publish/linux-x64
Copy-Item "$sw\linux64\libsteam_api.so" bin\publish\linux-x64\
```

- Run it from the output folder, so `steam_appid.txt` is in the working directory.
- `SteamCheck --help` lists the modes:
  - `client`: `SteamAPI.InitEx`, a ticket naming no recipient, then a callback pump.
  - `server`: a game server in authentication mode, anonymous logon, a pump, and `submit`/`end`/`status`/`quit` commands.
  - `flip`: an offline one-byte corruption.
  - `echo`: an offline test of the command reader.
- Long-running processes take commands from `--control <file>`, which they tail (append a line to send one). Without it they read stdin. Every output line carries a UTC timestamp to the millisecond, so the client's and server's logs line up.
- Start processes with an absolute `--control` path: a relative one resolves against the output folder.

Checked before the first Steam run, with no Steam calls: `--help` exits 0, `flip` inverts byte `len-16`, an unknown mode exits 1, and `echo` picked up commands appended by bash and by .NET's `File.AppendAllText` within about 30 ms, including a line written in two parts. (PowerShell 5's `Add-Content` can't append while the file is tailed: a sharing violation.) The Linux publish runs `--help` and `flip` in WSL.

**The second sitting** added `--delay <ms>` (pump callbacks before the first ticket). The client also now refuses a ticket while `SteamUser.BLoggedOn()` is False and skips `--submit-to` for an empty ticket. Running processes lock `bin/Debug/net10.0`, so those builds went to `bin/b2` and `bin/b3` (`dotnet build -c Debug -o bin/b3`), each with `steam_api64.dll` copied in. All are git-ignored.

## 1. The package

**Id and version:** `Steamworks.NET.AnyCPU` **2026.165.3**, pinned in the spike as `<PackageReference Include="Steamworks.NET.AnyCPU" Version="[2026.165.3]" ExcludeAssets="native" />`.
- The version scheme is `{year}.{SDK}.{patch}`, so 2026.165.x means Steamworks SDK 1.65.
- 2026.165.3 is the newest stable release (published 2026-10-22T09:38Z). It's the first that targets `net10.0` (2026.165.0–.2 target `net8.0`).
- It's also the first with the Linux resolver fix (fork PR #28, merged 2026-10-21): in 2026.165.2 the default resolver looked for `libAnyCPU``steam_api.so` on Linux and failed (fork issue #27).

**Provenance: not the Steamworks.NET project's own build.**

What nuget.org says (`api.nuget.org` v3 registration and search):
- Owner: `Fa_ge`. Authors: `rlabrecque Fa鸽`.
- `projectUrl` and repository: `https://github.com/Akarinnnnn/Steamworks.NET.AnyCPU`, commit `5ca0b29a2a1a96a5cc1749448adb5bfc2ecd8161` (in the nuspec).
- About 40,000 downloads. Not prefix-verified.

What GitHub shows (`gh api`):
- `Akarinnnnn/Steamworks.NET.AnyCPU` is a fork of `rlabrecque/Steamworks.NET` (default branch `anycpu-2`). Its README says: "forked from upstream Steamworks.NET and is maintained by @Akarainnnn".
- Akarinnnnn is an upstream contributor: 8 commits in `rlabrecque/Steamworks.NET`, including the upstream nuspec.
- The upstream README and its installation docs (`Steamworks/steamworks.github.io`, `installation/index.html`) don't mention any NuGet package. For non-Unity projects they say to build `Standalone/` or take the release zip. Upstream release `2025.165.0` (2026-10-29) ships `Steamworks.NET-Standalone_2025.165.0.zip` and a `.unitypackage`.
- In upstream issue #749 (2025-10-26), rlabrecque said he doesn't control the classic `Steamworks.NET` package, and that "@Akarinnnnn is Fa_ge on Nuget and has access to the ones associated with his name". In the same issue, Akarinnnnn wrote that "Package `Steamworks.NET.AnyCPU` is my fork".
- Upstream PR #738 (the AnyCPU work) was closed unmerged on 2026-12-02 as "essentially unmergeable".

How 2026.165.3 was built: by the fork's GitHub Actions workflow `build-and-publish.yml` (run 39756661005, on the tag push `2026.165.3` at commit `5ca0b29a2a`, conclusion success). It runs the fork's tests, then `dotnet pack ./Standalone3.0/Steamworks.NET.csproj`, then pushes to nuget.org with NuGet trusted publishing (OIDC, no stored key). The run's commit matches the nuspec's.

The alternatives, as of today:
- The classic `Steamworks.NET` NuGet package is third-party (owners `DigitalDescentLLC`, `thetestgame`) and stale: 2024.8.0, SDK 1.60.
- `Facepunch.Steamworks` on NuGet is Facepunch's own, but stale: 2.3.3, from 2020-02, for `netstandard2.0`. Its newer releases (2.5.2, 2026-04) exist only as GitHub zips.

**Known issues in the fork that matter here:**
- Fork issue #23 / PR #1: struct pack size. Windows needs pack 8, Linux and macOS pack 4, in a single AnyCPU assembly. Fixed in the 1.65 releases with pack-size-aware marshalling. **Checked here, and it passes on both platforms:** `ValidateAuthTicketResponse_t.m_OwnerSteamID` (offset 16 under pack 8, 12 under pack 4) equalled the player's Steam ID in every callback (items 3 and 4).
- Fork PR #30: a `CallResult` re-armed from its own handler lost its handle. It was merged on 2026-10-28, after 2026.165.3, and isn't released. The auth flow uses `Callback<T>`, not `CallResult<T>`, so it doesn't apply.

**How the native library is resolved:**
- The managed assembly P/Invokes synthetic names. A `DllImportResolver`, which it registers on itself from `NativeMethods`' static constructor, turns them into `steam_api64.dll` (Windows x64) or `libsteam_api.so` (Linux).
- The resolver first tries `NativeLibrary.TryLoad(simpleName, assembly, searchPath)`. That covers deps.json `runtimes/<rid>/native` and the OS search path.
- If that fails, it tries `<assembly directory>/<file>`, or `AppContext.BaseDirectory` when `Assembly.Location` is empty.
- A consumer can install its own resolver before the first Steam call, using `Steamworks.AnyCPU.SteamNativeLibraryNameHelper` (the package's `docs/anycpu/Customize Steamworks Native Resolver.md`).

**The package carries its own natives:**
- They sit at `runtimes/{win-x64,win-x86,linux-x64,linux-arm64,osx-*,android-arm64}/native/`, and they are byte-identical to the SDK 1.65 files (hashes below). That contradicts the spec's "the native files aren't in the package".
- The spike sets `ExcludeAssets="native"`, which leaves no `runtimes/` folder in the output and no native assets in `SteamCheck.deps.json`. It copies the SDK's files next to the exe, where the resolver's first try finds them.
- Seen at run time:
  - Windows: `...\bin\Debug\net10.0\steam_api64.DLL` loaded.
  - Linux: `.../bin/publish/linux-x64/libsteam_api.so` loaded.

Package file hashes (SHA-256):
- `steamworks.net.anycpu.2026.165.3.nupkg`: `254b06a1d88ee7fe3a47ca107c3ca3fb13b0d81a0cde4b4efd872467d682f2db`. Its SHA-512 matches nuget.org's.
- `lib/net10.0/Steamworks.NET.dll`: `94e76716e85530fcae0606af24c8763d4165124320a25df49b69dcb5691f33e6`.

**Verdict: PASS, by the owner's ruling (2026-12-11).** As worded, the provenance check failed, so the first pass of this check stopped here for the owner's decision. The facts it was decided on:
- The fork is built in public CI from a tagged commit, by an upstream contributor whom the upstream maintainer acknowledges.
- The upstream project publishes no NuGet package of its own.
- The named fallback's NuGet package is six years old.

**The owner's ruling:** accept the fork's `Steamworks.NET.AnyCPU`, pinned to exactly `[2026.165.3]`, with `ExcludeAssets="native"`, and take Valve's natives from `PRECISION_ARENA_STEAMWORKS`. The spec and plan were updated to match (commit `cb7ced4`).

## 2. The native files

From the Steamworks SDK 1.65 download (partner.steamgames.com, fetched by the owner). It's unpacked outside the repo; the user environment variable `PRECISION_ARENA_STEAMWORKS` = `<steamworks sdk>\redistributable_bin`.

| File | SHA-256 |
|---|---|
| `steamworks_sdk_165.zip` | `8c42792e09100988e31e3dc069de2eb1bc60702a0445bb37298ba0c54067c202` (re-hashed here: matches) |
| `win64/steam_api64.dll` (319,128 bytes) | `e6d9bafb9a41e42fba7b21553db49f8719027af3f0deb23ff86cfc44d60e776d` |
| `linux64/libsteam_api.so` (385,840 bytes) | `eb2dd015b84177cf4f4326fe578aab375fd8931bbbd719c7492420d9777007fe` |

- The package's `runtimes/win-x64/native/steam_api64.dll` and `runtimes/linux-x64/native/libsteam_api.so` have exactly these hashes.
- **Linux `steamclient.so`** comes from SteamCMD's app 1007 ("Steamworks SDK Redist"), buildid `25329704` (item 4):
  - `linux64/steamclient.so` (46,728,928 bytes): `1a99f39637a505ce2dbfec697dafa118c2d1b8df7dea1412557e2d5ad0a2c7d4`.
  - SteamCMD's installer `steamcmd_linux.tar.gz` (2,428,561 bytes): `cebf0046bfd08cf45da6bc094ae47aa39ebf4155e5ede41373b579b8f1071e7c`.
- **Windows game server:** no SteamCMD files were needed. It loaded the installed Steam client's DLLs (item 3).

## 3. Windows: a ticket from the owner's Steam, checked by a game server on the same PC

**Before the first sitting:**
- `steam.exe` was running, and `HKCU\Software\Valve\Steam\ActiveProcess` had a non-zero `ActiveUser` and `SteamClientDll64` = `<steam install>\steamclient64.dll`.
- No `HKCU\Software\Valve\Steam\Apps\480` key existed, which fits "never ran Spacewar".
- `loginusers.vdf` had `WantsOfflineMode` = `0`.

**What I missed until after the client started:** `<steam install>\logs\connection_log.txt` shows that Steam had already signed this client out:

```
[2026-12-11 18:05:57] [Logged On, 4, 19] [U:1:<owner>] RecvMsgClientLoggedOff('Request revoked')
[2026-12-11 18:05:57] [Logged Off, 4, 0] [U:1:<owner>] ConnectionDisconnected('Disconnected By Remote Host') : 'Request revoked' (162.254.192.99:443, WebSocket)
[2026-12-11 18:05:57] [Logged Off, 4, 0] [U:1:<owner>] ConnectionDisconnected() not auto reconnecting due to Request revoked
[2026-12-11 18:05:57] [Logged Off, 0, 0] [U:1:<owner>] Sending SteamServersDisconnected_t because we were logged on
```

The log's times are local (UTC−5), so this was 23:05:57Z. Nothing later in the log shows a logon; at 18:34:20 the client reports `CClientJobGetClientUpdateHosts: failed to get updated list, error 3`. The client process stays up and looks signed in locally, but it has no Steam connection.

**First sitting, signed out: client run (`client --control ...\client1.ctl`, from the output folder), 23:32:40Z–23:34:04Z:**

```
23:32:41.010Z SteamAPI.InitEx -> k_ESteamAPIInitResult_OK (0) msg=''
23:32:41.023Z client steamId=<owner> BLoggedOn=False GetAppID=480 BIsSubscribed=True BIsSubscribedApp(480)=True
23:32:41.042Z module ...\bin\Debug\net10.0\steam_api64.DLL
23:32:41.042Z module <steam install>\steamclient64.dll   (+ vstdlib_s64.dll, tier0_s64.dll from <steam install>)
23:32:41.050Z TICKET n=1 handle=0 len=0 identity=default SteamNetworkingIdentity
23:32:53.441Z status BLoggedOn=False
23:34:01.315Z TICKET n=2 handle=0 len=0 identity=NULL pointer
23:34:04.320Z SteamAPI.Shutdown ... exit 0
stderr: Setting breakpad minidump AppID = 480 / SteamInternal_SetMinidumpSteamID: Caching Steam ID: <owner> [API loaded no]
```

- A .NET 10 console app starts Steam as App ID 480 through the owner's running client (`InitEx` OK in about 0.7 s).
- **Signed out, `GetAuthSessionTicket` fails synchronously** with `k_HAuthTicketInvalid` (0) and length 0, whether the identity is a default `SteamNetworkingIdentity` or a NULL pointer, and no `GetAuthSessionTicketResponse_t` arrives. So the failure says nothing about the no-recipient form (item 5). It does show that the game side has to check `SteamUser.BLoggedOn()` and a zero handle, and report "Steam is offline" as its own reason.

**The first ticket check, after the owner signed Steam back in** (`connection_log.txt`: `RecvMsgClientLogOnResponse() : [U:1:<owner>] 'OK'` at 18:55:08 local, 23:55:08Z). This was the first time Steam's servers saw a ticket from this account for App ID 480. Logs are in `artifacts/steam_check/run2/`.

```
client1 (bin/Debug/net10.0, client --control ...\client1.ctl)
23:56:14.012Z SteamAPI.InitEx -> k_ESteamAPIInitResult_OK (0) msg=''
23:56:14.020Z client steamId=<owner> BLoggedOn=True GetAppID=480 BIsSubscribed=True BIsSubscribedApp(480)=True
23:56:14.036Z before the first ticket: BLoggedOn=True
23:56:14.039Z TICKET n=1 handle=0 len=0 identity=default SteamNetworkingIdentity     <- failed, see item 5
23:56:31.402Z TICKET n=2 handle=2 len=234 identity=NULL pointer
23:56:32.576Z CB GetAuthSessionTicketResponse_t handle=2 eResult=k_EResultOK (1)

server (same PC, server --control ...\server.ctl)
23:56:41.412Z GameServer.InitEx(...) -> k_ESteamAPIInitResult_OK (0)
23:56:41.880Z CB SteamServersConnected_t serverSteamId=90299442888872989 BSecure=False
# SteamCheck flip <ticket 2>  ->  FLIPPED index=218 of 234 old=00 new=FF   (one byte, 16 from the end)
23:56:53.120Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=6F9B3CA188F4 -> k_EBeginAuthSessionResultInvalidTicket (1)
#   no session opened, so no EndAuthSession; no callback in the next 27 s
23:57:20.372Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=4BA66FEBC88D -> k_EBeginAuthSessionResultOK (0)
23:57:21.534Z CB ValidateAuthTicketResponse_t steamId=<owner> response=k_EAuthSessionResponseOK (0) ownerSteamId=<owner> (1162 ms after its BeginAuthSession)
```

- **Item 3 passes.** A .NET 10 console app gets a ticket through the owner's running Steam, and a game server on the same PC accepts it for the owner's Steam ID: `BeginAuthSession` returns OK, then `ValidateAuthTicketResponse_t` arrives with `k_EAuthSessionResponseOK` 1.16 s later.
- **Steam really checks tickets.** The copy with one byte inverted (index 218 of 234) is refused at once by `BeginAuthSession` with `k_EBeginAuthSessionResultInvalidTicket`, and no session opens. Refusing it didn't burn the genuine ticket, which was accepted 27 s later.
- **The Steam ID is bound to the ticket.** A fresh genuine ticket (n=4, NULL identity) submitted for a different Steam ID (`<owner>+1`) is refused at once: `23:58:03.146Z BeginAuthSession steamId=<owner+1> ... -> k_EBeginAuthSessionResultInvalidTicket (1)`.
- **Pack size passes on Windows.** `ValidateAuthTicketResponse_t.m_OwnerSteamID` equals `m_SteamID` (the account isn't family-shared) in every callback of the run. So the package's Windows pack-8 layout is right for this struct (`m_OwnerSteamID` sits at offset 16).

**First sitting: game server alone (`server --control ...\server.ctl`, same PC, 23:34:26Z–23:35:34Z):**

```
23:34:26.549Z GameServer.InitEx(ip 0, game port 27015, query port 0xFFFF, eServerModeAuthentication) -> k_ESteamAPIInitResult_OK (0) msg=''
23:34:26.565Z module <steam install>\steamclient64.dll / tier0_s64.dll / vstdlib_s64.dll
23:34:26.572Z LogOnAnonymous called; SetAdvertiseServerActive(false)
23:34:27.269Z CB SteamServersConnected_t serverSteamId=90299441767860253 BSecure=False
23:34:27.370Z CB GSPolicyResponse_t secure=0
23:35:34.361Z CB SteamServersDisconnected_t eResult=k_EResultOK   (after LogOff)
23:35:34.796Z GameServer.Shutdown; exit 0
```

- **With Steam installed, the Windows game server uses the installed client's `steamclient64.dll`, `tier0_s64.dll` and `vstdlib_s64.dll`** (from `HKCU\...\ActiveProcess\SteamClientDll64`). SteamCMD's copies weren't needed.
- Not tested: a Windows host without Steam installed.
- The anonymous logon takes about 0.7 s. The Linux server got a different server Steam ID on its start (`90299441769913373`), which fits the spec's "an anonymous game server gets a new ID on every start".
- `BSecure` is false, as expected without VAC in authentication mode.
- The in-process steamclient writes its own log, `<steam install>\logs\connection_log_27015.txt` (named after the game port).

### The calls that worked (for Tasks 4, 7 and 10)

```csharp
// Client (ClientCore.Steam). steam_appid.txt "480" in the working directory. Never RestartAppIfNecessary.
ESteamAPIInitResult init = SteamAPI.InitEx(out string error);    // read `error` only when init != OK
CSteamID me = SteamUser.GetSteamID();
bool online = SteamUser.BLoggedOn();                              // false => no ticket will be issued
var ticketReady = Callback<GetAuthSessionTicketResponse_t>.Create(r => { /* r.m_hAuthTicket, r.m_eResult */ });
byte[] buffer = new byte[1024];
SteamNetworkingIdentity noRecipient = default;                   // m_eType Invalid: Steam treats it as "no recipient" (item 5)
HAuthTicket handle = SteamUser.GetAuthSessionTicket(buffer, buffer.Length, out uint length, ref noRecipient);
// handle.m_HAuthTicket == 0 (k_HAuthTicketInvalid) => failed (signed out, or once right after InitEx); the ticket is buffer[0..length] (234 bytes)
// The ticket may be sent at once: no need to wait for GetAuthSessionTicketResponse_t (item 5), which every process of the user receives (match the handle)
SteamUser.CancelAuthTicket(handle);                               // the server sees AuthTicketCanceled about 1.2 s later
SteamAPI.RunCallbacks();                                          // pumped every 10 ms on the Steam thread
SteamAPI.Shutdown();                                              // cancels this process's tickets (usually seen about 3.4 s later); a killed process cancels nothing

// Server (PrecisionArena.Server). Same steam_appid.txt.
ESteamAPIInitResult gs = GameServer.InitEx(0, gamePort, Constants.STEAMGAMESERVER_QUERY_PORT_SHARED,
    EServerMode.eServerModeAuthentication, "1.0.0.0", out string gsError);   // gsError is garbage on success (Linux)
var connected = Callback<SteamServersConnected_t>.CreateGameServer(_ => { });
var failure   = Callback<SteamServerConnectFailure_t>.CreateGameServer(r => { /* r.m_eResult, r.m_bStillRetrying */ });
var lost      = Callback<SteamServersDisconnected_t>.CreateGameServer(r => { });
var validated = Callback<ValidateAuthTicketResponse_t>.CreateGameServer(r => { /* r.m_SteamID, r.m_eAuthSessionResponse, r.m_OwnerSteamID */ });
SteamGameServer.SetModDir("spacewar");
SteamGameServer.SetProduct("SteamworksExample");
SteamGameServer.SetGameDescription("PrecisionArena steam check");
SteamGameServer.SetDedicatedServer(true);
SteamGameServer.LogOnAnonymous();
SteamGameServer.SetAdvertiseServerActive(false);
EBeginAuthSessionResult begin = SteamGameServer.BeginAuthSession(ticket, ticket.Length, steamId);   // != OK => rejected at once, no callback
// OK => ValidateAuthTicketResponse_t for steamId about 1.2 s later: k_EAuthSessionResponseOK, or a later AuthTicketCanceled (6) on withdrawal
SteamGameServer.EndAuthSession(steamId);                          // no callback; the client's ticket stays valid
GameServer.RunCallbacks();                                        // pumped every 10 ms on the Steam thread
SteamGameServer.LogOff(); GameServer.Shutdown();
```

- `Callback<T>` objects must stay referenced. The spike keeps them in a list and calls `GC.KeepAlive` on it.
- The callback dispatcher is shared between `SteamAPI` and `GameServer`; `RunCallbacks` of each side dispatches that side's callbacks.

## 4. Linux: the game server under WSL Ubuntu

The owner approved this, and lib32gcc-s1 was installed by the owner (dpkg: `install ok installed`, `16-20260322-1ubuntu1.1`). The distro is `Ubuntu 26.04.1 LTS`, kernel `6.18.33.1-microsoft-standard-WSL2`.

```bash
mkdir -p ~/steamcmd && cd ~/steamcmd
curl -sSfL -o steamcmd_linux.tar.gz https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz
tar -xzf steamcmd_linux.tar.gz
./steamcmd.sh +login anonymous +app_update 1007 validate +quit
#   ... Connecting anonymously to Steam Public...OK ... Success! App '1007' fully installed.
# installed to ~/Steam/steamapps/common/Steamworks SDK Redist/ (SteamCMD's root is ~/Steam), buildid 25329704
mkdir -p ~/.steam/sdk64
cp "$HOME/Steam/steamapps/common/Steamworks SDK Redist/linux64/steamclient.so" ~/.steam/sdk64/steamclient.so
```

Nothing else was installed. SteamCMD itself lives in `~/steamcmd`, and its data and logs are in `~/Steam`.

**Running it:** start the server from Windows with a long-lived `wsl.exe`, so the Linux process lives as long as that process does. A `setsid nohup ... &` inside a one-shot `wsl.exe -e bash -lc` died before its redirections were made.

```powershell
Start-Process wsl.exe -ArgumentList '-d','Ubuntu','-e','bash','-lc','"cd <repo>/research/spikes/steam_check/bin/publish/linux-x64 && exec ./SteamCheck server --control <repo>/artifacts/steam_check/run/wsl-server.ctl"' -RedirectStandardOutput ...\wsl-server.log -RedirectStandardError ...\wsl-server.err -WindowStyle Hidden
```

```
23:37:12.454Z server pid=1867 cwd=<repo>/.../bin/publish/linux-x64 steam_appid.txt=480 os=Ubuntu 26.04.1 LTS
23:37:13.526Z GameServer.InitEx(...) -> k_ESteamAPIInitResult_OK (0) msg='<garbage bytes>'
23:37:13.539Z module ~/.steam/sdk64/steamclient.so
23:37:13.539Z module <repo>/.../bin/publish/linux-x64/libsteam_api.so
23:37:14.518Z CB SteamServersConnected_t serverSteamId=90299441769913373 BSecure=False
23:37:42.499Z GameServer.Shutdown; exit 0
stderr:
  dlopen failed trying to load: steamclient.so with error: steamclient.so: cannot open shared object file: No such file or directory
  [S_API] SteamAPI_Init(): Loaded '~/.steam/sdk64/steamclient.so' OK.  (First tried local 'steamclient.so')
  [S_API FAIL] Tried to access Steam interface SteamNetworkingUtils004 before SteamAPI_Init succeeded.
```

- The self-contained `linux-x64` publish (194 files) runs straight from the mounted Windows drive, with no .NET in WSL.
- `libsteam_api.so` first looks for `steamclient.so` in the working directory, then in `~/.steam/sdk64/`.
- On a successful init, `InitEx`'s error message is uninitialised memory, so read it only when the result isn't OK.
- The `SteamNetworkingUtils004` line is harmless here, but Task 4 should know about it. Probably Steamworks.NET's game-server context touches a client-side accessor during init. It appeared only on Linux (Windows stderr didn't show it).

**The ticket check (item 4 passes)** (`artifacts/steam_check/run2/`; a second WSL server start at 00:03:28Z got the new server ID `90299443078913053`):

```
client3 (Windows, bin/b3, client --delay 2000)
00:12:38.962Z TICKET n=1 handle=7 len=234 identity=default SteamNetworkingIdentity
00:12:40.123Z CB GetAuthSessionTicketResponse_t handle=7 eResult=k_EResultOK (1)
wsl server
00:12:41.599Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=149EE82B6FED -> k_EBeginAuthSessionResultOK (0)
00:12:42.865Z CB ValidateAuthTicketResponse_t steamId=<owner> response=k_EAuthSessionResponseOK (0) ownerSteamId=<owner> (1282 ms after its BeginAuthSession)
```

- **A ticket from the Windows client is accepted by the game server under WSL Ubuntu**, using SteamCMD's `steamclient.so` and the SDK's `libsteam_api.so`. Ten more Linux sessions were accepted the same way (items 5 and 8).
- **Pack size passes on Linux too:** `m_OwnerSteamID` equals `m_SteamID` (pack 4, where `m_OwnerSteamID` sits at offset 12).

## 5. Tickets: the "ticket ready" callback and naming no recipient

**Done. A ticket naming no recipient is accepted, and it works before Steam's "ticket ready" callback arrives.**

**How to ask for a no-recipient ticket with this package:** pass `default(SteamNetworkingIdentity)`, whose `m_eType` is 0 (`k_ESteamNetworkingIdentityType_Invalid`), to `SteamUser.GetAuthSessionTicket(byte[], int, out uint, ref SteamNetworkingIdentity)`.
- The wrapper always passes a non-NULL pointer. Valve's header (`isteamuser.h`, SDK 1.65) documents NULL as "no recipient", and Steam treats a pointer to an Invalid identity the same way.
- Tickets made that way were accepted 12 times by game servers on Windows and Linux (and NULL-form tickets 5 times). A recipient mismatch would have answered `k_EAuthSessionResponseAuthTicketNetworkIdentityFailure` (10); it never appeared.
- The NULL form, a direct P/Invoke (`SteamAPI_SteamUser_v023()` then `SteamAPI_ISteamUser_GetAuthSessionTicket(self, buf, max, out len, IntPtr.Zero)`), works too and gives the same 234-byte tickets. The package's form needs no extra P/Invoke, so it's the one to use.

**Using a ticket before `GetAuthSessionTicketResponse_t`:** `--submit-to` and `ticket submit=<file>` append the ticket to the server's command file the moment `GetAuthSessionTicket` returns, before the client pumps a single callback.

| Server | Ticket created | `BeginAuthSession` (result) | Client's `GetAuthSessionTicketResponse_t` | Server's `ValidateAuthTicketResponse_t` |
|---|---|---|---|---|
| WSL | 00:12:58.740 (default) | 00:12:58.746, +6 ms (OK) | 00:12:59.877, +1.137 s (OK) | 00:13:00.009, +1.269 s (**OK**) |
| WSL | 00:13:05.762 (default) | 00:13:05.779, +17 ms (OK) | 00:13:06.919, +1.157 s (OK) | 00:13:06.982, +1.220 s (**OK**) |
| WSL | 00:13:12.794 (NULL) | 00:13:12.802, +8 ms (OK) | 00:13:13.983, +1.189 s (OK) | 00:13:14.015, +1.221 s (**OK**) |
| Windows | 00:17:38.223 (default) | 00:17:38.240, +17 ms (OK) | 00:17:39.427, +1.204 s (OK) | 00:17:39.441, +1.218 s (**OK**) |

The seven WSL sessions of item 8's later runs (clients 5–7) were submitted the same way, 1–20 ms after their tickets were made, and all validated OK.

- **The game needn't wait for the "ticket ready" callback before sending the ticket.** `BeginAuthSession` accepts the ticket at once, and the server's OK arrives about 1.2 s after the ticket was made. That's 14–132 ms after the client's callback, so the server's answer waits on the same thing the client's callback does.
- A server sees 1.15–1.28 s from `BeginAuthSession` to `ValidateAuthTicketResponse_t` whenever the ticket was made (17 measurements, 6 on Windows and 11 on Linux). That's well inside the verifier's 10 s timeout. `ISteamIdentity.GetTicket` can stay synchronous.
- `GetAuthSessionTicketResponse_t` always came back `k_EResultOK`, 1.1–1.2 s after the request.

**The first ticket right after `InitEx` failed once.** At 23:56:14.039Z, 27 ms after `InitEx` and with `BLoggedOn=True`, the first ticket of the first App ID 480 process after the owner signed back in came back with handle 0 and length 0, and no callback.
- Handle 1 was consumed: the next ticket, 17 s later, was handle 2.
- It didn't happen again in ten later first tickets, made 37 ms to 2.2 s after `InitEx` (runs `first1`–`first4` and clients 2–7).
- So the game side should treat a zero handle as a typed, retryable failure (for example, one retry after a second) and not assume it means "signed out".

## 6. A second ticket while a session is open

**Done.** Session 1 is open and OK on one `server` process (client 1's ticket 2, for `<owner>`). Client 2 is a second process on the same account (`bin/b2`, `client --delay 2000`, default identity):

```
client2 23:58:46.779Z TICKET n=1 handle=5 len=234 identity=default SteamNetworkingIdentity
client2 23:58:47.980Z CB GetAuthSessionTicketResponse_t handle=5 eResult=k_EResultOK (1)
client1 23:58:47.977Z CB GetAuthSessionTicketResponse_t handle=5 eResult=k_EResultOK (1)     <- client 1 gets client 2's callback too
server  23:58:57.235Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=8FEEA9575067 -> k_EBeginAuthSessionResultDuplicateRequest (2)
#       no callback for session 1 in the next 19 s; session 1 stays open and OK
server  23:59:16.694Z EndAuthSession steamId=<owner> done
server  23:59:16.696Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=8FEEA9575067 -> k_EBeginAuthSessionResultOK (0)
server  23:59:17.885Z CB ValidateAuthTicketResponse_t steamId=<owner> response=k_EAuthSessionResponseOK (0) ownerSteamId=<owner> (1189 ms after its BeginAuthSession)
```

- **A second ticket for a Steam ID with an open session is refused at once with `k_EBeginAuthSessionResultDuplicateRequest` (2), and the first session carries on.** Nothing arrives for it.
- **After `EndAuthSession`, the same second ticket begins OK** and validates OK about 1.2 s later. Ending session 1 sends no callback, and client 1's ticket 2 isn't cancelled by it. Session 1 simply stops being tracked.
- For the replacement design (Task 10): the server can't learn whether a second ticket is good while the first session is open. It has to end session 1 before Steam will judge ticket 2. If ticket 2 then fails, the player's original session is gone. A new `BeginAuthSession` with ticket 1 doesn't bring it back: that ticket answers `AuthTicketCanceled` once its session has been ended (see the corrupted-ticket check below). Alternatively, ticket 2 could be checked on a second game-server instance. This wasn't tested.
- **`GetAuthSessionTicketResponse_t` is delivered to every process of the same Steam user**, not only the one that asked: client 1 got client 2's handle 5. Ticket handles are numbered by the Steam client across processes (client 2's first ticket was handle 5). The game side has to match the callback's `m_hAuthTicket` to its own handle.

**A corrupted ticket for a Steam ID with an open session (Task 10, 2026-12-12).** The question: does Steam answer `DuplicateRequest` for a bad ticket naming a signed-in Steam ID before it checks the ticket? If it did, a bogus `hello` would send the verifier down its supersede path and end the signed-in player's Steam session.
- The setup: one `server` process and one `client` process on the owner's running Steam. Both took their commands over stdin from a scratch driver that held the ticket in memory, so no ticket bytes were written anywhere.
- The corrupted copy is the genuine ticket with byte 218 of 234 (16 from the end) inverted, as in item 3.

```
server 04:42:15.880Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=D6A2978F87B9 -> k_EBeginAuthSessionResultOK (0)
server 04:42:17.015Z CB ValidateAuthTicketResponse_t steamId=<owner> response=k_EAuthSessionResponseOK (0) ownerSteamId=<owner> (1138 ms after its BeginAuthSession)
#      session 1 open; the corrupted copy, same Steam ID:
server 04:42:17.048Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=B3A9477147F7 -> k_EBeginAuthSessionResultInvalidTicket (1)
#      no callback for session 1 in the next 12 s
server 04:42:30.204Z EndAuthSession steamId=<owner> done
server 04:42:30.205Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=B3A9477147F7 -> k_EBeginAuthSessionResultInvalidTicket (1)
#      the genuine ticket again, after its session was ended:
server 04:42:35.282Z BeginAuthSession steamId=<owner> len=234 sha256[0..6]=D6A2978F87B9 -> k_EBeginAuthSessionResultOK (0)
server 04:42:36.459Z CB ValidateAuthTicketResponse_t steamId=<owner> response=k_EAuthSessionResponseAuthTicketCanceled (6) ownerSteamId=0 (1178 ms after its BeginAuthSession)
client 04:42:36.475Z command: exit      <- after that callback, so the client's shutdown didn't cause it
```

- **`InvalidTicket`, not `DuplicateRequest`.** Steam judged the corrupted ticket before it looked for the open session, so a bogus hello like this one can't end a signed-in player's Steam session. The verifier's first `BeginAuthSession` answers `InvalidTicket`, so it never takes the supersede path and returns `Rejected`. Session 1 carried on, with no callback. Only this one corruption was tried: a single byte 16 from the end.
- **A ticket whose session was ended can't open another.** `BeginAuthSession` accepts it, then `ValidateAuthTicketResponse_t` answers `AuthTicketCanceled` about 1.2 s later. Item 8's long-lived ticket that validated OK was different: it hadn't been used before it was submitted. This was seen once.
- **Not tested: a genuine ticket from another account naming the signed-in Steam ID.** That needs a second account. Whether Steam checks the ID mismatch or the open session first decides whether such a hello reaches the supersede path. If it does, it ends the signed-in player's Steam session while their connection plays on.

## 7. Ports and outbound access

Game server with `usQueryPort` = `STEAMGAMESERVER_QUERY_PORT_SHARED` (0xFFFF) and game port 27015.

Windows (`Get-NetUDPEndpoint -OwningProcess`, `Get-NetTCPConnection -OwningProcess`, about 8 s after logon and again about 48 s after it):
- UDP: one socket, `0.0.0.0:<ephemeral>` (59151), all through the run.
- TCP listen: `127.0.0.1:<ephemeral>` (59023) only, loopback.
- Nothing on 27015 (UDP or TCP) and no query port.
- Outbound TCP right after logon:
  - `162.254.192.98:443`, `162.254.193.75:443`, `162.254.192.98:27018`, `162.254.192.99:27018` (all `*.valve.net`)
  - `23.58.157.5:443` ×2 and `23.219.36.109:80` (Akamai)
- Steady state: only the CM WebSocket, `162-254-193-75.valve.net:443`.
- With an auth session open (second sitting, 23:58:57Z), the same: one UDP `0.0.0.0:<ephemeral>`, one TCP listener on loopback, and one CM WebSocket `162.254.193.75:443`. Validating tickets adds no socket.

Linux (`ss -tunap`, pid 1867): the same shape.
- UDP: `0.0.0.0:60195`.
- TCP listen: `127.0.0.1:38091`.
- Outbound TCP to `162.254.192.99:443`, `162.254.193.103:443`, `162.254.193.75:27018`, `162.254.192.98:27018`, `23.58.157.26:443` and `23.219.36.113:80`.

What the steamclient's own log (`connection_log_27015.txt`) shows the game server doing:
1. An IPv6 HTTP check (`ipv6check-http.steamserver.net`, port 80, timed out) and an IPv6 UDP check (`ipv6check-udp.steamserver.net`, failed).
2. HTTPS `ISteamDirectory/GetCMListForConnect` (41 WebSocket CMs, no NetFilter CMs, "defaulting to WebSockets").
3. Pings to CMs on `cmp*-*.steamserver.net` ports 443 and 27018, then a WebSocket connection on 443, then the anonymous logon.

**Conclusions for the firewall notes (plan 4):**
- No inbound port beyond our own WSS and channel ports.
- The server needs outbound TCP 443 (CM WebSocket and the HTTPS directory) to Valve (`162.254.192.0/18` was seen) and to Akamai-hosted Steam web endpoints, plus 27018 (CM pings, optional) and 80 (the IPv6 check and an Akamai HTTP fetch).
- The ephemeral UDP socket is bound to `0.0.0.0`, but nothing was seen arriving on it. A stateful firewall that denies unsolicited inbound traffic doesn't affect it as far as this run shows; this wasn't tested with a deny-all rule.

## 8. How long Steam takes to report a withdrawn ticket

**Done.** Each row is the time from the client's action to the server's `ValidateAuthTicketResponse_t`, measured from both logs' UTC times on the same PC. Quitting the owner's Steam client wasn't tested (controller ruling); that's manual row S5.

| Withdrawal | Server | Client action | Server callback | Delay |
|---|---|---|---|---|
| `CancelAuthTicket` (client 2, handle 5) | Windows | 23:59:48.719 | 23:59:49.882 `k_EAuthSessionResponseAuthTicketCanceled` (6) | **1.16 s** |
| `CancelAuthTicket` (client 5, handle 16) | WSL | 00:24:38.498 | 00:24:39.729 `AuthTicketCanceled` (6) | **1.23 s** |
| `exit`: `SteamAPI.Shutdown` (client 2) | Windows | 00:11:45.913 | 00:11:49.234 `AuthTicketCanceled` (6) | **3.32 s** |
| `exit` (client 4) | Windows | 00:17:43.167 | 00:17:46.582 `AuthTicketCanceled` (6) | **3.41 s** |
| `exit` (client 5) | WSL | 00:25:09.481 | 00:25:12.858 `AuthTicketCanceled` (6) | **3.38 s** |
| `exit`, NULL-identity ticket only (client 6) | WSL | 00:25:35.885 | 00:25:39.448 `AuthTicketCanceled` (6) | **3.56 s** |
| `exit`, after 3 tickets validated and ended (client 7) | WSL | 00:26:20.227 | 00:26:23.778 `AuthTicketCanceled` (6) | **3.55 s** |
| `exit`, after 3 tickets validated and ended (client 3) | WSL | 00:14:05.839 | **none** by 00:24:12 | **not reported within 10 min** |
| `Stop-Process -Force` (client 1, no `Shutdown`) | Windows | 00:00:10.370 | **none** by 00:10:54 | **not reported within 10 min 44 s** |

- **Cancel and graceful exit are reported in about 1.2 s and 3.3–3.6 s.** Both are well inside a round.
- **One graceful exit wasn't reported** (client 3). Client 7 replayed its exact pattern and was reported normally, so the miss is unexplained. Don't treat the withdrawal callback as guaranteed.
- **A killed game process withdraws nothing.** No callback arrived for its open session.
  - Ticket 4 of the killed client 1 (made at 23:58:00Z, never validated, because its only begin was under the wrong Steam ID) was submitted for `<owner>` at 00:12:16Z, 12 minutes after the kill. It **validated OK**.
  - So a crashed or killed game's tickets stay valid at least that long. The server's own close handling (`EndAuthSession` when the connection closes) is what ends such a session, not Steam.
  - An unused ticket also stayed valid for at least 14 minutes after it was made.
- For manual row S5 (quit Steam during a round): what Steam reports when the whole client quits wasn't measured. The cancel and exit rows above suggest a few seconds, if Steam reports it at all.

## 9. An account that has never run Spacewar

**Done: the genuine ticket answered `k_EAuthSessionResponseOK`.** In the controller's words (ruling, 2026-12-11): **this account already held the App ID 480 license; an account without it was not checked; becomes a plan 4 tester row; the NoLicenseOrExpired-on-480 rule is built as written.**

The corrupted copy was refused (`k_EBeginAuthSessionResultInvalidTicket` at `BeginAuthSession`), and a genuine ticket under a different Steam ID was refused the same way (item 3). So Steam checks both the ticket and the Steam ID before it answers. Item 9 doesn't trip the stop rule.

How the account got here, in order:
1. Before any run there was no `HKCU\Software\Valve\Steam\Apps\480` key, which fits "never ran Spacewar".
2. **The first App ID 480 start (offline), 23:32:40Z–23:34:04Z.** The owner's Steam client had been signed out by Steam since 23:05:57Z (`'Request revoked'`, no auto-reconnect), which I found only after the client started.
   - `InitEx` OK, then `BLoggedOn=False`, `BIsSubscribed=True`, `BIsSubscribedApp(480)=True` at 23:32:41.023Z. **The client's license data already listed App ID 480, before Spacewar ever ran and with no Steam connection.**
   - Both ticket requests (default and NULL identity) returned handle 0 and length 0, with no callback. Nothing was submitted anywhere.
   - `SteamAPI.Shutdown`, exit 0, no crash.
3. Anonymous game servers only, which don't involve the owner's account: Windows 23:34:26–23:35:34Z, WSL 23:37:12–23:37:42Z.
4. The owner signed Steam back in at 23:55:08Z.
5. **The first ticket check, 23:56:14Z–23:57:21Z** (the controller ruled that this run counts as item 9's first ticket check):
   1. Client 1: `InitEx` OK, `BLoggedOn=True`, `BIsSubscribedApp(480)=True`.
   2. Ticket 2 (NULL identity, 234 bytes).
   3. The server refused the copy with one byte inverted, `InvalidTicket`, and no session opened.
   4. The genuine ticket: `BeginAuthSession` OK, then `ValidateAuthTicketResponse_t` `k_EAuthSessionResponseOK` with `ownerSteamId=<owner>`, 1.16 s later.

Not checked: what Steam answers for an account that doesn't hold the 480 license. This becomes a tester row in plan 4.

## Other findings for later tasks

- **The game side must treat "signed out" as its own failure:**
  - `SteamAPI.InitEx` succeeds while the Steam client is running but signed out.
  - `GetAuthSessionTicket` then returns 0 at once, with no callback.
  - Check `SteamUser.BLoggedOn()` before asking for a ticket.
  - Treat a zero handle as a typed failure that's worth one retry, since it happened once while signed in, 27 ms after `InitEx`.
- **`GetAuthSessionTicketResponse_t` goes to every process of the same Steam user** (item 6). Match `m_hAuthTicket` to your own handle. Ticket handles are numbered by the Steam client across processes.
- **`InitEx`'s out message** is meaningful only when the result isn't OK (on Linux it was garbage on success).
- **Pack size passes** on both platforms: `ValidateAuthTicketResponse_t.m_OwnerSteamID` equalled `m_SteamID` in every callback (Windows pack 8, Linux pack 4).
- **`BeginAuthSession`'s immediate result matters:**
  - `InvalidTicket` for a corrupted ticket or a Steam ID mismatch, and `DuplicateRequest` for a second ticket. In each case no session opens and no callback follows.
  - Only `OK` is followed by `ValidateAuthTicketResponse_t`: about 1.15–1.28 s later on both platforms, in every case.
- **Tickets outlive a killed process** (item 8). The client should `CancelAuthTicket` when the connection closes, as planned. The server must `EndAuthSession` on close and can't rely on Steam to report a dead game.
- **Don't ship the package's natives by accident:** without `ExcludeAssets="native"` they land in `runtimes/<rid>/native/` and are listed in deps.json. They're byte-identical to the SDK 1.65 files today. To control the source (the spec's constraint and the owner's ruling), exclude them and copy from `PRECISION_ARENA_STEAMWORKS`, as Task 4's targets file plans to.
- **Anonymous game servers get a new Steam ID on every start:** `90299441767860253`, `90299441769913373`, `90299442888872989`, `90299443078913053`.

## What's left

Nothing for this task. Carried to later work:
- **Plan 4 tester row:** an account that doesn't hold the App ID 480 license. What Steam answers for it wasn't checked (item 9).
- **Manual row S5:** quit the Steam client during a round, and time the withdrawal.
- **Manual row S8:** copy item 9's result. The first ticket check on the owner's account answered `k_EAuthSessionResponseOK`.
- **Not tested:** a Windows game server on a host without Steam installed, which would need SteamCMD's `steamclient64.dll`, `tier0_s64.dll` and `vstdlib_s64.dll`.

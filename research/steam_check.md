# The Steam check (plan 2, Task 1)

2026-12-11 · the stop point before anything is built on Steamworks.NET · spec: `docs/superpowers/specs/2026-12-11-ranked-steam-login-and-hardening-design.md`, "Testing and gates", items 1–9.

**Status: incomplete, with a STOP.**
- **STOP (item 1):** `Steamworks.NET.AnyCPU` is **not** the Steamworks.NET project's own build. It's a community fork's package, published by an upstream contributor. Under the stop rule the owner decides: accept the fork, or switch (Facepunch.Steamworks is the named fallback; see item 1).
- **Blocked (items 3, 5, 6, 8, 9 and the ticket half of 4):** the owner's Steam client had been signed out by Steam (`'Request revoked'`, 23:05:57 UTC) 27 minutes before the first run, and it doesn't reconnect by itself. A signed-out client gets no tickets, so nothing that needs a ticket could run. The owner has to sign Steam back in.

Times are UTC. The owner's Steam ID is redacted here as `<owner>`. The full run logs are in the git-ignored `artifacts/steam_check/run/`; they hold the ID but no tickets, since every ticket request failed.

| Item | Result |
|---|---|
| 1. Package provenance and version | **FAIL on provenance** (a fork, see below). Version settled: `Steamworks.NET.AnyCPU` **2026.165.3** (SDK 1.65, `net10.0`). |
| 2. Native files' source | Done. SDK 1.65 zip from the owner, hashes below. The package bundles byte-identical copies. SteamCMD app 1007 for Linux `steamclient.so`. |
| 3. Windows client ticket → game server | **Partly done.** The client `SteamAPI.InitEx` is OK as App ID 480. The game server init and anonymous logon are OK and use the installed Steam client's DLLs. **Ticket not tested:** Steam was signed out. |
| 4. Linux (WSL) game server | **Partly done.** SteamCMD and app 1007 are installed, `steamclient.so` is in `~/.steam/sdk64/`, and the server init and anonymous logon are OK. **Ticket not tested.** |
| 5. Ticket timing and no recipient | **Not tested.** A signed-out client gets handle 0 and length 0, with no callback. |
| 6. Second ticket for a signed-in Steam ID | **Not tested.** |
| 7. Ports | **Done** on Windows and Linux. The server opens no fixed port. It has one ephemeral UDP socket and one loopback-only TCP listener, plus outbound TCP to Valve on 443 and 27018 and to Akamai on 80 and 443. |
| 8. Withdrawal delay | **Not tested.** |
| 9. An account that has never run Spacewar | **Not answered.** The first ever App ID 480 start happened while Steam was signed out. No ticket was issued and none reached a server (exact record below). |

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
- Fork issue #23 / PR #1: struct pack size. Windows needs pack 8, Linux and macOS pack 4, in a single AnyCPU assembly. Fixed in the 1.65 releases with pack-size-aware marshalling. Not yet checked here: `ValidateAuthTicketResponse_t.m_OwnerSteamID` (offset 16 under pack 8, 12 under pack 4) should equal the player's Steam ID. That's the first thing to read once a ticket validates.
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

**Verdict:** the version is settled. The provenance check fails as worded, so this is a **STOP for the owner's decision**. The facts for that decision:
- The fork is built in public CI from a tagged commit, by an upstream contributor whom the upstream maintainer acknowledges.
- The upstream project publishes no NuGet package of its own.
- The named fallback's NuGet package is six years old.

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

**Before the run:**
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

**Client run (`client --control ...\client1.ctl`, from the output folder), 23:32:40Z–23:34:04Z:**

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
- **Not tested:** whether a game server accepts the genuine ticket for the owner's Steam ID.

**Game server (`server --control ...\server.ctl`, same PC, 23:34:26Z–23:35:34Z):**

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
SteamNetworkingIdentity noRecipient = default;                   // the wrapper takes `ref`, so NULL can't be passed
HAuthTicket handle = SteamUser.GetAuthSessionTicket(buffer, buffer.Length, out uint length, ref noRecipient);
// handle.m_HAuthTicket == 0 (k_HAuthTicketInvalid) => failed; the ticket is buffer[0..length]
SteamUser.CancelAuthTicket(handle);
SteamAPI.RunCallbacks();                                          // pumped every 10 ms on the Steam thread
SteamAPI.Shutdown();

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
EBeginAuthSessionResult begin = SteamGameServer.BeginAuthSession(ticket, ticket.Length, steamId);   // not yet exercised
SteamGameServer.EndAuthSession(steamId);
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
- **Not tested:** a Windows client's ticket checked by the Linux server.

## 5. Tickets: the "ticket ready" callback and naming no recipient

**Not tested** (Steam was signed out). Known so far:
- **How the package asks for a no-recipient ticket:** `SteamUser.GetAuthSessionTicket(byte[], int, out uint, ref SteamNetworkingIdentity)` always passes a non-NULL identity pointer. Valve's header (`isteamuser.h`, SDK 1.65) documents NULL as "no recipient". The spike passes `default(SteamNetworkingIdentity)`, whose `m_eType` is 0 (`k_ESteamNetworkingIdentityType_Invalid`).
- It also has a NULL-pointer fallback, a direct P/Invoke: `SteamAPI_SteamUser_v023()` then `SteamAPI_ISteamUser_GetAuthSessionTicket(self, buf, max, out len, IntPtr.Zero)`.
- If Steam took the default identity as a real recipient, the server would answer `k_EAuthSessionResponseAuthTicketNetworkIdentityFailure` (10). In that case, switch to the NULL form.
- To test the timing, `client --submit-to <server control file>` appends the ticket to the server's command file before the client pumps a single callback (about 30 ms of command-file latency). The client's `GetAuthSessionTicketResponse_t` time and the server's `BeginAuthSession` time then show which came first.

## 6. A second ticket while a session is open

**Not tested.** The plan: client 1's session stays open on one `server` process, client 2 (same account) gets a ticket, and the server `submit`s it. Record `BeginAuthSession` (`k_EBeginAuthSessionResultDuplicateRequest` (2) is expected), then `end` followed by `submit` of ticket 2, and any callback for session 1.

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

**Not tested.** The plan, per the controller's ruling:
- Cancel the ticket on the client (`cancel <handle>`) with the server's session open. Then, with a fresh session, let the client process exit (`Stop-Process`, and separately `exit` with `SteamAPI.Shutdown`).
- Record which `ValidateAuthTicketResponse_t` arrives and the time between the client's action and the server's callback (both logs carry UTC times).
- Quitting the owner's Steam client is left to manual row S5.

## 9. An account that has never run Spacewar

**Not answered.** This is exactly what happened on the account's first App ID 480 start:
1. Before the run there was no `HKCU\Software\Valve\Steam\Apps\480` key, which fits "never ran Spacewar".
2. 23:32:40Z: `client` started, the first ever App ID 480 start for this account on this PC. The owner's Steam client had been signed out by Steam since 23:05:57Z (`'Request revoked'`, no auto-reconnect), which I found only after the client started.
3. 23:32:41.010Z `SteamAPI.InitEx` OK. At 23:32:41.023Z: `BLoggedOn=False`, `BIsSubscribed=True`, `BIsSubscribedApp(480)=True`. **The client's license data already lists App ID 480 for this account, before Spacewar ever ran and with no Steam connection.** So "never ran Spacewar" may not mean "no 480 license".
4. 23:32:41.050Z: ticket 1 (default identity) came back with handle 0 and length 0. 23:34:01.315Z: ticket 2 (NULL identity) also came back with handle 0 and length 0. No callback arrived. **No ticket was issued, and nothing was submitted to any game server.** The corrupted-ticket and genuine-ticket checks never happened.
5. 23:34:04.320Z: `SteamAPI.Shutdown`, exit 0. The process ran for 84 s, signed out the whole time. Nothing crashed.
6. Later, without the owner's account (game server only, anonymous): a Windows `server` (23:34:26–23:35:34Z) and a WSL `server` (23:37:12–23:37:42Z).

**What this does to item 9:**
- Steam's servers have never seen a ticket from this account for App ID 480, so the first online run is still the first ticket check. Run it exactly as briefed: corrupted copy first, then the genuine ticket.
- The one caveat: an App ID 480 process did run once while the client was signed out. Steam may report that offline session (for example as playtime) when the owner signs back in. Step 3's licence fact (`BIsSubscribedApp(480)=True` before anything ran) is already recorded.
- Whether the next run still counts as the clean check of item 9 is the owner's call.

## Other findings for later tasks

- **The game side must treat "signed out" as its own failure:**
  - `SteamAPI.InitEx` succeeds while the Steam client is running but signed out.
  - `GetAuthSessionTicket` then returns 0 at once, with no callback.
  - Check `SteamUser.BLoggedOn()` before asking for a ticket, and treat a zero handle as a typed failure.
- **`InitEx`'s out message** is meaningful only when the result isn't OK (on Linux it was garbage on success).
- **Pack size** is still to check: `ValidateAuthTicketResponse_t.m_OwnerSteamID` should equal `m_SteamID` for a non-family-shared account (see item 1).
- **Don't ship the package's natives by accident:** without `ExcludeAssets="native"` they land in `runtimes/<rid>/native/` and are listed in deps.json. They're byte-identical to the SDK 1.65 files today. To control the source (the spec's constraint), exclude them and copy from `PRECISION_ARENA_STEAMWORKS`, as Task 4's targets file plans to.

## What's left, once the owner signs Steam back in

All of it uses the same spike, already built: `bin/Debug/net10.0` with `steam_api64.dll` copied, and `bin/publish/linux-x64` with `libsteam_api.so` copied. Before starting, check that `connection_log.txt` ends in `[Logged On, ...] RecvMsgClientLogOnResponse() : ... 'OK'`.

1. Item 9 and item 3:
   1. Start `client --control <abs>\client1.ctl`. Check `BLoggedOn=True` and a non-zero handle.
   2. Start `server --control <abs>\server.ctl` and wait for `SteamServersConnected_t`.
   3. Run `SteamCheck flip <hex>` and `submit` the flipped copy for `<owner>`. Record `BeginAuthSession` and any callback. `end <owner>` only if the begin returned OK.
   4. `submit` the genuine ticket. Record the exact `ValidateAuthTicketResponse_t`, and check `ownerSteamId`.
   5. If the answer is `AuthTicketInvalidAlreadyUsed`, take `ticket` again in the same client and submit that.
   6. If it's `NetworkIdentityFailure`, switch to `ticket null`.
2. Item 9's Steam ID check: take a fresh ticket and `submit` it under a different Steam ID; the begin should be refused.
3. Item 6: start client 2, `submit` its ticket while session 1 is open, then `end` and `submit` again.
4. Item 8: `cancel` in client 2 and time the callback. Then take a fresh session on client 1, `Stop-Process` it, and time the callback. Wait up to 10 minutes each.
5. Item 5: with no open session, `client --submit-to <abs>\server.ctl`. Compare the server's `BeginAuthSession` time with the client's `GetAuthSessionTicketResponse_t` time, and repeat three times.
6. Item 4: start the WSL `server` as above and `submit` a ticket from a Windows `client`. OK is expected.

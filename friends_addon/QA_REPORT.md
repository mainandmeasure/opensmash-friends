# OpenSmash Friends 3.7.0 local checks, 2026-12-24

One PC, no game of the player's running, no window over anything. The whole foundation test runs on these very files before a release is made (`owner\release.ps1` refuses otherwise).

- Two hidden, muted copies of the real 13.0.5 game: Join in the drop-down led one into the other's arena; Invite opened an arena and the other came in; a match ran on both with clocks 0.02 to 0.04 s apart.
- Invite and Join from start to finish (reported broken in 3.6.1: an invite without a running private lobby was only a chat line there, without a button). The real launcher and Friends app, hidden, with a stand-in friend: Join with the launcher closed, with it open, with the game open and still starting; Invite with no game and with one at its menu; Decline. Each with one press. Two real games started with those same settings met in the arena with no press in the game. An independent review (Codex) found ten points; eight led to changes, all tests repeated. Left as they are: a second press replaces the first, and a friend on 3.6.1 sees the invite as a message only.
- One hidden game: the drop-down in the main menu, a submenu and an arena; friends, recents, inbox, chat, settings, invite; writing with the game's keyboard (answered by the test); nothing pressed there reached the menu behind it.
- OpenSmash's own update on a copy: to the new one, back by hand, and a deliberately bad one that was taken back by itself. The saves were the same afterwards.
- Setup on a fresh folder, with a launcher that was rewritten, one that does not compile, and damaged files.
- Suites: starts 71, clipboard 135, talk 96, Discord 80, reports 48, tune, sounds 27, group 21, bug reports 9, Mario Kart 61, cups, all cards and launcher pages.
- The Steam suite failed now and then: it locked a file its own stand-in tool writes, and looked at the window before the window was told. Both are repaired; what friends were told was right each time.

Not verified: two separate PCs; the drop-down with a real controller and by eye while playing; the browser sign-in and sign-out with a real account; a friend request, Steam approval, voice and Discord between real people; Steam's real shortcut list; Discord's Mute button in this version; a public arena on the official servers; more than two in an arena.

# OpenSmash Friends 3.4 local checks, 2026-12-23

- Main suite passed 118 checks with a stand-in game. The launcher was open, so the tray-exit check was skipped.
- A hidden, muted game with a synthetic host profile and a loopback friend displayed Hang Out. Mute persisted, unmute asked for confirmation, and Listen Through showed Player 2 after selection. The peer received Wave and Great Teammate. The harness closed the test process after the checks.
- Cards passed 186 checks. Group voice passed 19 simulated checks, including stereo direction and KO fallback for spectators.
- Two-PC play, real headsets and live Discord still need verification.

# OpenSmash Friends 3.3.0 QA record

Local Windows testing on 2026-12-23, with no game of the player's running.

- All suites passed: main 115, clipboard variant 131, start-up and voice 62, news 35, reports 48, group 15, cards 32, talk 91, tune 44, update 34, update signing 37, Steam 60 and 47, setup 33 and 7 failure checks, update builds 10 and 5 failure checks, interrupted updates 10. After the run one small change (the restart card for an invite that opens a lobby) was built and the card tests repeated.
- Independent review (Codex): one finding, fixed; then READY.
- The on-screen keyboard and friends list were looked at as test pictures.
- Not verified: the new controls and the restart card with a real controller on a real screen.

# OpenSmash Friends 3.2.0 QA record

Local Windows testing on 2026-12-23, with no game of the player's running. Suites overlap; counts are successful checks within a run.

- Main 115, clipboard variant 131, news 35, reports 48, group 15, cards 32, talk 91, tune 44, update 34, update signing 37, Steam 60 and 47 (PowerShell), setup 33 and 7 failure checks, update builds 10 and 5 failure checks, interrupted updates 10, start-up and voice 62. No failures in the final runs.
- Route mod tests and the launcher patcher tests (12) passed.
- A hidden, muted run of the real 13.0.5 game on a copy of a save loaded the route mod (`near`), created both shared-memory blocks and did not crash.
- Independent review (Codex): several rounds; the last answered READY. Accepted as they are: the milliseconds in which an ENTER or F10 just after a window switch can be taken, and opening the panel by hand in a game without the route's shared memory.
- Not verified: the panel on a real screen with a controller, voice between two PCs in arenas and near blast zones, dragging the launcher window with Windows Snap.

# OpenSmash Friends 3.1.0 QA record

Local Windows testing on 2026-12-23. The counts below refer to successful checks within each run. Suites overlap. Earlier failures were investigated and superseded by the indicated reruns.

## Friends and launcher baseline

Before adding stereo group audio, the main suite passed 113 checks. The clipboard variant passed 128 and skipped the tray-close check while the launcher was open. That check passed in the main run. Steam and modded-lobby recovery passed 61 checks with the launcher closed. The Steam script passed 47 after it was changed to refuse folders in the executable backup paths. Launch and close tests passed 49 and 17. Other passing checks included setup tuning (44), manual updates (34), patcher (12), private lobby (7), reports (48), sounds (24) and the mock release process (22). These tests used temporary copies and stand-ins.

## Voice candidate and update tests

- Calls, networking, audio and proximity defaults passed 86 checks. Simulated group audio passed 15. A focused Astra review found that duplicate fighter slots could let queued audio through a KO. A regression test failed before the fix and passed after it, including leave and rejoin. Three local UDP participants covered joining, muting, hearing others during a KO, respawning and leaving.
- Cards passed 33 checks and pictures passed eight. The layout test rendered multiple sizes. Physical microphone, speaker selection and stereo perception still need human confirmation.
- Two long loopback rehearsals passed 56 checks for two current peers and 47 for a current peer and 3.0.1. They used isolated stand-ins. Under deliberately corrupted traffic the old client displayed three damaged chat messages and two current clients displayed none.
- Setup passed 33 normal and seven failure checks. Its failure fixture omitted the report script. After adding the script to the fixture, a focused check verified that the real Install.cmd wrote a report and exited with code 1 when given a simulated failed build.
- Update discovery and validation passed 37 checks. Update builds passed ten normal and five failure checks. All ten interruption and recovery checks passed.
- The first hidden 13.0.5 game benchmark showed a one-frame KO followed by 61 standby frames before respawn. The corrected route covers both states. The route suite passed 69 checks including standby, rebirth and final stock. A second real-game benchmark showed two KOs. Each set the KO mask for 21 consecutive samples (about one second) and cleared it on respawn. This checks telemetry. The end-to-end audio tests used simulated voices.

## Astra high follow-up

The follow-up addressed two findings. Lobby mute now updates microphone capture synchronously and retains the send gate until capture has handled the mute transition. The game log reader clears old slot and stock data on disconnect and room join. The regression verifies a same-process rejoin with a different slot.

## Release worktree follow-up

Starting at `ce51c515cb29e7584355b11afa4d688d3686de1b`, the stand-in private host reproduced three failures. Receiving MUTE twice unmuted the microphone. A delayed JOIN after LEAVE reopened voice. Restarting Friends recovered the running host but lost its JOIN control. The page now sends distinct MUTE and UNMUTE commands. LEAVE retires the old control ID, and a verified host recovered after restart offers a fresh JOIN with its microphone off.

A two-fighter OSN2 fixture also reproduced a direct-call dropout when the local slot was unknown. The distance fallback treated fighter two as the remote speaker and silenced the call when that fighter was knocked out. It now keeps the call audible when either fighter is knocked out and still fades two positioned, living fighters by distance.

Release builds of the companion, tests, cards and stand-in game succeeded. The repaired worktree passed 12 `starts voice` checks on a separate test desktop, 15 `group` checks, 91 `talk` checks and 33 cards checks. Disconnect and room join each cleared old fighter and stock metadata. A separate synthetic tone probe exercised the command, companion and capture object without a UI timer. At command return both mute flags and the input buffer discard were set. The capture emitted silence and resumed on explicit UNMUTE. Physical audio and separate-PC play remain for the smoke test.

## Before publication

Use SMOKE_TEST.md with consenting players on separate PCs for private direct calls, teams and free-for-all. Verify player-to-fighter assignment, group reachability over real networks, panning, stock exhaustion while other fighters keep playing, next-match recovery, push-to-talk and manual mute. Unknown or stale game data can limit these features. Review the exact signed package before installing or publishing.

---

## Historical evidence from earlier versions

The following notes refer to the earlier builds and retain their original context.

## Round 6: what was wrong, what is done, how it is tested
| # | Fix | Test |
|---|---|---|
| 1 | A waiting `config\discord_join.txt` stops a private join, with the reason, right before the start. The file and the netcode are untouched. Hosting is not affected: the game reads the file only when it joins. | starts |
| 2 | `route.c` is new: it reads each menu's state before each press, presses nothing it cannot verify, limits presses and time, and ends at B from the first reading. | route |
| 3 | `OSF_ROUTE` and `SSBU_MODS` leave the environment first of all, also when nothing is hooked: a restart from the settings walks nothing. | route, starts |
| 4 | A room is entered only for a private invite, alone in the list, with the host's address, seen the same twice and at most 6 s old. A failed scan or retry clears it. Otherwise the player picks. | route |
| 5 | Started, invite used and recent player only after the `ssbu.exe` of this very start was seen and stayed for a second (limit 60 s). Late and failed starts are tested. | starts |
| 6 | CLOSE + REHOST closes only the identified game (process, start time, file), checked again after the question. Found on the way: Windows can name an overlay window as a game's main window, so the close request missed the game. It now goes to the game's own windows. | starts close |
| 7 | Pipe roles: a second start gets the folder and "free", nothing else; commands from anyone but this folder's launcher end the connection. | starts |
| 8 | One end, to the second, for direct and copied invites, JOIN LOBBY and REJOIN. An ended lobby's secret leaves the list and its backup. | companion, starts |
| 9 | A friend changed, removed or blocked during a start or a question gets nothing; an address shared by two blocked players is free only when both are unblocked. | companion, starts |
| 10 | One lock for the callbacks, ending twice is ending once, both "off" results checked and logged. The game keeps its hook wrapper: the callbacks are off, not removed. | route |
| 11 | Only for the 13.0.5 code and menu layout; no walk when another DLL is in its folder or it was changed; built later when the compiler was missing at first. | route, starts, setup |
| 12 | A new card takes the lowest free place. | cards |
| 13 | Rollback evidence starts empty at each start and only counts from a log of the confirmed game. | starts close, starts |

## Round 7: what was wrong, what is done, how it is tested
| # | Fix | Test |
|---|---|---|
| 1 | The title screen gets ZR instead of A: it goes on with it in the real game. A dialog over it cannot be seen from outside; the game's dialogs are answered with A, so ZR should do nothing there (no such dialog came up in the real game to try it on). The screen is read again in the same controller reading that gets a press. | route: a dialog over the title, and one coming up at each single moment of the walk |
| 2 | The first friend shown is really chosen. A button's or row's id holds whom it was drawn for, so a list that changes between press and release does nothing; the address shown goes along and is compared. Steam friends are told apart by their Steam id. | cards (page part), starts |
| 3 | CLOSE + REHOST asks and checks everything first (launcher that can host, update, netplay, router, rollback, private / public) and closes the running lobby last. After a public lobby it waits until the launcher is free. | starts close |
| 4 | The launcher names the process of the public game it started. No answer or none started: no public lobby, and no other game is taken for it. | starts (part public) |
| 5 | The update marker, the launcher and private / public are checked again right before every start; the netplay check holds for private hosting and joining only (a public lobby is the launcher's own start, which Friends does not judge). | starts, starts close |
| 6 | After the game was confirmed, the friend and the invite's end are checked again before anything is kept for REJOIN. | starts |
| 7 | Five minutes in all from the first reading, whatever the screen. | route |
| 8 | All of the walk's state is read under the lock, the time too; a scan begun before a join was tried is thrown away. | route (the scan). Two overlapping controller readings cannot be made in the test: by reading the code only |
| 9 | Two scans in a row count only when the first is at most 6 s older. | route |
| 10 | Discord's Join is reckoned in whole seconds, the 900th included, as the game does. | starts: 899, 900, 901 |
| 11 | The game's log is read when it ends, and counts only when written between its start and its end. (Made exact in round 8, no. 8.) | starts (part proof) |
| 12 | Nothing that came together with a command that ends the line is carried out. | starts |
| 13 | A card comes only when it fits on the screen whole; else a tray notification. | cards |
| 14 | The documents, as listed by the review. The walk checks the code at six places instead of two. | - |

Found on the way: in the first moments of a process Windows does not say which file it is. The engine then took a game it was looking for as another one; now it looks again.

## Round 8: what was wrong, what is done, how it is tested
| # | Fix | Test |
|---|---|---|
| 1 | The hosting game's process (id, start time, file) is saved with the lobby. After a new start of Friends only that very process is the lobby; the address file alone no longer proves it. | starts close: a second game of the same folder, Friends started anew |
| 2 | ENTER is for the row as it was last drawn, address included. A row shown without an address says so along with the press. | cards |
| 3 | Any other open game stops CLOSE + REHOST before it closes something, and is looked for again right before the closing. | starts close: both games stay |
| 4 | During a scan nothing is moved or pressed in the list; two scans at once say nothing. (For the host, and for either order of ending, only since round 9.) | route: the list changes and the controller is read while a scan runs |
| 5 | HOST AGAIN and REJOIN say what was shown (private, public, rejoin); the engine does nothing when that is no longer so. | cards, starts |
| 6 | A copied address of a saved friend: the friend and the address are looked at again before the start and after it. | starts |
| 7 | The page is drawn from one view. | cards: the view changes at every look at it |
| 8 | The log counts only when last written after the start of the confirmed game and before the end of the cmd.exe that held it open; the time is taken from the file that was read. | starts (part proof), with Windows' word of the end made 1.5 s late |
| 9 | `menus` ends after a minute when the Rooms List does not come. | route |
| 10 | An invite's end is its end, not a minute before. | starts |
| 11 | An invite is repeated only while its lobby runs and it has not ended. | starts |
| 12 | The smoke test's steps 3e, 5 and 6 put things back and expect what happens. | - |

## Round 9: what was wrong, what is done, how it is tested
| # | Fix | Test |
|---|---|---|
| 1 | Scans that overlap say nothing, whichever ends last; two whole ones after them are needed. | route: both orders, the second one with a thread of its own |
| 2 | The host too presses nothing in the list while a scan runs. | route: from both rows |
| 3 | A chosen friend who is not on the screen has no buttons and no ENTER. When the list is sorted anew the page goes along with him. | cards, with ten friends |
| 4 | BLOCK on a recent player blocks the address shown there and the friend entry's. | starts |
| 5 | Rollback is looked at again right before a start, and before a lobby is closed for the next one: turned off meanwhile, nothing is started. | starts |
| 6 | A companion started during a lobby also knows it again after a restart from the game's settings. | starts close |
| 7 | An ended lobby's secret goes after some seconds, also when another game still runs. | starts close |
| 8 | Another lobby in the place of one kept for REJOIN: its secret leaves the backup too. | starts |
| 9 | An edit of a friend who was removed or blocked meanwhile is not saved. A blocked name is added again only after UNBLOCK. | starts |
| 10 | A scan callback that could not be turned off only calls the game's function. | route |
| 11 | The test of finding 6 of round 8 compares the saved recent player itself. | starts |
| 12 | No. 5 of round 7 said the netplay check holds for public starts: corrected. | - |

## Real game (two hidden copies on one PC, copies of a save)
| Checked | Result |
|---|---|
| Menu walk before round 6: title to both players in the room | 5 of 5 pairs overall, 4 of them with the final steps (3 with the host first, 2 with the friend waiting 20 s) |
| Title screen | without a press it stays (2 copies); ZR takes it on |
| The menu walk as in this ZIP | 2 of 2 pairs in the same room (1 with the host first, 1 with the friend waiting 20 s) |
| The menu walk of round 9 (it waited during a scan only when joining) | 2 of 2 pairs in the same room (1 with the host first, 1 with the friend waiting 20 s) |
| The menu walk of round 8 (the same presses; waiting during a scan came after it) | 2 of 2 pairs in the same room (1 with the host first, 1 with the friend waiting 20 s) |
| The menu walk of round 7 (A on the title screen, else the same way) | 4 of 4 pairs in the same room (3 with the host first, 1 with the friend waiting 20 s). Alone: `menus` ends in the Rooms List; a friend with no host's room presses nothing in the list; the player's B ends it when held from the start, before the title screen, and in the main menu |

Few runs, one PC, one save, English. A slower PC, other languages and a save with first-time messages are not tested. A step that does not come about ends the walk and the player goes on by hand.

## The crash on the title screen (open)
Seen twice on 2026-12-21, both times in hidden test copies with an add-in DLL loaded, both at the same place: 0xc0000005 reading address 0x28, `ssbu_game.dll+0x27ee53`, stack `main+0x314e820`, `main+0x36f5720`, `main+0x36f3ab0`.
- 17:31, an early run of the menu walk (guest thread 46; thread 47 was in `main+0x36f26f0`; the minidump was empty).
- 18:41, an exploring build of the add-in that is not in this ZIP, with three copies at once: the PC was overloaded and each copy started very slowly.

That is the title film's sound code, where `runtime/hle_movie.c` describes and guards a race. Both reports are kept in the OpenSmash folder (`reports\`).

Comparison, two copies at once, 20 pairs (40 copies) for each group, taken in turn, the first 32 s of the game with the title screen in it:
| Group | Crashes |
|---|---|
| no DLL | 0 of 40 |
| DLL without a route | 0 of 40 |
| callbacks that only look (`watch`) | 0 of 40 |
| the whole walk, as of round 7 | 0 of 40 |
| no DLL, the same presses by a timetable | 0 of 40 |

A second comparison, each copy held to 2 logical processors, was stopped early when the walk changed: no DLL 0 of 14, the whole walk 0 of 12.

So it is rare, in every group, and the groups cannot be told apart. The cause is not proven: the add-in is neither shown to cause it nor cleared of it.

## What the game is started with
| | removed first | set as host | set to join |
|---|---|---|---|
| .bat files | 6 variables | HOST, PORT, ROOM, NAME | RELAY, ROOM, NAME |
| Friends | the same 6, 6 more test or bind settings, `OSF_ROUTE` | the same, `NET_LAN=0`, `NET_LOG=1` | the same |
| with the walk into the room | - | also `SSBU_MODS`, `OSF_ROUTE` | also `SSBU_MODS`, `OSF_ROUTE` |

Same command, folder and priority. Both ways were run side by side and gave the game the environment above. The equality holds when none of the 6 extra variables is set on the PC: Friends clears them, the .bat files do not.
Whether the connection is as good as with the .bat files over the internet is **not measured**, and does not follow from this: part B of `SMOKE_TEST.md` is for that.

## Added after round 10: the Steam entry
`Install.cmd` runs `steam.ps1 -Ask`: it adds "Super Smash Bros Ultimate" to the player's Steam library with icon and banner. `companion\SteamShow.cs` opens that entry when the launcher or a game of Friends starts, so Steam shows the player as playing. `Restore.cmd` takes it away.
Seen on one PC with real Steam and an entry set up by hand before: the status comes on from Steam and from the desktop shortcut, stays while only the game runs, and ends after both are closed; Friends in the notification area does not keep it on.
**Unverified:** closing, changing and opening the real Steam (tested with a stand-in only); the entry on another PC; the status after JOIN on a real invite with the launcher closed; what the player's friends see.

## Round 11 (the Steam entry): what was wrong, what is done
All tested by `tests\test_steam.ps1` on made-up Steam folders.
| # | Fix |
|---|---|
| 1 | The new list is written aside, read back and swapped in whole; the one before comes back when that fails. |
| 2 | Only entries that this setup made itself (`steam-made.txt`) are ever taken away. |
| 3 | The list is read and the plan made again after Steam has closed, right before the writing. |
| 4 | A moved folder: the entry gets the new path and keeps all else. |
| 5 | The parser takes the known kinds of fields only, needs `appid`, and leaves any other list alone. |
| 6 | A game that was started during the question stops the change. |
| 7 | An automatic status request opens and fronts nothing. |
| 8 | Restore says so, with an error code, when the Steam entry could not be taken away. |
| 9 | A status that was held back is tried again. |
| 10 | Each Steam account has its own entry and line. |
| 11 | A helper that does not build leaves the one before in place. |

## New in version 3
| Part | Tested here | Unverified |
|---|---|---|
| Away (Zzz) after 5 minutes or when locked | by messages between two made-up friends | two real PCs |
| Router: both ports, UPnP and NAT-PMP | a stand-in router: open, renew, another device's port, a rule by hand, no end, shared address; one real router (UPnP): opened, renewed, closed again | other routers; NAT-PMP on a real one |
| Messages, calls, sound packets | two made-up friends on one PC, broken and repeated packets included | between two homes |
| Microphone and speakers | not at all: the tests use a tone and hear nothing | everything: loudness, echo without a headset, the threshold below which nothing is sent, unplugging a headset |
| Messages over the game | drawn on a hidden desktop | over the running game: focus, controller, stutter, and whether the game sees none of the typed keys |
| Windows notifications | see the results above | a press on their buttons on another PC |
| Addresses by themselves (`Meet.cs`) | companion suite: request, NO, blocked name, a guest without the secret, a wrong, moved, repeated and older proof | a real change of address |
| `Install.cmd` over an older version from any folder | `tests\test_update.ps1` | on another PC |

Known: messages and voice are not encrypted; whoever can answer from a friend's address is taken for that friend.

Also new, asked for by the owner after round 11:
| Part | Tested here | Unverified |
|---|---|---|
| Profile pictures (the fighter played most, or one's own) | companion suite, cards | between two homes |
| Steam names, ADD ON STEAM, Steam friends added by themselves | made-up Steam files, five made-up friends, one real companion | three real PCs; Steam's own page for the account |
| Modded fighters (HewDraw Remix through the launcher's own tool) | a stand-in for `os_mods.py`: download asked, build, on and off, a failure | a real start with it and with the menu walk; a match |
| BEST SETUP: netcode settings once after the setup, each by hand, graphics by the PC (`Tune.cs`) | made-up PCs and folders with a real companion, this PC's own card and screen, restore to the byte | whether the advice is right on other cards: it is a rule of thumb by memory, not a measurement; one PC was at hand |
| Updates over the network | see "Round 12 and updates" | a real GitHub release, the notification's buttons on another PC |

A friend's Steam account is what that friend's PC says, not proof.

## Round 12 and updates
Findings on `update.ps1` came first; the network part is built on the repaired script.
| Finding | Fix | Test |
|---|---|---|
| A stopped setup could leave a mix of two versions | undo list, copies beside and renamed, taken back at the next start | `test_ota.ps1 stop`: ended while it copied and while it built; every file compared |
| Files that are not the package's could be replaced or deleted | `files.txt` with SHA-256; only listed and unchanged files go; the player's changed ones are kept in `yours\` | `test_update.ps1`, `test_ota.ps1 good` |
| `Install.cmd` ended wrongly when the desktop shortcut failed | the shortcut is no reason to stop | `test_update.ps1` |
| The earlier report counted suites as run on version 3 that were not | the table above | - |
| Found on the way: the setup's last step failed in a folder with a space in its name | called without cmd's quoting | `test_update.ps1`, in such a folder |
| Found on the way: a friend's code with a Steam account in it was read without the account | the right part of it is read | Steam suite |

| Asked for | Test |
|---|---|
| Successful update | `test_ota.ps1 good`: built, the new companion runs, one of them |
| Does not build, does not start, hangs | `test_ota.ps1 bad`: every file as before, the version before runs |
| Interrupted, power loss | `test_ota.ps1 stop`; a download cut off: `Tests.dll ota` |
| Not signed, signed by others, changed after signing, another kind of key | `Tests.dll ota` |
| Damaged, incomplete, too many files, names out of the folder (18 kinds) | `Tests.dll ota` |
| Older or same version | both |
| No network, nothing published, a release that points elsewhere | `Tests.dll ota` |
| Locked file, disk full, two setups at once, an unfinished official update | `test_ota.ps1 stop`, `Tests.dll ota` |
| A game, a lobby, a call; a game that starts in the middle of a download or build | both |
| Friends, settings, own files, the official exe | `test_ota.ps1 good` |

The two parts are joined only by `update.ps1 -Auto`: the download is tested with a stand-in for that script, and the script with a package that was not downloaded. No update has gone the whole way from a real GitHub release.
A power cut is played by killing the process, which does not test what a disk had not written yet.

| Measured on this PC | |
|---|---|
| Looking for an update (GitHub, a small file of another project, 3 times) | 0.25 to 0.47 s, once a day |
| Download | 4.6 MB (3.8 MB of it is the Steam banner) |
| Installation, from the start of `update.ps1` to the new companion running | 11 s; 6 s when only a text changed; 2 s back to the version before |
| A version that hangs at its start | 54 s until the one before runs again |
| Friends in the background, ten friends, nobody online, 35 s | 0.36 % of one core, 17 MB of its own memory (68 MB working set). Updates have no program or timer thread of their own |

## Round 13
The setup's findings (locks, exit codes, files.txt, `yours`, Restore, the Steam entry and the release script) and the companion's, by subject. "Read" means: seen in the code only, no test plays it.

| Subject | Fix | Test |
|---|---|---|
| A setup beside another, or after one that was stopped | one lock from the first file through the build; what cannot be taken back stops with exit code 7 and nothing is built | setup good, `test_ota.ps1 stop` |
| A stray source file got into the build | only what `files.txt` names is built | setup good |
| A build that never ends | ended after 10 minutes (the test: 1 s), the companion before stays | setup good |
| The player's changed files | kept in `yours\<version>-<id>`, also those changed after an update that is taken back | `test_ota.ps1 good` |
| Install.cmd said it worked when it had not | an exit code of its own for a version that was not put in place | setup good |
| Two Steam entries with one number; power lost between the note and the list; Restore cannot write; the helper cannot be replaced | nothing changed, put in once, still known as ours, the one before stays | `test_steam.ps1` |
| The 20 s and 3 minutes around Steam's status | - | read |
| A release made again over itself; a file that is not in the repository; a key that players do not trust | refused | `test_release.ps1` |
| 9, 10: the Steam list | it does go out as account numbers, which the guide now says. Only after a yes to that, and only to a friend whose account the player confirmed. An account that a PC names changes nothing before that | steam |
| 11: the note to a lobby's host | bound to the game, the invite's end and the friend; looked at again before each packet | steam (told after the players met, not before); the end, a removal in between: read |
| 12: ports opened without an end | bound to the router's UDN, this PC's address and a name of their own; unreadable notes open nothing | talk |
| 37: NAT-PMP | the inner port and the granted time are checked | talk (the answer); the renewal: read |
| 13, 14: fighters | every start sets them, one that comes to nothing puts them back, an unreadable list stops it | steam |
| 15: ANSWER in the launcher | an operation of its own | read: a taken call would open the real microphone |
| 21, 23: updates | the release is asked about again right before it goes in; the notification is for one package | ota |
| 22: `result.txt` | looked for until it is there | ota |
| 29, 30, 31: Steam's list after a change of account; NO and removals; one check before every packet | done as asked | an account change: read; the others: steam, companion |
| 32: questions | an id, bound to entry, address, key and account | steam, companion |
| 33: another folder's launcher | not while a call, an update or the mods are busy | read |
| 34, 35: microphone | Windows' answers are checked; what it does not release is kept and tried again | read: no real microphone is opened in a test |
| 36: chat with somebody who was removed or blocked | the window and the line over the game close | read |
| 38 | the limit is 100 packets in 10 s for a saved address, 40 for all others together | the guide |
| Unconfirmed addresses | give no key, name or introduction, hear only `idle`; every way to call, write, invite or join asks first | steam |

## Round 14
All 54 findings, by subject. Followed: all but 17 (in the one-line files only `#` begins a comment for the game: `runtime/hle_settings.c`) and the wish in 10 to write files with lone CR line ends: such a file is refused, like UTF-16 and a setting that stands twice. "Read" means: seen in the code only.

| Subject | Fix | Test |
|---|---|---|
| 1-14, 16-28 BEST SETUP | files are read as the game reads them; only the value changes; one record for each setting, written before the setting; a press does what the page showed or nothing; one automatic setup for each OpenSmash folder, never tried twice, never over a choice made meanwhile; Restore touches the first line only and nothing that stands twice | tune |
| 15 | taking the Steam entry away: only entries that start this folder's Friends | steam entry |
| 29-37 | an address that only a friend's PC gave: no lobby question to it, nothing from it is shown or answered before "is it really them?"; the consent is for one Steam account, checked again before each packet; a friend code's account is a claim; every "no" is remembered | steam, talk |
| 32, an account switched in the middle of sending | looked at before each packet | read |
| 38 | a forgotten friend is not the one a reply goes to | talk |
| 39-43, 47 | the way back is finished after a stop; files made again go to `yours`; what was missing is missing again; one lock in place too; other folders' launchers do not count; the result is told after the build | update, ota stop |
| 44-46, 48 | the build's stamp covers every source; LATER and the switch count until the last moment; a result is for one folder; a failed launch is an error | ota, setup, update |
| 49-51 | an unreadable mod list stops the start; mods are made ready before a lobby is closed; the fighters are put back until it works | steam |
| 52-53 | port renewal by half of what was granted, also during a game; entries carry this installation's number, others stay | talk |
| 54 | only what the microphone recorded is sent | read; the copying alone was tried with short, full and empty blocks |

A first look at the settings part (round 15a) named nine more. Followed: a half-written graphics file and one with a setting twice are left alone; a launcher that has not reported yet counts as busy for every write; what the player or another program changed meanwhile stays; a CR at the very end is refused; another card in display.ini is looked up anew. Not followed: 7 (the game itself takes the first card whose name contains the setting, fastest first: `runtime/gpu_d3d11.c`, `pick_adapter`) and 9 (records in plain text: no version that wrote them was ever given out or installed). `low_latency` is neither suggested nor changed.

## Round 15
| # | Fix | Test |
|---|---|---|
| A1 | ADD FRIEND takes the account that somebody names as their word only; whether it is theirs is asked when their PC says it | steam |
| A2 | the answer to the AUTO-ADD question carries the account it was asked for; for another one it does nothing | steam |
| A3 | the list is read again before it goes out when Steam has written it since, and a sending under way stops | read |
| A4 | the list goes only to a PC that names the confirmed account since it is online; another account there ends it | steam |
| A5 | `steam.txt` loses only lines of entries that start this folder's Friends | steam entry |
| A6 | a desktop shortcut of another folder stays, ours gets a number; Restore deletes only links into its folder | update |
| A7 | LATER, a way back and failed tries are kept for each add-on folder | ota |
| A8 | `steam://` is opened only while the entry still starts OpenSmash-Steam | talk (reading the list); the opening: read |
| B1-B7 | an old question saves nothing; names compared without case; one lock to the end of a setup, and Restore waits for it; the launcher's own folder decides; the result after the build; a start that opens nothing is an error | steam, update |
| B9-B11, B13, B15-B17 | the fighters' return is written down; ports are renewed by what the router says; shortened names are recognised; a setting is written only over what was seen; no start while mods are prepared | talk, tune; B9, B11, B17: read |

Not followed: B2 (51 different accounts refused for one friend), B8 (the lobby is closed with the player's yes before an update of the mods is loaded, because its game uses those files), B12 (both folders share one Friends, one list of ports and one companion for a Windows user: taking over is meant), B14 (the first setup runs only while no game runs; a file that a crash cut off is left alone, USE BEST remains).

## Round 16
| # | Fix | Test |
|---|---|---|
| A4 | who is signed in to Steam is looked at before every `who`, not only before the list: another account is named at once, the one before never again | steam (the account changes while Friends runs) |
| A6 | the setup takes no other shortcut's place, also not one whose folder is not there now | update |
| new A | Restore deletes only a shortcut that is exactly as the setup makes it: name, program and arguments | update |
| B1 | a list that could not be read whole does not count as the list of now | read |
| B2 | an entry the player pointed elsewhere keeps its line in `steam.txt` | read |

Not followed: B3 (the player pointed their entry at another OpenSmash-Steam.exe: that is what they want started), B4 (heals at the next time one of the two is online anew; answering at once would let two PCs answer each other without end), B5 (milliseconds between the comparison and the rename; the game's files know no lock).

## Round 17
No finding of the first kind left. Three small ones stay: a registry that cannot be read counts as "Steam is closed"; a Steam list that cannot be read again while the entry is taken away can cost that account its line in `steam.txt` (the next start of the setup writes it); a second shortcut of the very same content and a number in its name goes with Restore.
After it one old check was brought up to date (another name from the same address takes the place of the first question, round 14); nothing else but this report changed.

## Known from round 10, not fixed (none needed before the two-PC test)
1. A direct invite uses the saved room code; when the host's router gives the game another port, only the copied invite has the new one.
2. `online_rollback.txt` with a comment line above `off` is not recognised as off.
3. The invite card looks at where a press ends, not at where it began.
4. A second invite within 60 s after an accepted one says that the friend already has it.
5. The first controller reading of an unexpected fight can still be held back.
6. BLOCK on a recent player without an address does not compare it.
7. `SSBU_NET_LOG` set on the PC is cleared by Friends and not by the .bat files.

## Official files
The official sources are never written. `OpenSmash.exe` is written in two cases only, each time with an official build: a launcher that an add-on before 2.0 put there is replaced, and a missing or empty one is put back from the copy such an add-on kept. Without that copy the setup says that it is missing and stops.

## Unverified (needs two PCs or a real event)
Part A and B of `SMOKE_TEST.md`: latency, rollback and FPS against the .bat files; invites, green dot and the walk over two routers; JOIN on a real invite; the player's B in the real menus at each stage; a restart from the game's real settings menu; CLOSE + REHOST with the real game; Ctrl+Alt+J; a real public lobby; Steam and Discord buttons; Install.cmd on another PC; a real OpenSmash update.

## Limits
- A launcher or netplay rewrite can still need a manual fix: the tab then goes to its own window until `patcher\` is adapted, and an "incompatible" netplay stays off until `core\Compat.cs` and `GameStart.cs` are.
- The walk is for the code of 13.0.5: it compares 16 bytes at six places and hooks nothing when any differs. That is a signature, not a proof of the version; OpenSmash itself starts no other version of the game (`runtime/host.c`). A new version has no walk until its places are found again.
- Friends asks the launcher which public game it started. A launcher version without that part cannot host public lobbies from the tab.
- Room names travel unencrypted; anyone holding an invite can join, also after its end by typing the room name while the lobby still runs; no per-person revocation; a sender is known by address only. Block works in Friends only.
- The pipe keeps programs apart, not a harmful program of the same Windows user.
- Windows may ask once to allow `OpenSmash.Friends.exe` (UDP 39421). Declined: copied invites still work, notifications and green dots do not.
- Public hosting needs the launcher tab.

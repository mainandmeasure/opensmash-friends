Step 1 - BugForm now hides the empty attachment space and has a shorter log notice.
Files: ui/BugForm.cs, tests/cards/{Looks,Program,NativeChecks}.cs, files.txt. Fixed stale native bug command expectation.
Hidden renders in t34/looks at 100, 150, 200 and 350 percent. Looks exit 0 (82 PNGs). Cards 186 passed after correction.
Main twice stopped after 37 passes. Launcher did not show the moved list, then tests/Program.cs:241 indexed the empty list. Remaining checks open.
Step 2 - Reused the staged setup window, Steam script and automatic UPnP/NAT-PMP. Added scoped firewall setup and removal, router status and failure messages.
Files: Install.cmd, setup/window/firewall/update/friends/restore.ps1, ui/FriendsGuide.cs, ui/FriendsPage.cs, tests/test_panel.ps1, files.txt.
Release companion built (3 warnings). Hidden WPF, in-place and separate-folder builds, rollback, Steam after firewall refusal and mock rule checks passed.
Open: actual installation, UAC and Windows rules, Steam, live router and external reachability. No system changes or real game tests.
3a gaps before edits - Lua/C already carry tiles and Y presses. Core and NativeMenu already have quick add, online notices and Hang Out watch.
- Friends lacks a list of hosted arenas with direct play and watch actions.
- A changed host or pending request should not offer a stale arena action.
- Recent player details call outgoing requests friends. Unread counts hide pending status on Friends.
- Steam rows also call pending requests friends. No leaderboard points in the core view to feed GSP.
3a done - Friends > More > Friends' Arenas supports A to play and Y to watch. Rechecks hosts and distinguishes pending requests.
Files: companion/NativeMenu.cs, tests/cards/NativeChecks.cs and Program.cs. GSP unchanged, no points source in FriendsView.
Release build passed. Hidden native checks first 160/161, then 161/161 after clearing a leftover mock join message.
Open: real menu layout, live joins and two-PC behavior.
3b done - GameHud sends match ping, known port status, opponent and active speakers with level bars through route/hud.c's existing sprites.
Files: companion/GameHud.cs, Program.cs, Sound.cs, core/Near.cs, LobbyVoice.cs, VoiceCodec.cs, tests/cards/Program.cs.
Release built. Fixed a test binding flag scope error. Hidden HUD checks 9/9 passed with a synthetic log, samples and shared memory.
Open: game rendering, live ping cadence, peer identification and real audio. No new probes or transport changes.
3c partial - Arena voice rows show a green speaking mic or a crossed local muted mic beside the name. Silence clears the row.
Files: companion/GameHud.cs, Program.cs, core/LobbyVoice.cs, tests/cards/Program.cs and files.txt for all three steps.
Release built (4 warnings). Hidden updated HUD checks 13/13 passed, including 4 arena checks.
Open: real rendering and two PCs. No player-token coordinates or remote mute flag exposed, so placement is a named list and only local mute is shown.
QA 1 done - setup.ps1, update.ps1, tests/test_panel.ps1. Verify startup before keeping a replacement with a saved app. Finish errors return failure.
Hidden -Copy passed 9 checks including failed startup undo and successful marker.
Open - real companion startup and automatic update.
QA 2 done - window.ps1 and tests/test_panel.ps1. Show and check fallback console, cancel unavailable or empty input.
Hidden -Flow passed 3 checks with throwing and empty input stand-ins.
Open - actual WPF failure and console visibility.
QA 3 done - setup/update/window/firewall/restore.ps1 and tests/test_panel.ps1. Keep mutex through firewall, pin SHA256 in window.ps1 and encode the checked copy for elevation.
Hidden -Finish passed 12 checks including decoded elevation after a file swap.
Open - actual UAC and concurrent setup. Refresh the pin whenever firewall.ps1 changes.
QA 4 done - setup.ps1, update.ps1, tests/test_panel.ps1. Check the saved working tab on exit 2 with the automatic update predicate.
Hidden -Tab -Flow passed including restoration of the previous script.
Open - real launcher tab.
QA 5 done - setup.ps1, update.ps1 and tests/test_panel.ps1. Check Stop after build and again before Keep-Before.
Hidden -Copy passed 10 checks including cancellation during startup and rollback.
Open - physical Stop button during a real build.
QA 6 done - companion/NativeMenu.cs, core/Engine.cs, core/Join.cs and tests/cards/NativeChecks.cs. Arena play/watch skip old invites and fallback, confirm the same room twice.
Release built with 4 warnings. Native first failed the old empty-note expectation, then passed 161/161 after updating it.
Open - live peers. The tile has no room identity until the first host response.
QA 7 done - core/Near.cs and tests/cards/Program.cs. Only one direct address match can supply the opponent name. One pass also removes repeated Data.Find calls.
Fixed test variable collisions. Release Cards built and 3/3 hidden peer checks passed.
Open - real match identification.
QA 8 done - restore/firewall/window.ps1 and tests/test_panel.ps1. Removal first checks without writing, then requires explicit YES for -Apply.
Hidden -Rules passed 23 checks including failed, blank, negative and positive consent.
Open - actual restore and UAC.
QA 9 done - firewall.ps1, window.ps1 and tests/test_panel.ps1. Match local UDP ports, lists, inclusive ranges and unrestricted rules.
Hidden -Rules passed 29 checks including adjacent unrelated ports and both range boundaries.
Open - live Windows Firewall policy.
QA 10 done - core/Near.cs and tests/cards/Program.cs. Cache port and unique opponent until the log refreshes, leaving voice on the fast timer.
Release built with 4 warnings. Hidden HUD 15/15 passed, including cache retention, invalidation and speaker levels.
Open - live performance and in-game rendering. Main suite left to owner.

Kart v1 - next33, base c0d51626eca6994e0bc53c8a841eb1079b5ca7c9. Core/Kart.cs, presence, companion cards and FRIENDS settings/list wired.
OSF3 kartcheck/kartstate/kart. A live peer ignoring three probes is inferred old. Silence is noanswer.
Debug builds passed. Tests.dll kart 39/39, Tests.dll talk ALL PASS. Fixtures use their own workspace folder.
Open - actual mod interoperability, visible desktop/Smash cards and mkw.exe launch remain untested. No real game started.

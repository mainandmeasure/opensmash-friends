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

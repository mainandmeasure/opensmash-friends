Step 1 - BugForm now hides the empty attachment space and has a shorter log notice.
Files: ui/BugForm.cs, tests/cards/{Looks,Program,NativeChecks}.cs, files.txt. Fixed stale native bug command expectation.
Hidden renders in t34/looks at 100, 150, 200 and 350 percent. Looks exit 0 (82 PNGs). Cards 186 passed after correction.
Main twice stopped after 37 passes. Launcher did not show the moved list, then tests/Program.cs:241 indexed the empty list. Remaining checks open.
Step 2 - Reused the staged setup window, Steam script and automatic UPnP/NAT-PMP. Added scoped firewall setup and removal, router status and failure messages.
Files: Install.cmd, setup/window/firewall/update/friends/restore.ps1, ui/FriendsGuide.cs, ui/FriendsPage.cs, tests/test_panel.ps1, files.txt.
Release companion built (3 warnings). Hidden WPF, in-place and separate-folder builds, rollback, Steam after firewall refusal and mock rule checks passed.
Open: actual installation, UAC and Windows rules, Steam, live router and external reachability. No system changes or real game tests.

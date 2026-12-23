# OpenSmash Friends 3.1.0 smoke test

Use isolated QA copies with permission for any installation. The group checks need three or more players. Record each PC, game version, audio device, result and reproduction steps. Keep private invites and personal logs out of shared reports.

Before: same OpenSmash version, game 13.0.5 and mods; both have this add-on (same version) and added each other (FRIENDS > ADD FRIEND).
Two different internet connections. After EVERY match copy `build\play.log` from BOTH PCs, and any new `reports\rollback_*.txt`: the next start replaces the log.
(The game writes a rollback report mainly when something went wrong. No report is normal.)

## A. Does it work (45 minutes)
| # | Do | Should happen |
|---|---|---|
| 1 | Clean install: the friend puts `friends_addon` next to `OpenSmash.exe` and runs `Install.cmd` (from any folder: it finds OpenSmash). | It ends with "ready"; the shortcut opens OpenSmash with the FRIENDS tab. |
| 1b | During step 1, answer Y to the Steam question. Then Steam > Library > "Super Smash Bros Ultimate" > Play; the other player looks at the Steam friends list. Close OpenSmash. | Steam closes and opens once. Icon and banner are there, all other games too. The friends list shows Smash until OpenSmash is closed. |
| 1c | Host: TEST PORTS. Friend: the same. | "UDP 39420 and 39421 are open", or what is in the way. |
| 1d | The friend is not in the host's list yet and adds the host (COPY MY CODE there, ADD FRIEND here). | The host gets a notification "... wants to be your friend"; ACCEPT adds each player to the other list. Repeat with a different request and verify DECLINE adds neither player. |
| 1e | Nobody touches one PC for 5 minutes, then someone does. | Zzz at the other one, then online again. |
| 1f | MESSAGE both ways with emojis, windows closed and open. CALL, ANSWER, talk, mute, HANG UP; then a call that is not taken. | Notification with sound and REPLY. Both hear each other clearly; nothing is heard while muted or after the end. |
| 1g | The same during a match: Ctrl+Alt+M, type `:fire`, Tab, Enter; Ctrl+Alt+V to answer and to mute. Use the controller meanwhile. | The message shows over the game. The game keeps its focus and controller, gets none of the typed keys, and does not stutter. |
| 1g2 | Both: MICROPHONE + SPEAKERS: choose the headset, speak, "Hear myself", test sound. Change the microphone during a call. Then a push-to-talk key. | The bar moves; the call goes on with the other microphone; with a key set, only while it is held. |
| 1g3 | Start a direct call in a private 1v1. Use headphones. Cross sides, separate and launch a fighter offstage. Turn proximity off, restart, then re-enable it. | On by default. Voice moves toward the other fighter relative to you, fades during launch and centers at normal volume with proximity off. The setting persists. |
| 1g3a | With at least three confirmed friends on 3.1.0, try both teams and free-for-all. Each player selects JOIN VOICE / USE MIC in the same private lobby. Have two people speak while moving independently. | No automatic microphone sharing. Everyone hears each active speaker from the correct side. An unjoined player hears nothing from the group. |
| 1g3b | Lose a stock, respawn, then lose the last stock while two other fighters remain. Repeat while manually muted. | The KO silences the player until respawn. A player out of stocks hears everyone still playing and stays silent. Respawn never overrides manual mute. The next match resets the stock restriction. |
| 1g3c | Leave voice, rejoin, block a peer, then exit the game. Try a direct call with a 3.0.1 friend. | Departed or blocked peers stop receiving voice. Leaving ends the group. The direct call works independently. |
| 1g4 | The friend quits Friends for 5 minutes and starts it. Then an invite, a message, a call, each outside the game. | "... is online"; every one with its own Smash sound. Nothing sounds during a match. |
| 1g5 | FRIENDS' REPORTS: ON at one, YES at the other. | COPY REPORT has the other PC's state, without names, addresses or messages. |
| 1h | The friend's router gets a new address (restart it), both stay online for some minutes. | The host's list has the new address by itself. |
| 1i | Run `Install.cmd` of a newer ZIP from the Downloads folder with OpenSmash open. | OpenSmash closes, is set up and opens again; friends and settings are there. |
| 1j | Only when the owner has set up releases: with 3.0.0 on the friend's PC, the owner publishes 3.0.1. The friend closes OpenSmash and the Friends window and leaves the PC on; the owner presses UPDATE NOW in the notification. | Both have 3.0.1 (VERSION on the page), friends and settings as before. During a match nothing happens. |
| 1k | Both are Steam friends and have Friends; a third Steam friend with Friends who knows both is online. | After some minutes they are on each other's list by themselves. |
| 1l | MOD FIGHTERS: ON at the host, HOST, INVITE; the friend presses JOIN. Then OFF, and the same again. | Both are asked about the download once, both have the changed fighters. Then both have the normal ones again. |
| 1m | Friend's first start after the setup, and FRIENDS > BEST SETUP > SCAN MY PC. | The message says what was set; the right card and screen are shown. A friend who had tuned their graphics keeps them. Play one match: smooth? If not, SCAN MY PC again suggests less. |
| 2 | One short 1v1 with `Host` / `Join SSBU Netplay.bat`. | It works without the add-on. This is the comparison. |
| 3 | Cold: no game runs. Tab: INVITE on the friend. Friend presses JOIN on the notification. Nobody touches the menus. | The host's game starts and opens its room by itself. Host sees "received it"; one notification, one game; the friend's game enters that room by itself. |
| 3b | The same four times, the friend pressing B: on the title screen, on the main menu, in the Rooms List while waiting, and once keeping it pressed from the start. | The walk stops each time and the friend has the menus. The room is in Local Wireless > Rooms List. |
| 3c | Friend changes a setting that restarts the game, or restarts it from the settings menu. | The menus stay the player's; nothing walks by itself. |
| 3d | Friend joins first, host opens the room 30 s later. Then: friend accepts, and the host closes the game before the friend is in. | It waits, then enters. Then: nothing is pressed in a list without the room, and after 2 minutes the menus are the player's. |
| 3e | Friend, in the game, presses Join in Discord on an invite to **another** public lobby (another region than their own). The game says to restart; the friend closes it. `config\discord_join.txt` must be there now (a Join to the lobby they are on leaves none: then this step tests nothing). Then they press JOIN on a Friends invite. | Friends refuses with the reason. It never enters another lobby than the one invited to. **Before going on:** delete `config\discord_join.txt` on the friend's PC (or wait 15 minutes), or step 4 is refused as well. |
| 3f | Friend plays something full screen while an invite comes. Two friends invite at once; dismiss one, get a third invite. | No focus is taken; over full screen nothing pops up, and the invites wait in the notification center. |
| 4 | Host closes the launcher and hosts from the Friends window (tray icon > Friends), sends the invite by Discord or Steam. Friend (CLIP: OFF) copies it, presses Ctrl+Alt+J. In the match the host right-clicks the tray icon > Quit Friends. | The hotkey joins; the match goes on unchanged. |
| 5 | Host hosts again; friend uses the invite of step 4. Then the friend blocks the host, and the host presses INVITE. | The old invite reaches no room. After the block nothing arrives, and the host reads "not confirmed". **Before going on:** the friend unblocks the host and adds them again (BLOCKED tab, then ADD FRIEND). |
| 6 | Host hosts and sends a new invite. The friend joins with it, both play a minute, and the friend closes the game: REJOIN LAST LOBBY is there now. The host's lobby stays open. The friend keeps the copied invite, waits until its 30 minutes are over, then looks at the page, uses the copied invite, and presses JOIN LOBBY. | REJOIN LAST LOBBY is gone when the invite has ended. The copied invite says it has expired. JOIN LOBBY no longer goes to that lobby: as for a friend without an invite, the game opens Local Wireless with the room name saved for them, and the player picks. |
| 7 | Host quits Friends during a match and starts it again. | The match goes on; the lobby is still known and INVITE works. |
| 8 | After a real OpenSmash update: start from the shortcut on both PCs. | The tab comes back, or Friends opens in its own window with the reason. |
| 9 | Friend runs `Restore.cmd`, starts OpenSmash, then `Install.cmd` again. | The official launcher without the tab, then the tab with the same friends. |

No notification in step 3: ONLINE is off, the saved room code is old, or a router or Windows Firewall blocks UDP 39421. Go on with copied invites.
Wait a minute between invites to the same friend: quicker ones are held back. Several invites at once (3f) need a third player.
If there is time: MAKE PUBLIC and host from the tab (the room is in the public lobby); CLOSE + REHOST; CLIP: ON and copy an invite.

## B. Is it as fast as the .bat files
Same two players and evening, same host, stage, fighters, match length and graphics settings; no downloads. First one match that does not count (shaders load).
Turn the order, five matches each time; at least 15 for each way are evidence, five are a hint.

| Session | 1st | 2nd | 3rd | 4th |
|---|---|---|---|---|
| S1 | .bat | tab | window | no walk |
| S2 | tab | no walk | .bat | window |
| S3 | window | .bat | no walk | tab |
| S4 | no walk | window | tab | .bat |

Swap who hosts between S2 and S3.

Way: `.bat` = Host + Join SSBU Netplay.bat; tab = FRIENDS tab, private; window = Friends window with the launcher closed; no walk = tab, with an empty file `off.dll` in `friends_addon\app\route` on both PCs (the add-in is then left out of the start; delete the file afterwards).
**Did it really use rollback?** In `play.log` of BOTH PCs: `[rb] online: agreed after ... (input delay ...)`, with the same input delay.

| Measure (both PCs) | .bat | tab | window | no walk |
|---|---|---|---|---|
| Rollback agreed on both PCs (yes / no) | | | | |
| Input delay agreed (frames) | | | | |
| Ping median / p95 (ms; overlay F2) | | | | |
| Rollbacks / deepest (frames) | | | | |
| Catch-up time (ms) | | | | |
| Input waits / sync holds | | | | |
| Frame time median / p95 (ms), logic FPS | | | | |
| Desyncs / disconnects | | | | |
| OpenSmash.Friends.exe CPU / memory (Task Manager) | - | | | |

Pass: rollback agreed on both PCs every time, the same input delay as the .bat, median ping within 5 ms and p95 within 10 ms of it, about 60 logic FPS.
If one way is worse, change one thing at a time: Quit Friends during the match; ONLINE: OFF; the no-walk start; hosting only, the starts also differ in `SSBU_NET_LOG` and `SSBU_NET_LAN` (see `QA_REPORT.md`).

Before sending logs to anyone remove IP addresses, room codes and `p-` names. Add: Ethernet or Wi-Fi, who hosted, and what you saw at each failed step.

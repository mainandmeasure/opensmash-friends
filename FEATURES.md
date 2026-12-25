# Features

What OpenSmash Friends 3.7.0 can do. Everyone needs their own OpenSmash; some features need the same Friends version on both PCs.

## New in 3.7.0
- A new launcher home: your friends, your games and one big button. Press a friend to play.
- Into a friend's arena by itself: the game starts, goes past its title screen and opens or finds the arena. New, tested on one PC only.
- Friends inside the game: press - in the main menu or in an arena. Join, Invite, messages, recent players and settings, with the game's own keyboard and sounds. Not in a match.
- First start on one page, and Steam friends with one Add and one Approve.
- Updates of Friends and of your games on one screen. A new OpenSmash version goes in only when it was tried with Friends, and goes back when it does not start. Go Back does it by hand.
- Notices are drawn by the game itself, and only outside matches.
- Discord Hears Me in the quick menu presses Discord's own Mute button.

## New in 3.6.0
- Hold + (Start) for two seconds, anywhere in the game: a small menu with My Mic, Microphone (choose which one), Friends' Volume, Funny Voices and Play Together.
- One way to play with friends: make an arena in the game's own Battle Arenas. Friends find it there under Join Arena, Friends' Arenas. New, tested on one PC only.
- Voice chat starts by itself when a friend is in your arena. In a match, a mark on the fighters' pictures shows who is talking. New, tested on one PC only.
- Far fewer pages and no keyboard shortcuts to learn. Hang Out, reactions and the tournament page are gone.
- INVITE tells your friend to come and play. It no longer starts or restarts your game, and it says when it did not arrive.
- Mute one friend in your arena, say no to an invite or a call, call a friend from their page, and hear friends always or only near you.
- Much quieter notices, and none about friends coming online while you play.

## New in 3.5.0
- Mario Kart World: the same friends list. See who is playing, invite to a private room, join a friend's room. Needs the mod from https://github.com/mainandmeasure/mkw-friends. New, tested on one PC only.
- Notices for invites, friends coming online and opened rooms, with sounds made on your PC from your own copy of the game.

## New in 3.4.0
- Your friends list, invites, messages, voice and settings are in the game's own menus.
- Friends' Arenas: private Battle Arenas for friends, to play or watch. New, tested on one PC only.
- In a match: your ping, your opponent's name when it is known, and who is speaking.
- A Discord card with Ask to Join.
- A chat over the game that can be moved and sized.
- A setup window that adds the firewall rules, checks that the new version starts, and goes back when it does not.
- A bug report form.

## Friends list
- Add a friend by name with a code, from recent players, or from your Steam friends. When one of you adds the other, both are on each other's list.
- Friend requests: ACCEPT or DECLINE. Blocked and declined players stay out.
- Online, hosting, playing, or away (Zzz) after five minutes without anybody at the PC.
- Favorites, recent players with ADD, blocking, removing, and a list you can copy out and paste back in.
- Steam names, ADD ON STEAM, and introducing Steam friends to each other after both said yes.
- Profile pictures that follow your most used fighter, or a picture of your own.
- Right click a name for everything you can do with that friend.

## Lobbies and invites
- Invite opens your arena by itself, and your friend gets Join and Decline. Join takes them there, also with the launcher closed; in a match it waits until the main menu.
- Private rollback lobbies, straight from PC to PC. Private is the default; the official public lobby is one switch away.
- From a private lobby, INVITE sends a Windows notification with JOIN. One press starts the game and walks its menus into the room. Without one it only tells your friend to come and play.
- JOIN LOBBY gets you into a friend's open lobby without an invite. FRIENDS CAN JOIN turns that off.
- Invites also by a copied code, Steam or Discord. Nothing is ever sent there by itself.
- REJOIN for the last lobby. Invites end after 30 minutes.
- Only one OpenSmash runs at a time.

## Inside the game
- Hold + (Start) for two seconds: the quick menu. A short press is the game's own.
- Press - in the main menu or in an arena: friends, recent players, inbox, Add Friend and Settings.
- An on-screen keyboard for the controller. ENTER writes a message from a real keyboard.
- While the quick menu is open, your fighter stands still: the controller is the menu's until you close it.
- The quick menu needs a controller that the game reads itself: not yet for GameCube adapters or a keyboard.

## Voice
- VOICE CHAT: turn it on once. It then starts by itself with friends in private lobbies and in arenas.
- Proximity voice: voices move left and right with the fighters and fade as they fly away.
- FUNNY VOICES: voices get higher near the blast zones, with a few surprises. It can be turned off or up.
- Knocked-out players listen and talk again when they are back. Players out of stocks listen until the next match.
- Direct calls between two friends.
- MICROPHONE + SPEAKERS: choose both devices and volumes, push-to-talk, how loud speech must be, hear yourself, and a test sound.

## Messages and sounds
- Messages with emoji, in a chat window and over the game. They are kept in memory only.
- Windows notifications for invites, calls, messages, requests and friends coming online.
- Notification sounds read from your own copy of the game, or your own sound files. No game sounds are in this repository.
- No popups or sounds over a full-screen game; Smash shows its messages itself.

## Connection and setup
- PORTS: ON opens the two needed ports on routers that allow it and closes them again. Port status is shown between fights.
- BEST SETUP looks at your PC and offers matching graphics and netcode settings. The settings from before can be put back.
- MOD FIGHTERS: HewDraw Remix, the set the official launcher offers, on or off.
- A Steam entry with pictures, so that Steam shows you as playing.
- A short guide at the first start. HOW IT WORKS shows it again.

## Updates and safety
- Signed updates only, never during a game, with a way back to the version before.
- Works beside the official launcher and its updates. OpenSmash's netcode is not changed.
- No server of our own and no paid services.
- Session logs: after each game a short log goes to the maker of Friends if they are on your friends list. It has versions, settings, ports, how the match ran and error lines; no messages, voice, names, IP addresses, codes or accounts. SESSION LOGS turns it off.

## Good to know
- Messages and direct calls travel unencrypted between the two PCs. Group voice in lobbies is encrypted with the room's key.
- Whoever has an invite can join that lobby while it is open.
- Friends must be reachable: a player who hosts needs UDP 39420 open, by itself or by hand.
- What has not been tested with real players yet: [QA_REPORT.md](friends_addon/QA_REPORT.md).

Mario Kart World (needs the friends mod 2.0.21+friends.5 on both PCs)
- Hop In on a friend who is in Mario Kart: it opens and goes to their room by itself. Nobody has to approve it; only confirmed friends can.
- Join on an invite does the same.
- Updates shows which version of the friends mod is here and which is out. The mod installs its own versions, each checked against its signature. Go Back puts the one before in place again.
- When the game's files are not where it looks, Friends uses the folder beside it or asks for it once.

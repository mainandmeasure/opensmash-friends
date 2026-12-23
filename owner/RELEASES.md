# Publishing OpenSmash Friends

Players' Friends looks at the newest **published** release of your GitHub repository when it starts and once a day. It takes only
a package with your signature, a higher version and the right SHA-256. Drafts, pre-releases and commits are never taken.

## Once
1. Make a **public** GitHub repository (players download without an account) with `friends_addon`, `owner` and the two dot files
   of this folder in it, on the branch `main`. `.gitattributes` matters: without it Git changes line ends, and the hashes no longer fit.
2. Install GitHub's `gh` and sign in yourself: `gh auth login`.
3. `owner\release.ps1 -Setup yourname/yourrepository`. It asks for a password and makes the signing key.
4. Copy `%USERPROFILE%\OpenSmash Friends signing\private.pem` to a USB stick. Keep the password somewhere else: this PC remembers it
   for you (`private.pem.pass`, only for your Windows account), but another PC needs it. To be asked each time, delete that file.
5. Make the first package (below) and give **that** ZIP to your friends. Copies made before step 3 cannot update by themselves.

## Each release
1. Change the source. Run the tests (`friends_addon\AI_INSTRUCTIONS.md`).
2. Write what is new into a text file. Its first line is shown in the notification.
3. `owner\release.ps1 -Version 3.1.0 -Notes notes.md` sets `version.txt`, writes `files.txt` and makes the signed files in `owner\out\3.1.0`.
   A version that was made is never made over: what you try is what you publish. For another one take 3.1.1, or delete that folder.
4. Unpack that ZIP somewhere and run its `Install.cmd` on your own PC. Play a match.
5. Commit and push to `main`.
6. `owner\release.ps1 -Version 3.1.0 -Publish`. It checks the branch, the push, every file and the signature, then asks you to type the version.

Versions are three numbers, always going up: 3.1.0 for something new, 3.1.1 for a repair.

## A bad release
1. `owner\release.ps1 -Withdraw 3.1.0`: from then on nobody is offered it. Who has it loaded already but not installed does not get
   it either: Friends asks GitHub again right before it installs, and leaves it when the release is gone or GitHub does not answer.
2. Who has it never goes back by itself. Bring the good source back (`git revert`), give it a **higher** version (3.1.1) and publish that.
3. One player can go back alone: `powershell -ExecutionPolicy Bypass -File update.ps1 -Back` in their `friends_addon` folder.
A version that does not build or start on a PC goes back there by itself, and is not tried again by itself.

## The signing key
- It never goes into the repository, a ZIP, a chat or a cloud folder. `-Setup` refuses a place inside this folder.
- **Lost:** you cannot publish updates any more. Friends have to install one more ZIP by hand, with a new key in it.
- **A new key while you still have the old one:** move the old file away, run `-Setup` again. It writes both public keys into the
  add-on. Sign that release with the **old** key (`-Key <old file>`). Later releases can use the new one. When all have updated,
  take the old public key out of `update_source.json`. `-Publish` looks at the release before: its players must trust the key you sign with.
- **Stolen:** publish at once a release, signed with the old key, whose `update_source.json` has only the new public key (`-ChangeKey`, for making and for publishing). Who does not have that release yet still trusts the stolen key, so also withdraw what was not yours, and change your GitHub password.

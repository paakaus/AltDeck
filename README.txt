AltDeck
=======

Your alts as a deck: keep several Jagex account logins saved, and launch one or many
of them with a click, into Old School (RuneLite, each with its own profile, default
world and client scale) or RuneScape 3.

Formerly "RuneLite Account Swapper". Updating from it moves the installed copy to the
AltDeck folder and replaces its Start Menu and Desktop shortcuts; your accounts and
settings stay where they are.

Requirements
------------
- Windows 10 or 11 (uses .NET Framework 4.8, which Windows already includes)
- RuneLite installed in the normal place (%LOCALAPPDATA%\RuneLite)


Install
-------
1. Unzip and run RuneLiteSwapper.exe.
2. Windows may say "Windows protected your PC" because the app isn't code-signed.
   Click "More info" > "Run anyway".
3. Choose "Install". The app copies itself to your user folder (no admin needed),
   adds Start Menu and Desktop shortcuts, and appears in Settings > Apps.
   Choose "Just run" if you'd rather keep it portable.

Uninstall: Settings > Apps > AltDeck > Uninstall. You'll be asked
whether to also delete your saved accounts and settings.


Saving your accounts (first time)
---------------------------------
1. In the swapper, turn on "Capture mode".
2. Open the Jagex Launcher, pick a character, choose RuneLite and press Play.
   Wait for RuneLite to finish loading, then close it.
3. In the swapper, click "Save current" and give the account a name.
   While Capture is on, the swapper confirms each login it picks up ("Captured" for a
   new character, "Recaptured" when a saved one is replaced), with a Windows
   notification if the swapper is in the background.
   Each account shows when its login was saved. While Capture is on, accounts saved
   since you turned it on are shown in green, with a count at the bottom
   ("3 of 18 captured"), so you can see which are left.
4. Repeat for each character. Turn Capture mode off when you're done.

Already have credentials files? Drag them (or a folder of them) from Explorer onto
the swapper to add them. A login for a character that's already saved replaces it
only if the dropped file is newer (the old one is kept: right-click > Restore
previous login). Files that aren't credentials are listed and skipped.


Everyday use
------------
- Click accounts to select them, then "Launch". Each account is a card: the small card
  on its left shows a spade until it's picked, then its launch order.
  Each client is started only after the previous one has loaded, and the swapper
  checks each window opened on the right character.
- The window grows with your list up to about 12 accounts, then the list scrolls.
  Resize or move it and it reopens the same way next time.
- Drag the handle on the left of a row to reorder. Alt+Up/Down also works.
- Type in the search box to filter; the x at its right end (or Esc) clears it.
- The two banners at the top choose the game. Old School launches RuneLite as
  above. RuneScape 3 launches the official RuneScape client (installed by the
  Jagex Launcher) straight into the saved character: a Jagex account's saved
  login works for both games while its session is active. RS3 launches don't use
  credentials.properties, and RuneLite-only settings are hidden while RS3 is on.
- The gear on a row: rename, RuneLite profile, default world, client scale, extra
  arguments, and "Require authentication".
- Select several accounts and press "Edit N" to change them all at once.
- "Defaults" applies to every account unless the account overrides it.
- A green "Running" badge shows which accounts have a client open.
- The download-arrow button checks GitHub for a newer version. If there is one, it is
  downloaded, checked against the SHA-256 in the release notes, installed and reopened.
  Your accounts and settings are kept. The app also checks once when it opens and turns
  the arrow green if an update is available. These checks are the only times it goes
  online. They send only the app's name and version (GitHub also sees your IP address,
  as with any web request) and never any account data.
- "Login rejected" (red badge): when you press Play Now and Jagex refuses the saved
  session (401 Unauthorized, e.g. after "End sessions"), the swapper reads that from
  RuneLite's log and marks the account whose RuneLite window you were in. Recapture it
  (below) and the badge goes away. The count at the bottom shows how many are rejected.
- Changed a password? Turn on Capture and play that character once from the Jagex
  Launcher: the saved login is replaced automatically. The old one is kept; right-click
  the account > "Restore previous login" to swap back.


Security
--------
- "Encrypt" (on by default for new installs) encrypts saved accounts with Windows
  (DPAPI) so they only open under your Windows account on this PC. Moving to a new
  PC then means saving them again. Turning it off converts the files back to plain
  text. DPAPI protects copied files and other Windows users; it can't protect against
  malware running as you.
- "Require authentication" accounts ask for Windows Hello (PIN, fingerprint or
  face) before they can be launched, edited, renamed, deleted or shown in Explorer.
  Turning it on also turns on Encrypt. If Windows Hello isn't available, you're
  asked to set a backup passphrase (12+ characters) at that moment; it can't be
  created later. After 5 wrong passphrase tries, each further try has to wait.
  This is a check inside this app only: the encryption isn't tied to Windows Hello.
  It can't stop malware or someone who is already signed in to your Windows account.
- "Clear after launch" removes RuneLite's plain-text credentials.properties as
  soon as the client has read it. If a launch is cancelled or fails, the file can't
  safely be removed yet, so a warning stays at the top of the window, with a Clear
  button, for as long as any login is on disk in plain text.
- Deleting a file doesn't securely erase it. On an SSD the old contents can't be
  reliably overwritten, which is another reason to use "End sessions" if in doubt.
- Dropped credential files are checked (a character number, a session id, no
  repeated keys) before they're added. Replacing a login that's already saved asks
  first, and "Require authentication" accounts must be verified.
- Previous logins (kept when Capture or a dropped file replaces one) are deleted 14
  days after they were replaced, since each is still a working session until then.
- RS3: the login is handed to RuneScape.exe in its environment (that's how the Jagex
  Launcher does it too); nothing is written to disk. It's only handed over if
  RuneScape.exe has a valid "Jagex Limited" signature, checked before each launch.
  To show which RS3 account is running, the app reads JX_CHARACTER_ID from each
  open RS3 client's environment (a read of that process's memory); nothing else
  from it is kept.
- Only one copy of the app runs at a time, across all sign-ins of your Windows
  account; opening it again brings up the running one.
- A saved login works like a password. NEVER share credential files, and never
  paste their contents anywhere. Share only this app.
- If you think a login leaked, use "End sessions" on your Jagex account page;
  that invalidates every saved copy. Then save the account again.


Files
-----
Saved accounts : %USERPROFILE%\.runelite\accounts\
Previous logins: %USERPROFILE%\.runelite\accounts\previous\  (kept 14 days after being replaced)
App settings   : %LOCALAPPDATA%\RuneLiteSwapper\settings.json
Installed app  : %LOCALAPPDATA%\Programs\AltDeck\


This is an unofficial tool. It is not affiliated with RuneLite or Jagex.

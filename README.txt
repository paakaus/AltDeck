AltDeck
=======

Your alts as a deck. AltDeck keeps the logins of all your Jagex accounts and launches
one or many of them with a click, into Old School RuneScape (through RuneLite) or
RuneScape 3, without going through the Jagex Launcher each time.

AltDeck was called "RuneLite Account Swapper" before version 1.0.17. Updating from it
keeps your accounts and settings.


Requirements
------------
- Windows 10 or 11 (uses .NET Framework 4.8, which Windows already includes)
- Old School: RuneLite installed in the normal place (%LOCALAPPDATA%\RuneLite)
- RuneScape 3: the RuneScape client installed by the Jagex Launcher
- The Jagex Launcher, once per account, to capture its login (see below)


Install, update, uninstall
--------------------------
1. Download AltDeck-<version>.zip from the Releases page, unzip it and run
   RuneLiteSwapper.exe (the file keeps its old name so older copies can update).
2. Windows may say "Windows protected your PC" because the app isn't code-signed.
   Click "More info" > "Run anyway".
3. Choose "Install". AltDeck copies itself to your user folder (no admin needed),
   adds Start Menu and Desktop shortcuts, and appears in Settings > Apps.
   Choose "Just run" to keep it portable instead.

Updates: the arrow button at the top checks GitHub. AltDeck also checks once each
time it opens and turns the arrow green when a new version is out. Click it to
download, verify, install and reopen. Your accounts and settings are kept.

Uninstall: Settings > Apps > AltDeck > Uninstall. You're asked whether to also delete
your saved accounts and settings.


Adding accounts
---------------
Capture (the usual way):
1. In AltDeck, turn on "Capture" (Old School banner selected).
2. In the Jagex Launcher, pick a character, choose RuneLite and press Play.
   Wait for RuneLite to load, then close it.
3. AltDeck says "Captured <name>", with a Windows notification if it's in the
   background. Click "Save current" and give the account a name.
4. Repeat for each character, then turn Capture off.

While Capture is on, accounts captured since you turned it on are shown in green, with
a count at the bottom ("3 of 18 captured"), so you can see which are left.

Already have credentials files? Drag them, or a folder of them, onto the window.
- New characters are added, named after the file or the character.
- If a character is already saved and the dropped file is newer, AltDeck asks before
  replacing it. The old login is kept (see "Previous logins" below).
- Files that aren't valid credentials are listed and skipped.

One saved login works for both games: a Jagex account's character uses the same
session in Old School and RS3.


Launching
---------
- The two banners at the top choose the game. Each has its own colour scheme.
  - Old School starts RuneLite, with each account's profile, world and scale.
  - RuneScape 3 starts the official RuneScape client, straight into the character.
    RuneLite-only controls (Capture, Clear after launch, Defaults) are hidden.
- Click accounts to pick them. The small card on the left of each row shows a spade,
  then its launch order once picked. Press "Launch".
- Clients start one at a time. Each waits for the previous one to load, and AltDeck
  checks it opened on the right character. "Cancel" stops the rest.
- A green "Running" badge shows which accounts have a client open, in either game.
- Right-click an account to launch just that one.


Managing accounts
-----------------
- The gear on a row opens its launch options: name, RuneLite profile, default world,
  client scale, extra RuneLite arguments, and "Require authentication".
- Pick several accounts and press "Edit N" to change them all at once.
- "Defaults" sets the options every account uses unless it has its own.
- Drag the handle on the left of a row to reorder (or Alt+Up / Alt+Down), or
  right-click > Move to top / up / down.
- Right-click for Rename, Delete, Show in folder and Restore previous login.
- Type in the search box to filter. The x at its end (or Esc) clears it.
- "In file" marks the account currently in RuneLite's credentials.properties, which
  is what RuneLite logs into if you start it yourself.
- The window grows with your list up to about 12 accounts, then scrolls. Resize or
  move it and it reopens the same way.


When a login stops working
--------------------------
- "Login rejected" (red badge): if Jagex refuses a saved session when you press
  Play Now in RuneLite (for example after "End sessions" or a password change),
  AltDeck reads that from RuneLite's log and marks the account. The count at the
  bottom shows how many are rejected.
- To fix it, capture the account again: turn on Capture and play that character once
  from the Jagex Launcher. The saved login is replaced automatically.
- Previous logins: whenever a saved login is replaced (by Capture or a dropped file),
  the old one is kept for 14 days. Right-click > "Restore previous login" swaps
  it back.


Security and privacy
--------------------
A saved login works like a password. Never share credential files or paste their
contents anywhere. Share only this app.

- Encrypt (on by default): saved logins are encrypted with Windows (DPAPI), so they
  only open under your Windows account on this PC. A copied file is useless elsewhere.
  Moving to a new PC means capturing the accounts again. Turning Encrypt off converts
  the files back to plain text. DPAPI can't protect against malware running as you.
- Require authentication (per account, shown with a lock): the account asks for
  Windows Hello (PIN, fingerprint or face) before it can be launched, edited, renamed,
  deleted, restored or shown in Explorer, or replaced by a dropped file. It needs
  Encrypt on.
  - Without Windows Hello you set a backup passphrase (12+ characters) when you turn
    it on. After 5 wrong tries, each further try has to wait.
  - This check is inside AltDeck only; the encryption isn't tied to Windows Hello. It
    can't stop malware or someone already signed in to your Windows account.
- Clear after launch (Old School): RuneLite reads the login from a plain-text file,
  credentials.properties. AltDeck empties it as soon as the client has opened on the
  right character. If a launch fails or is cancelled, a warning bar with a Clear
  button stays up for as long as any login is on disk in plain text.
- RS3 launches write nothing to disk. The login is handed to the RuneScape client in
  its environment, as the Jagex Launcher does, and only if the client has a valid
  "Jagex Limited" signature (checked before each launch).
- To show which RS3 accounts are running, AltDeck reads one value, JX_CHARACTER_ID,
  from each open RS3 client's environment (a read of that process's memory). Nothing
  else from it is kept.
- Network: AltDeck only goes online to check GitHub for updates. It sends the app's
  name and version (GitHub also sees your IP address, as with any web request), and
  never any account data. There are no analytics. A download is only installed if
  it matches the SHA-256 in the release notes and reports the right version.
- Deleting a file doesn't securely erase it, especially on an SSD. If you think a
  login leaked, use "End sessions" on your Jagex account page: that invalidates
  every copy. Then capture the account again.
- Only one copy of AltDeck runs at a time, across all sign-ins of your Windows account.


Files
-----
Saved accounts  : %USERPROFILE%\.runelite\accounts\
Previous logins : %USERPROFILE%\.runelite\accounts\previous\  (kept 14 days)
App settings    : %LOCALAPPDATA%\RuneLiteSwapper\settings.json
Installed app   : %LOCALAPPDATA%\Programs\AltDeck\

(The data folders keep the app's old name so nothing had to move in the rename.)


AltDeck is an unofficial tool. It is not affiliated with RuneLite or Jagex.

# Changelog

What changed in each version of AppDeck. The newest version is always on the
[releases page](https://github.com/athathin/AppDeck/releases/latest), and AppDeck installs it by itself (Settings › System).

## 0.3.11 (28 Dec 2026)

New:
- AppDeck finds apps that are somewhere else on the PC by itself, from running programs, shortcuts and Start with Windows.
- **Locate…** next to Install, for an app you already have: pick one of the copies found, search all drives, or browse to its file.
  **Change location…** in the ⋯ menu does the same for an app that AppDeck already shows.
- An app on a drive that isn't connected says so, instead of offering to install it again.
- Uninstalling an app that AppDeck found somewhere else removes only the app's own file, never the folder around it.

Fixed:
- The card of a phone app shows its icon also when the PC app isn't found (it was a blank page).

## 0.3.10 (28 Dec 2026)

Fixed:
- On a PC where the Deck apps are built from their code, AppDeck finds them wherever that folder is, also after it was moved.

## 0.3.9 (27 Dec 2026)

New:
- Folders and "Show in folder" open in the program you use for folders, if that isn't File Explorer.
- Three more Deck apps to install: BarDeck (a bar in place of the taskbar), FileDeck (a file manager) and SpecDeck (what's in this PC).

Fixed:
- An app that got a new icon with an update shows it, instead of the old one Windows remembers.
- A settings or data file that another program holds open for a moment no longer makes AppDeck start empty, and a damaged one is kept as a copy.
- When an update fails, the app that was closed for it is started again.
- Removing BarDeck also undoes what it had set in other programs, like Claude Code's status line.
- When an app's folder doesn't fit in the Recycle Bin, Windows asks before it is deleted for good.

## 0.3.8 (24 Dec 2026)

Security:
- Apps, phone apps and updates are only installed when they carry the developer's signature and match their checksum. Anything else that
  somebody puts on a GitHub page isn't downloaded.
- Uninstalling only removes folders that AppDeck's install window made, whatever its saved list says.

Changed:
- An app that starts with Windows from its protected copy in Program Files (SenseDeck) shows as running, and uninstalling it removes that copy too.

## 0.3.7 (23 Dec 2026)

Fixed:
- Installing apps and finding their updates also works when GitHub's hourly limit for this internet connection is used up: AppDeck
  then asks GitHub's normal pages. Before, installing could stop with "check the internet connection", and updates showed up later.

## 0.3.6 (23 Dec 2026)

New:
- Settings › System › Shortcuts: switches that put AppDeck on the desktop and in the Start menu, or take it away again.
- The ⋯ menu of each PC app can add a Start menu shortcut too, and remove either shortcut again.

Changed:
- Changing an app's launch options updates the shortcuts it already has.

## 0.3.5 (22 Dec 2026)

Fixed:
- A download that stalls stops after 30 seconds with a message, instead of waiting forever.
- An update whose download stalls no longer keeps AppDeck from opening: after 30 seconds without any data it gives up, AppDeck starts
  as it is, and the update is tried again later.

## 0.3.4 (20 Dec 2026)

New:
- DiskDeck joins the suite: it shows what fills your drives as a map of blocks, with clean-up and duplicates.
  Install, open, update and uninstall it from AppDeck like the other apps.

## 0.3.3 (19 Dec 2026)

Fixed:
- The Settings window is now a normal window: it has its own taskbar button, other windows can go in front of it,
  and minimizing it sends it to the taskbar instead of a small bar at the bottom of the screen. It still opens
  over AppDeck's window and closes with it.

## 0.3.2 (19 Dec 2026)

New:
- Pinned apps get a section of their own, "Pinned", above the PC apps and the phone apps.

Changed:
- A new theme shows at once, no restart needed: the window, the cards and the title bar change as soon as you pick it,
  and Follow Windows follows Windows as it changes.

Fixed:
- In the uninstall question, the line about also moving an app's settings and data to the Recycle Bin was cut off at the
  window's edge: it now wraps onto a second line.

## 0.3.1 (13 Dec 2026)

Fixed:
- A pinned app's pin button shows the whole pin (in the accent color); it showed only the pin's head, which looked
  broken in the light theme.

Changed:
- The bottom bar: Settings on the left, the app counts and AppDeck's version on the right.

## 0.3.0 (13 Dec 2026)

New:
- A light theme. Settings › Appearance picks Dark, Light or Follow Windows; the new look comes with the next start
  (Restart now does it at once). The title bar and the tray menu follow it too.
- Settings are a window of their own, laid out like GameDeck's: Appearance, System (updates and release notes) and
  Support (Donate with PayPal, the GitHub page, Report a problem), the same in every Deck app.
- The other Deck apps' Uninstall (in their Settings › System) comes to AppDeck: it opens its own Uninstall for that app,
  so its list stays right.

## 0.2.4 (13 Dec 2026)

Bug fixes:
- Updates and release notes work even when GitHub's limit is reached. GitHub answers the Deck apps' questions only 60
  times an hour per PC, for all of them together; after that AppDeck said "GitHub couldn't be reached" and the release notes
  couldn't be read. It now reads the newest version from GitHub's release page and the notes from the changelog, which
  have no such limit.
- Building or reinstalling an app no longer fails with "Unable to access file during bundling": AppDeck waits until
  nothing else holds the app's file (a virus scan of the new file, the app's own updater) before building over it.

## 0.2.3 (13 Dec 2026)

New:
- The bar at the bottom also says how many mobile apps there are, next to the PC apps.

Bug fixes:
- Pin and ⋯ (more) work while an app is downloading: the card no longer redraws under the mouse at every step.
- The ⋯ menu opens right under its button instead of somewhere off to the side.

## 0.2.2 (13 Dec 2026)

Bug fixes:
- Install, Update and Reinstall no longer fail with "GitHub answered 404 Not Found": AppDeck checks GitHub for the latest
  release right before downloading, so it never asks for an older release's file (each new release removes those). If a
  file is still missing, it downloads the latest release's file instead.
- Choose version says plainly when an older version can't be downloaded any more.

## 0.2.1 (13 Dec 2026)

Bug fixes:
- The release notes window shows its ✕ (close) button properly again: it was cut down to a "›".
- App details: ‹ › change the whole page, not just its title.

## 0.2.0 (13 Dec 2026)

New:
- **Install from GitHub**: Install downloads the app from its latest release (size and checksum checked) into a folder you
  pick, so AppDeck on its own is enough to get every Deck app. Phone apps download their APK the same way.
- **Update** installs a newer release; Update all includes them.
- **App details**: click a card for its screenshots, features and the latest release with its notes. ‹ › go to the other apps.
- **Pin to top** on each card, and **Open** shows the installed version.
- **⋯ menu**: Choose version, Release notes, Launch options, Show in Explorer, Add desktop shortcut, Reinstall, Uninstall,
  GitHub repository, All releases, Pin to top and Hide app (Hidden apps at the bottom brings them back).
- Apps that aren't installed show their own icon.

## 0.1.0 (13 Dec 2026)

The first release on GitHub. Version numbers start again from 0.1.0 here.

New:
- **Updates**: AppDeck installs new versions from GitHub by itself, when it starts and once a day while it waits in
  the tray (Settings › Updates, on by default). Check now, any time, from the same card.
- **Release notes** after each update: what changed, as updates and bug fixes, with a link to report a bug, request a
  feature, or share a thought. Settings › Updates shows them again, or turns them off.

# Changelog

What changed in each version of AppDeck. The newest version is always on the
[releases page](https://github.com/athathin/AppDeck/releases/latest), and AppDeck installs it by itself (Settings › Updates).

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

ServerAlyzer 1.1.25 (package 1.1.25.0).

This version is released on GitHub only for now and is not in the Microsoft Store. The Microsoft Store has 1.1.24.

## What's new since 1.1.24
- The welcome screen no longer comes back after you choose "Not now" or "Explore first", even with no servers added.
- The notification area icon is created again if Windows refuses it the first time, and it no longer comes back while the app is closing. A crash that could follow a second attempt is fixed.
- A server added without testing the connection now shows its metrics once its operating system is detected.
- A server you remove no longer reappears because of a reading that was still in progress.
- When the identity of a server reached through a jump host changes, the warning now shows both fingerprints. A trusted identity that could not be saved is no longer kept until you close the app.
- If the list of services cannot be read, the app now says so instead of showing an empty list.
- A command whose output is too large now stops at once instead of waiting for the time limit.
- The history chart keeps its time marks when the clocks change.
- The app now starts even if its saved window position is invalid.
- The app package now includes the licence and the third-party notices.
- The privacy policy now lists the two files on your PC that keep the welcome screen choice and the theme.

## Known issues
Large Windows text size (about 175% or more) can cut off some text in Settings, and switching straight between two high contrast themes can leave the previous highlight on the sidebar. See docs/release/1.1.25-known-issues.md.

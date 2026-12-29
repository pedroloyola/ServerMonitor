ServerAlyzer 1.1.30 (package 1.1.30.0).

This version is released on GitHub only for now and is not in the Microsoft Store. The Microsoft Store has 1.1.27.

## What's new since 1.1.29
- Fixed: in History, with the Windows text size at 225 %, the window at its narrowest and the app in Portuguese, the "30 dias" button lost its last letter and the date lost the last digit of the year. The shorter buttons now give the space they don't use to the longest one, and the date moves to the next line when it doesn't fit. At 100 % History looks the same.

The changes since 1.1.27 are in the 1.1.28 release notes.

## Known issues
With a large Windows text size, some names still end with an ellipsis and two texts in Settings can be cut off in a very narrow window. The History fix above has passed automatic tests but has not been checked on a real Windows screen yet. Switching straight between two high contrast themes can leave the previous highlight on the sidebar. See docs/release/1.1.30-known-issues.md.

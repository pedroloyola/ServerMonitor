ServerAlyzer 1.1.31 (package 1.1.31.0).

This version is released on GitHub only for now and is not in the Microsoft Store.

## What's new since 1.1.30
- Fixed: with a large Windows text size and the window at its narrowest, the server page's status line and buttons, the password sign-in option, the key file name in the server editor, the examples inside the fields and the clear and reset history buttons in Settings ran past their button, their field or the page. They now wrap, grow with the text or end with an ellipsis.
- Fixed: on the overview, the line shown while the app looks for servers on the network wraps when it doesn't fit, instead of being cut.
- Fixed: an older read of the server list that ended late could replace a newer one, on the overview and in containers and services. The newest list is now kept.
- Fixed: the containers and services of a server removed while they were being collected could come back. They no longer do, except in a very rare case where reading the server list fails several times in a row.
- At 100 % text size and a normal window width, nothing changes in how the app looks.

## Known issues
With a large Windows text size, some names and values still end with an ellipsis, and two texts in Settings can be cut off in a very narrow window. The large text fixes above have passed the automatic checks but have not been seen on a real Windows screen yet. Switching straight between two high contrast themes can leave the previous highlight on the sidebar. See docs/release/1.1.31-known-issues.md.

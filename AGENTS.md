# Rules for AI agents

These hold for every agent and every change in this repository. README.md says how the code is [laid out](README.md#how-it-works), and how to [build and test](README.md#for-modders) it. Why it is that way is in [HANDOFF.md](HANDOFF.md).

## Comments

Write no comment by default. Add one only if a careful reader who knows C# and has the code in front of them would otherwise misunderstand it or break it.

Worth a comment:
- behaviour of the game, another mod or an outside service that the code has to work around and doesn't show
- an order, limit or odd-looking line that must stay as it is, and why
- a security, privacy, cost or thread reason that the code doesn't show
- the source of a number or format that was looked up somewhere
- a known limit, as `shortcut: <the limit>, <when to change it>`

Never write:
- what the next line, method, class or field does, or a name said again in other words
- section banners, numbered steps, or labels above a group of lines
- what changed, what the code used to do, or why you changed it: that belongs in the pull request
- commented-out code, or notes to the user or the reviewer

If code needs a comment to say what it does, use a better name instead. Keep a comment to one short line. When you change code, delete or correct the comments it makes wrong, and don't add comments to code you didn't change.

## Code

Leave nothing behind that is no longer used: methods, parameters, fields, settings, usings, files, or handling for cases that can't happen. Other mods and damaged saves cause many cases the plain game never has, so those guards stay.

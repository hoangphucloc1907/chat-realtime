---
paths:
  - "web/src/**/*.tsx"
  - "web/src/**/*.css"
---

# Checking UI changes

Before reporting a UI change as done, look at it in a real browser and check every item that applies. Say which items you checked and which you did not.

**Looks right**
- States: empty, loading, error, offline, disabled, focused, and very long content (names, messages without spaces, many reactions).
- Widths from 320 px (`NFR-062`) to a wide desktop, including the sizes in between.
- Vietnamese and English, and strings about 1.5 times longer than the longest one.
- Other places that use the component or style you changed still look the same.

**Works right**
- Keyboard only: reachable, visible focus, sensible order; labels and roles make sense to a screen reader (`CG-47`).
- Realtime: the view updates when an event arrives while it is open, keeps the scroll position while the user reads history, and recovers after reconnecting.
- Message states: pending, sent, failed and retried; two tabs open at once.
- Permissions: as a user who has the right and as one who does not (outsider, removed member, blocked user).
- Data edges: 0, 1 and several hundred items; emoji, HTML-like text and right-to-left text in messages.

Do not accept a changed screenshot baseline without looking at the image and explaining each difference.

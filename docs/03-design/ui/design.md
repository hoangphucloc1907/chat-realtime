---
title: "Web interface design rules"
status: approved
related:
  - ../coding-guidelines.md
  - ../../00-product/personas-and-jtbd.md
  - ../../01-requirements/quality-attributes.md
  - ../../04-decisions/ADR-0010-receipts-read-pointers.md
  - ../../04-decisions/ADR-0018-client-state-sync.md
---

# Web interface design rules

## Purpose & audience

The rules every screen of the web client follows, and pictures of the screens. The EM/PO approved the rules on 2026-12-25, together with the direction "A2", and on 2027-01-01 a new look (STORY-0605): a sheet on a ground, petrol as the only accent, times in a column of their own. **Where the two differ, the look of 2027-01-01 replaces "A2" (EM/PO, 2027-01-01)**; the rules below say what applies now. Audience: whoever builds or reviews UI. Update it when a shared value or component changes, in the same PR as the code. Checks for a finished screen are in `.claude/rules/ui-checklist.md`.

## 1. Principles

1. **Messages first.** Everything else is quieter than the conversation. The accent colour is only for the main action, the user's own messages and unread counts. Red is only for errors and for actions that destroy something.
2. **Say what happened to a message, in words.** "Waiting for the network", "Not sent. Try again", "Seen by Ánh": never an icon or a colour alone.
3. **Show where people have read to.** The small pictures of the readers sit under the last own message (EM/PO, 2026-12-29). This is the one distinctive detail of the product; do not add others that compete with it.
4. **Few lines and boxes.** Separate with space and a change of background first. The list lies directly on the ground (`side`); what is beside it is one sheet (`bg`). Failed and waiting messages are the only bubbles with an outline, on purpose: it says that the message is not at the server (EM/PO, 2027-01-01).

## 2. Shared values

Defined once as CSS custom properties in [tokens.css](../../../web/src/shared/styles/tokens.css); a test compares its colours with this table. Components use the names, never a literal colour, which another test checks. The table and the CSS change in the same PR.

| Name | Light | Dark | Use |
|---|---|---|---|
| `bg` | `#ffffff` | `#1d1e21` | Sheets: conversation, pages beside the list, account screens, menu, dialogs |
| `side` | `#efeff1` | `#131416` | The ground: page and conversation list |
| `ink` | `#17181a` | `#eff0f1` | Text, links |
| `mute` | `#5a5d62` | `#a7aaaf` | Times, previews, hints, placeholders |
| `line` | `#e2e3e6` | `#303236` | Decorative separators only |
| `control` | `#7d8086` | `#7c8087` | Borders of inputs and secondary buttons, scrollbars |
| `bubble-in` | `#efeff2` | `#2b2d31` | Messages of others, the send button while nothing is written |
| `bubble-out`, `on-bubble-out` | `#0f4650`, `#ffffff` | `#1f7380`, `#ffffff` | Own messages |
| `accent`, `on-accent` | `#0f4650`, `#ffffff` | `#1f7380`, `#ffffff` | Main button, unread count, selected text. **Never text or a thin line** |
| `selected`, `hover` | `#e0e1e4`, `#e8e8eb` | `#292b2f`, `#1e2023` | Rows of the list |
| `online` | `#1f7a4a` | `#74cd9b` | Only the dot on the picture of somebody who is online |
| `focus` | `#17181a` | `#eff0f1` | Focus outline, 2 px with a 2 px offset; on the border of inputs and the composer |
| `danger` | `#ad1f1a` | `#ff9f95` | Errors and failed messages |
| `warning`, `on-warning` | `#fbeccb`, `#5a3d00` | `#3a2c0c`, `#f6dca4` | Offline bar |
| `account` | `#0c3a43` | `#0b2d34` | The ground of the account screens |
| `viewer`, `on-viewer` | `#0f1011`, `#eff0f1` | The same | The ground behind a picture that is opened, in both themes, and the mark "GIF" |
| `person-1` … `person-8` | `#ebd2d1` `#e8d5c7` `#dddac5` `#d0decd` `#c5dfdf` `#c8dde9` `#d8d6eb` `#e7d2df` | `#523c3b` `#4f3f31` `#46432f` `#394737` `#2e4848` `#324551` `#424053` `#4e3c48` | Initials of people and groups without a picture, chosen by ID so that everybody sees the same colour; the text on them is `on-person`, `#2b2d31`, in the dark theme `#eff0f1` |

**Contrast**, calculated with the WCAG formula from the values above: the lowest text pair is 5.06:1 (`mute` on `selected`, light; limit 4.5:1), the lowest control border 3.44:1 (`control` on `side`, light; limit 3:1). A new pair is calculated before it is used. `accent` is no colour for text or thin lines: in the dark theme it has only 2.51:1 on `bubble-in` and 3.03:1 on `bg`. White on it has 5.49:1 or more.

**Themes:** follow the system setting until the user chooses light or dark. Set `color-scheme`, so that scrollbars and form controls match. In forced colours (Windows contrast themes) backgrounds disappear: bubbles, sheets, pictures, main buttons, the selected row and the unread count then need a border.

- **Type:** Be Vietnam Pro, weights 400, 500 and 600, served from our own origin (no request to a font service) as WOFF2 with only the Latin and Vietnamese subsets and `font-display: swap`; fallback `system-ui, sans-serif`. The package `@fontsource/be-vietnam-pro` is pinned to an exact version, its `LICENSE` is shipped with the font files, and the family is named in one custom property. Latin and Vietnamese in three weights are 101 KB (version 5.3.1, measured). Sizes are written in `rem` (the px values below are at 16 px per rem), and nothing is cut off at 200% text size (WCAG 1.4.4): 24 px titles, 18 px name of the conversation and of the product, 16 px inputs, messages 16 px on a phone and 15 px on a wide screen, 14 px previews and labels, 13 px times and states. Nothing is smaller, also not in pictures. Titles have weight 500 and are set 2% closer. Line height 1.5.
- **Space:** steps of 4 px; 4 px between messages of one group and 24 px between groups.
- **Corners:** 12 px controls, rows and pictures of groups; 18 px bubbles, sheets, dialogs and the composer; people are round. Bubbles have no tail.
- **Shadows:** two, both in tokens.css: a very soft one under a sheet, in the dark theme a fine line instead, and a stronger one under what lies over a sheet for a moment (menu, dialog, the button for new messages).
- **Targets:** main controls are at least 44 px high; nothing is below 24 × 24 px (WCAG 2.2, 2.5.8).
- **States of a control:** normal, hover, pressed, focus, busy, disabled, each with at least 4.5:1 for its text. Main button: `accent`, mixed with 12% of `bg` under the pointer and 24% while pressed or busy (lowest 5.28:1). Rows of the list: `hover` under the pointer, `selected` while pressed. Everything else, on whatever it lies (secondary buttons, icons, items of the menu, readers): a veil of 8% `ink` under the pointer and 14% while pressed or busy, on which `mute` still has 4.78:1 on a sheet; on the ground only `ink` stands on it (11.12:1). A busy button keeps the focus, says what it is doing and ignores clicks, so it is not `disabled`; a control that is really disabled is `mute` on `bubble-in`. The same control looks the same everywhere.
- **Browser surfaces:** selected text is `on-accent` on `accent`, inside own messages the other way round; the text cursor is `accent`; scrollbars are thin, in `control` at 60%.
- **Motion:** at most 200 ms, only to show where something came from; none with `prefers-reduced-motion`. Durations and easing are values of tokens.css like the colours; components use the names, never a number, and no effect is run by a script, which the rule for reduced motion would not reach (tests check both). What moves takes `motion-move` (`200ms`) with `ease-move` (`cubic-bezier(0.2, 0.8, 0.2, 1)`): an own message, or one that arrives while somebody is at the end, rises by 12 px; the selection in the list glides to the next row. What appears in its place takes `motion-fade` (`160ms`) with `ease-fade` (`ease-out`): another conversation fades in. Only `transform` and `opacity`, never for history that is loaded, and never in a way that changes a measured height or a scroll position.

## 3. Layout and components

- **Sheet on a ground:** the list lies on the ground, 312 px wide. The conversation, and every other page beside the list, is a sheet 8 px from the edges of the window. Below 760 px there is no sheet: list or page fill the screen, one at a time, with a back button.
- **Widths:** the content of a conversation is at most 800 px wide, including 24 px at each side (16 px on a phone); header, messages and composer share its edges. Bubbles are at most 80% wide and 560 px, in a narrow conversation 88%. Everything works from 320 px (`NFR-062`).
- **Column of times:** when a conversation is at least 640 px wide, the time of a group stands at its right edge in a column of its own, on the line of the sender or, without one, of the first message, so that nothing interrupts the messages. In a narrower one it stands above the group.
- **Header of a conversation:** picture, name, and below it the username and status or the number of members. The line under it is there only while something has been scrolled below it.
- **Message group:** consecutive messages of one person share one name, time and picture. A new day, and a pause of 10 minutes (`ASSUMPTION`; to be judged in use), begin a new group, so that a time does not speak for messages of hours later. In a 1-1 there are only times: everybody knows who the other person is.
- **Composer:** grows from one line to 168 px, then scrolls. It names the person ("Nhắn cho Ánh"). The send button is quiet (`mute` on `bubble-in`) while nothing is written, and `accent` as soon as there is something to send. With a physical keyboard `Enter` sends and `Shift+Enter` starts a new line; `Enter` never sends while an input method is composing (Vietnamese typing). On a touch keyboard `Enter` starts a new line and the button sends.
- **States of an own message:** sending → sent → delivered → seen (`FR-060`), shown under the last own message only. In a group, delivered and seen mean every other member who could read the message; until then it stays at the state before. In a 1-1 "seen" names the person, in a group it says "Seen by everyone", and until then who has read so far stands beside the state ("Readers"). A former member sees no state at all, because it may not be true any longer (EM/PO, 2026-12-29). Waiting and failed are shown on every message concerned. Waiting has a dashed border and no fill, failed a red one and no fill, and the message is sent again by itself: "Waiting for the network", or, when it is not the network, that the server is not responding or that the user sends too fast, with "Try again" for people who do not want to wait. Failed means that the server has refused the message; it says why and has "Try again". "Delete" is there only when the server does not have the message for sure: after a lost answer others may have it already. Messages written after one that waits are sent after it, in their order (`FR-050`).
- **Pictures in messages (approved by the EM/PO on 2027-01-01 from a sketch):** the picture is the bubble itself; a caption lies under it in the same bubble. It fits into 360 × 320 px, is never enlarged, and takes at least 120 × 80 px; a very long one is cut. Its size comes from the message, so the row has its final height before the picture is there, and nothing moves when it comes. While it is processed the same space says so. What the server no longer has says "This file is no longer available", dashed and without colour. A GIF has the mark "GIF" and stands still. A screen reader hears who has sent the picture and when, never the name of the file.
- **Files in messages:** one bubble that downloads as a whole: icon, name (at most two lines), type and size. "Not checked for viruses" stands only on files of others that are no pictures (`OQ-015`).
- **Choosing files:** the button beside the input, paste, and drag and drop onto the conversation do the same. Chosen files stand above the input, each with a button that takes it out. One that cannot be sent is marked at once with the reason (type, more than 25 MB, empty); the others can be sent. With one file the text is its caption, "Add a caption"; with several each becomes a message, and the text comes after them, "Text, sent after the 2 files". They stay in their conversation, like what is written, until the page is closed.
- **Files on their way:** dashed, as text messages, with a bar, the percentage and "Cancel" for the one that is being uploaded. A refused one says why and offers "Choose another file", which is sent in its place with the same caption. Progress is not read out with every step.
- **Viewer:** a dialog over everything on `viewer`, in both themes, with sender, time, caption, actual size, download and close. The small picture stands there until the large one has come. `Escape` closes it and the focus goes back to the picture. A GIF moves only here, with a button to stop it; with `prefers-reduced-motion` only once somebody starts it.
- **Profile picture (`/picture`, in the settings menu):** the picture in three sizes, choose, remove. A new one is uploaded and processed before it is stored. It takes the place of the initials everywhere; these stay visible until it is there, and when it does not load.
- **Details of a conversation (approved by the EM/PO on 2027-01-01 from a sketch; to be built in STORY-0209 to 0211, 0206 and 0707):** a click on the name in the header opens them. From 1,200 px they are a panel of 368 px beside the conversation, which stays usable; below that a page. Pictures, files and adding people open inside the same panel. Only what somebody may do is offered (`BR-006`).
- **Notifications (approved by the EM/PO on 2027-01-01 from a sketch; to be built in STORY-0801 to 0803):** after the first own message a small sheet above the own name asks "Tell you when Minh Thư answers?"; never a dialog, and "No thanks" is final for this browser. What was answered is said in the same place and goes away by itself. The settings have two parts, "On this device" and "On all your devices" (whether messages are quoted), from 1,200 px in the panel. Nothing moves when a box is ticked or fails; on 320 px an error may take a second line.
- **Muting (same approval; STORY-0212):** a row in the details of a conversation opens the four times in place. A muted conversation has a crossed-out bell beside its time, and its unread count is `mute` on `bubble-in` instead of `accent`.
- **Starting a conversation (same approval):** one page for a 1-1 and a group. The choice of people decides which it is; the name of a group is optional. `Enter` chooses the only match, and with an empty field goes on.
- **No step without a reason (same approval):** what can be taken back happens at once; only what cannot (remove, leave, transfer) asks first, with the safe answer focused. A message about success goes away by itself, one about a failure stays.
- **Offline:** one bar under the header says that messages will be sent later. The composer stays usable.
- **Old version:** when the server refuses the WebSocket of this version (`4009`), a bar in the same colours at the top of the page says so and has a button that loads the page again. Everything else goes on.
- **Readers:** in a group, beside the state of the last own message (EM/PO, 2026-12-29): at most 5 pictures of 20 px with one letter, then "+N"; the names are readable by a screen reader and on hover or focus, and `Escape` hides them. Groups above 50 people show only a count, "Seen by 45 people" (`BR-015`), and it takes the place of the state: nearly never has everybody there received a message (`RV-005`). When everybody has read, only "Seen by everyone" is there. Nobody counts who joined after the message.
- **Details of a message (`FR-061`):** in a group, a dialog with the beginning of the message and two lists: who has seen it, and who has received but not seen it; above 50 people only the number of readers. The state under the last own message opens it; every other message has a button with an "i" beside its bubble, which appears when the pointer or the focus is there and is always visible on a touch screen. The dialog follows while it is open: it asks again 1 s after news, otherwise every 5 s (`ASSUMPTION`; to be judged in use); `Escape`, its button and a click beside it close it, and the focus goes back. System messages, 1-1 conversations and former members have no details.
- **Scrolling:** a new message scrolls the list only when the user is already at the end; otherwise a button "N new messages" leads there, also right after opening. N is how many messages of others are below what has been on screen, also those that are not loaded (these all count as messages of others), so it falls while somebody scrolls down; with the button all of them count as read. Loading older messages keeps the reading position.
- **Long content:** links and words without spaces wrap inside the bubble; names in lists are cut with an ellipsis; counts end at "99+" (`BR-013`).
- **Links:** underlined, in `ink`; in own messages in `on-bubble-out`, also the focus outline, because `focus` has too little contrast there (1.70:1, light). Only what somebody wrote with `http://` or `https://`; an address with a user name before an `@`, with invisible characters, or with other letters than a–z in the host stays text (`TH-05`): it could show another host than it opens. They open a new tab without access to ours and without a referrer; the title shows the address as the browser understands it.
- **Messages that cannot be shown:** an unknown type shows its `fallback` as plain text (`FR-049`); without one a sentence says so. One broken message never takes the others away (`CG-49`).
- **Screen readers:** the message list has a name and `role="log"`, and announces only messages that arrive while the conversation is open, not history that is loaded. After sending, the focus stays in the composer.
- **Actions that cannot be undone** (recall, leave a group, remove a member) ask first; the button names the action.
- **Conversation list:** its title stands at the top, with the button for a new conversation; the logo is only on the account screens. A line at its lower edge is there only while rows are hidden below it. A row is 64 px high: name, time and the last message in one line (of a picture "Picture" and of a file its name, each with a small icon); pages of 50 with a button for more. Like the messages, only the rows in sight and a few around them are in the page (`CG-61`). A 1-1 without messages is hidden unless this user opened it in this browser (EM/PO, 2026-12-25; `FR-027`). Below the list: the own picture and name and the button of the settings menu.
- **Settings menu:** opens above the own name: profile picture, online status, change password, language, theme, and sign-out behind a line. Language and theme show what is chosen and change with a click; the menu stays open then. It is not inside the part that scrolls, and scrolls itself when the window is too low. `Escape` and a click outside close it, and the focus goes back to its button; such a click does nothing else. "Signing out…" and a failed sign-out are visible below the list also while the menu is closed.
- **Online and last seen (`FR-062`; approved by the EM/PO on 2026-12-31 from the screenshots):** in the list a dot of 10 px in `online` on the picture of somebody who is online, with a ring in the colour of the row; a screen reader hears "Online" after the name. The dot has at least 4.07:1 against every background of a row. Nothing for everybody else, so the list stays quiet. The header of a 1-1 says it in words after the username: "Online", "Last seen 5 minutes ago", up to 6 days, then the date; the status is never cut off: a long username gives way, and when hardly anything of it would be left the status goes to the next line; "Offline" when nothing is known about the time. It counts on while the page is open. Without a connection, or for people whose status this user may not see, there is nothing, not even a space. Groups show nothing.
- **Hiding the own status (`FR-063`; approved in the same way):** the page `/status`, beside the list like "Đổi mật khẩu", both in the settings menu. One checkbox that is stored as soon as it is clicked, and a hint that it works in both directions. It shows only what the server has answered: after a failure the page says why and asks again, and while nobody knows the setting there is a sentence and a button to try again in place of the box.
- **Unread counts:** a number in `accent` beside the preview, which is in `ink` instead of `mute` then; a screen reader hears "2 unread messages". A message counts as read once it was on screen while its conversation was open and the page visible, not in a tab in the background, nor below what has been on screen.
- **People in groups:** names come from `GET /v1/conversations/{id}/members`, read when a group is opened and again when its `membership_version` changes. A name that is known stays after its owner has left; somebody unknown is "Thành viên cũ", "Former member" (interim value of `OQ-035`). The conversation list does not ask for the members of every group: while a group has not been opened, unknown senders in it are "Một thành viên", "A member".
- **Unread:** a line "N new messages" stays where the user stopped reading until the conversation is left. It marks what was new when the user came to the conversation, or back to the page; what arrives before their eyes gets no line. The number stays as it was then. When what they had read is not among the loaded messages, the line is there once it is.
- **Where a conversation opens (EM/PO, 2026-12-29; STORY-0507):** at its end when nothing is new or the new messages fit on the screen; with more of them, at the line "N new messages", near the top of the screen with a little of what was read before. When the messages at the line are not in the local store, they are loaded first (STORY-0508): on the first opening on a device, and after more than 1,000 missed messages. If that fails, a sentence says so with a button to try again, and nothing counts as read; it never opens at the end instead. The next messages load while somebody scrolls down, and a line below the last one says so while they are missing; a message is never shown as the next one after a gap, so messages on their way are at the end only. The place is decided once, after the first sync, because another device may have read them meanwhile; until then the stored messages are shown at the place that the store knows. It is not taken from somebody who has scrolled already, and nothing that arrives moves what is being read. Coming back to the page keeps the place of somebody who was reading further up; for somebody who was at the end the same rule applies as for opening. Sending goes to the end.
- **Empty and loading:** an empty screen offers the next action; loading shows the shape of the content, not a spinner: rows of the list, bubbles, the people in the details of a message.
- **Account screens** (sign-in, registration, links from emails, forgotten and new password): one sheet, at most 416 px wide, in the middle of the ground `account`. Logo, language and theme are at its top.
- **Forms:** the label is always visible above the input; an error is under its input and says what to do. Password fields have a button that shows and hides the password: a real button with a translated label, at least 24 × 24 px; the password is hidden again when the form is sent.

## 4. Tone of voice

Short, friendly, no blame, no exclamation marks. Buttons say what happens ("Tạo nhóm", "Create group"), not "OK". Vietnamese addresses the user as "bạn".

| Situation | vi | en |
|---|---|---|
| Offline | Đang mất mạng. Tin bạn viết sẽ tự gửi khi có lại. | You are offline. Your messages will be sent when you are back. |
| Failed message | Chưa gửi được. Gửi lại | Not sent. Try again |
| Message that is sent again by itself | Máy chủ tạm thời chưa phản hồi. Đang tự gửi lại… | The server is not responding right now. Sending again by itself… |
| Wrong sign-in (`FR-003`) | Email hoặc mật khẩu chưa đúng. Kiểm tra lại rồi thử lần nữa. | Incorrect email or password. Check both and try again. |
| Own message arrived, read (`FR-060`) | Đã nhận · Ánh đã xem | Delivered · Seen by Ánh |
| Read by every other member of a group | Mọi người đã xem | Seen by everyone |
| Read by some, more than 50 people (`BR-015`) | 45 người đã xem | Seen by 45 people |
| Online, last seen (`FR-062`) | Đang hoạt động · Hoạt động 5 phút trước | Online · Last seen 5 minutes ago |
| Hiding the status (`FR-063`) | Không ai thấy bạn đang hoạt động hay hoạt động lần cuối lúc nào. Bạn cũng không thấy trạng thái của người khác. | Nobody sees whether you are online or when you were last here, and you do not see theirs either. |
| Used or expired link (`FR-002`) | Đường dẫn này đã dùng hoặc hết hạn. Nhập lại email để nhận đường dẫn mới. | This link was used or has expired. Enter your email again to get a new one. |
| After registration (`FR-001`) | Nếu email này dùng được để đăng ký, bạn sẽ nhận một đường dẫn xác minh trong ít phút. | If this email can be used to register, you will receive a verification link in a few minutes. |

## 5. Avoid

- Gradients, glass effects, glowing shadows, any shadow besides the two of §2, cards inside cards, a coloured bar on the left edge of a card.
- A second accent colour, or the accent for decoration.
- Emoji as interface icons. Icons are 20 px outlines of 1.6 px, with a label for screen readers.
- Controls for features that do not exist yet, such as calls.

## 6. Pictures

Screenshots of the web client after STORY-0605 (2027-01-01); names and messages are invented. They took the place of the sketches of the direction "A2" under the same names. Six are still sketches of screens that are not built yet, approved on 2027-01-01: [new-group.png](./new-group.png), [group-details.png](./group-details.png), [group-pictures.png](./group-pictures.png), [notifications-question.png](./notifications-question.png), [notifications-settings.png](./notifications-settings.png) and [mute.png](./mute.png). "chat-core" is a working name (`OQ-031`).

| Screen | Picture | Story |
|---|---|---|
| Sign-in, with an error | [sign-in.png](./sign-in.png) | STORY-0304 |
| Registration with the email only, message about the link, page behind the link with password, display name and username | [sign-up.png](./sign-up.png), [verify-email.png](./verify-email.png), [set-name.png](./set-name.png) | STORY-0304 |
| Conversation, light and dark | [chat.png](./chat.png), [chat-dark.png](./chat-dark.png) | STORY-0315 |
| Conversation list on a phone, first use | [phone-list.png](./phone-list.png), [first-use.png](./first-use.png) | STORY-0315 |
| Offline, waiting and failed messages | [phone-offline.png](./phone-offline.png) | STORY-0305 |
| Pictures and files: conversation, dark with a group, chosen files, on their way and refused, viewer, profile picture, phone | [files.png](./files.png), [files-dark.png](./files-dark.png), [files-chosen.png](./files-chosen.png), [files-sending.png](./files-sending.png), [picture-viewer.png](./picture-viewer.png), [profile-picture.png](./profile-picture.png), phone: [phone-files.png](./phone-files.png) | STORY-0704 |
| The question about notifications, their settings, muting a group (sketches) | [notifications-question.png](./notifications-question.png), [notifications-settings.png](./notifications-settings.png), [mute.png](./mute.png) | STORY-0801, STORY-0803, STORY-0212 |
| New conversation with several people (sketch) | [new-group.png](./new-group.png) | STORY-0209 |
| Details of a group beside the conversation; its pictures and files (sketches) | [group-details.png](./group-details.png), [group-pictures.png](./group-pictures.png) | STORY-0210, STORY-0211, STORY-0206, STORY-0707 |

**Content and layout of the passwords, approved by the EM/PO on 2026-12-26** for part 2 of STORY-0104. "Đổi mật khẩu" is in the settings menu; after a reset the user signs in with the new password:

| Screen | Picture |
|---|---|
| Forgotten password: the form, with an error, and after sending. The text is the same whether the email has an account or not (`TH-11`) | [forgot-password.png](./forgot-password.png), [forgot-password-error.png](./forgot-password-error.png), [forgot-password-sent.png](./forgot-password-sent.png), phone: [phone-forgot-password.png](./phone-forgot-password.png), [phone-forgot-password-sent.png](./phone-forgot-password-sent.png) |
| New password behind the link of the email: the form, with an error, a used or expired link, and a `410` after an answer that was lost (the new password may be active already, as in the registration). The used or expired link shows as soon as it is opened (`OQ-037`) | [reset-password.png](./reset-password.png), [reset-password-error.png](./reset-password-error.png), [reset-password-expired.png](./reset-password-expired.png), [reset-password-uncertain.png](./reset-password-uncertain.png), phone: [phone-reset-password.png](./phone-reset-password.png), [phone-reset-password-expired.png](./phone-reset-password-expired.png) |
| After the reset: sign-in with a notice, because a reset ends every session. The link "Quên mật khẩu?" is the one of [sign-in.png](./sign-in.png) | [reset-password-done.png](./reset-password-done.png) |
| Change of the password while signed in, beside the list: the form, a wrong current password, done, and dark. Signing out the other devices is on by default (`FR-009`) | [change-password.png](./change-password.png), [change-password-error.png](./change-password-error.png), [change-password-done.png](./change-password-done.png), [change-password-dark.png](./change-password-dark.png), phone: [phone-change-password.png](./phone-change-password.png) |

Reactions come with STORY-0313; a field that searches the list, as in the sketch of the new group, has no story yet. Leave them out until their story; do not draw inactive controls.

## References

- W3C: [WCAG 2.2](https://www.w3.org/TR/WCAG22/); [ARIA23, `role="log"` for chats](https://www.w3.org/WAI/WCAG22/Techniques/aria/ARIA23.html).
- Chrome: [colour, contrast and forced colours](https://developer.chrome.com/docs/modern-web-guidance/guides/visual-design/color); web.dev: [`light-dark()`](https://web.dev/articles/light-dark).
- Considered, not used: Google's [DESIGN.md format](https://github.com/google-labs-code/design.md) (still changing) and [Design Tokens 2025.10](https://www.designtokens.org/tr/2025.10/) (made for exchange between tools; one CSS file needs none).

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-031` | What is the product called, and does the logo stay as sketched? | Account screens, emails, PWA manifest | "chat-core" and the sketched logo, each defined in one place | EM/PO; before the demo is public (STORY-0010) |
| `OQ-032` | May fonts under the SIL Open Font License 1.1 be used? | Be Vietnam Pro; the licence check in CI | **Closed at the review of the design rules (2026-12-25):** yes, for fonts only. The alternatives were system fonts, which look different on every system, and other open fonts: Roboto, Inter, Open Sans and Noto Sans have the same licence (`LICENSE` of the Fontsource packages 5.3 read) | EM/PO |
| `OQ-034` | How does the web client learn that a verification link is used or expired when it is opened? | `FR-002` shows the error when the link is opened. The API tells it only in the answer to `POST /v1/auth/verify-email` with password and names, so somebody with an old link fills in the form first | **Closed by the EM/PO (2026-12-25):** an endpoint that only checks a verification token. `POST` with the token in the body, never in the URL; it does not use up the link; the same `410` as `verify-email`; limited per address; contract first. If the check itself fails because of the network, the form is shown anyway. Built in part 2 of STORY-0304 as `POST /v1/auth/verify-email/check`; the answer also names the email, so that the client can sign in after the registration (F14) | EM/PO; STORY-0304 part 2 |
| `OQ-037` | How does the web client learn that a link for a new password is used or expired when it is opened? | `FR-005`. `POST /v1/auth/password/reset` tells it only in the answer to the new password, so somebody with an old link types one first: the same as `OQ-034`, but for the other link | **Closed by the EM/PO (2026-12-26):** an endpoint that only checks the link, by the same rules as `OQ-034`: `POST` with the token in the body, never in the URL; it does not use up the link; the same `410` as the reset; limited per address; contract first; without an answer the form is shown anyway. Built in part 2 of STORY-0104 as `POST /v1/auth/password/reset/check`, which answers `204` | EM/PO; STORY-0104 part 2 |

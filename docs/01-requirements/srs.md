---
title: "SRS: chat-core software requirements specification (Phase 1)"
status: approved
related:
  - ../00-product/prd.md
  - ../00-product/personas-and-jtbd.md
  - ./quality-attributes.md
  - ../02-architecture/rfc-0001-chat-core-design.md
---

# SRS: chat-core software requirements specification (Phase 1)

## Purpose & audience

| | |
|---|---|
| **What this document covers** | Turns the scope approved at G0 into testable functional requirements (`FR-xxx`), business rules (`BR-xxx`) and constraints (`CON-xxx`). It is the source for backlog stories and tests. |
| **Who reads it** | Engineers (implementation, writing tests); EM/PO (approves behaviour); QA Lead during design review. |
| **When to update** | When a feature's behaviour is added, removed or changed. Every change after G2 must come with updates to the related backlog and tests. |

The structure follows ISO/IEC/IEEE 29148 in lightweight form: each requirement has a unique ID, a user story, a MoSCoW priority, Given/When/Then acceptance criteria and a trace source (`JTBD`, `UJ`). Non-functional requirements are in [quality-attributes.md](./quality-attributes.md).

The keywords MUST / SHOULD / MAY follow RFC 2119 / RFC 8174.

## 1. General conventions for every FR

The following apply to every `FR` and are not repeated in each acceptance criterion:

1. **Authorization:** every operation on conversations, messages and files MUST check membership rights on the server. Accessing a resource without permission returns `404 Not Found` (not `403`) so that its existence is not revealed.
2. **REST errors** follow RFC 9457 Problem Details, with `type`, `title`, `status`, `detail`, `instance` and `trace_id`.
3. **Side effects over REST** (POST creation, operations with consequences) MUST accept an `Idempotency-Key`; repeating the same key returns the first result.
4. **Exceeding a rate limit** returns `429` with `Retry-After` (values in `BR-025`).
5. **Accounts that are suspended or have an unverified email** cannot use the application (`BR-003`, `BR-024`).
6. **Multiple languages:** messages shown to users go through the i18n layer (`FR-110`).

## 2. Functional requirements

Priority: **M** = Must · **S** = Should · **C** = Could.

### 2.1. Accounts and sessions

**FR-001. Register by email** · M · JTBD-07, UJ-01
*As a new user, I want to register with my email, so that I have my own account.*
- Given an unused email and a language, and nothing else, When the registration form is submitted, Then an account without a password is created in the `unverified` state and a verification email is sent.
- Given the email of a verified account, When registering, Then the response is identical to the success case (prevents account enumeration) and the email owner receives a message saying "someone tried to register with your email".
- Given the email of an unverified account, When registering again, Then the response is identical and another verification email is sent, within the limit of `FR-002`.

*Decided on 2026-12-25 (`OQ-030`), built in STORY-0109.*

**FR-002. Verify email** · M · UJ-01
*As a new user, I want to verify my email, so that I unlock all functions.*
- Given a verification link that is still valid (24 hours, `ASSUMPTION`), When it is opened and a password valid under `BR-002`, a display name and a username valid under `BR-001` are submitted, Then they are stored, the account becomes `active` and the link is used up. Whoever opens the link chooses the password, no matter who registered the email.
- Given a password on the breached password list or a username that is taken, When submitting, Then it is rejected with the reason and the link stays valid.
- Given an expired or used link, When it is opened, Then an error is shown and entering the email again is offered. At most 5 emails per hour are sent to an address; beyond that the response stays the same and nothing is sent.

*Decided on 2026-12-25 (`OQ-030`), built in STORY-0109.*

**FR-003. Sign in** · M · UJ-01
*As a user, I want to sign in with my email and password, so that I can use the app on a device.*
- Given correct credentials, When signing in, Then a new session tied to this device is created (`BR-026`).
- Given incorrect credentials, When signing in, Then a generic message "incorrect email or password" is shown, without distinguishing the cases.
- Given 10 consecutive failures for one account within 15 minutes, When trying again, Then the user must wait with increasing backoff; the account is not hard-locked (so that it cannot be abused to lock others out).

**FR-004. Sign out** · M · JTBD-07
- Given a signed-in user, When signing out, Then the current session is revoked, this device's realtime connection is closed, and the app's local data in the browser is deleted.

**FR-005. Forgotten password and reset** · M · JTBD-07
- Given any email, When a reset is requested, Then the response is always the same; if the email exists, it receives a single-use link valid for 1 hour.
- Given a successful reset, Then all other sessions are revoked and a notification email is sent.

**FR-006. Profile** · M · UJ-01
*As a user, I want to set and change a display name, username and avatar, so that others recognise me.*
- Given a new account, When its email is verified, Then the display name and the first username are set in the same step (`FR-002`); afterwards they are changed in the profile.
- Given a username valid under `BR-001` that nobody uses, When saving, Then the username is assigned.
- Given an avatar image, When uploading, Then the image goes through the same file checks as `FR-043`.

**FR-007. Session list** · M · JTBD-07, UJ-08
*As a user, I want to see the devices that are signed in, so that I can spot unfamiliar access.*
- Given several sessions, When the sessions page is opened, Then each session is shown with device name, browser, last activity time, and the current session marked. The approximate location by IP (country/city) is left out until there are real users (`OQ-036`).

**FR-008. Remote sign-out** · M · JTBD-07, UJ-08
- Given another session, When choosing "sign out", Then within ≤ 5 seconds that session loses API access and its realtime connection is closed (`QS-014`).
- When choosing "sign out all other devices", Then every session except the current one is revoked.

**FR-009. Change password** · M · JTBD-07
- Given the correct current password, When changing it, Then the new password takes effect, there is an option (on by default) to revoke all other sessions, and a notification email is sent.

**FR-010. Export personal data** · M · JTBD-07, UJ-08
*As a user, I want to download my data, so that I can exercise my right of access.*
- Given an export request, When processing finishes (`BR-022`), Then an email arrives with a link to a package containing the profile, conversation list, messages I sent, files I uploaded, sessions and settings.
- Given a request already in progress, When requesting again, Then no new request is created.

**FR-011. Delete account** · M · JTBD-07, UJ-08
- Given the password is re-entered, When deletion is confirmed, Then the account enters the `pending_deletion` state, all sessions are revoked, and the process in `BR-021` starts.
- Given `pending_deletion`, When signing in again during the grace period, Then the user is asked whether to cancel the deletion request.

### 2.2. Conversations

**FR-020. Find users** · M · UJ-01
*As a user, I want to find people by username, so that I can start talking.*
- Given a username that exists, is verified, is not suspended and has not blocked me, When searching for the exact username (case-insensitive), Then that person is shown.
- Given a search by partial username or email, Then there are no results (prevents directory harvesting).

**FR-021. 1-1 conversation** · M · JTBD-01, UJ-01
- Given no conversation with person B, When opening a chat with B, Then the conversation is created (`BR-004`).
- Given one exists, When opening it again, Then the same conversation opens (no duplicate, even if both sides open it at the same time).

**FR-022. Create a group** · M · JTBD-03, UJ-03
- Given a valid group name and a list of people to add, When creating, Then the creator is `owner` (`BR-007`), the others are `member`, and everyone sees the system message "X created the group".

**FR-023. Add members** · M · JTBD-03, UJ-03
- Given I am owner or admin and the group is below `BR-005`, When adding B, Then B sees the group, can only read messages from the time they were added (`BR-008`), and all members see a system message.
- Given B has blocked me, When adding B, Then the operation fails with the generic message "this person cannot be added".

**FR-024. Remove members and leave a group** · M · JTBD-03, UJ-03
- Given I am owner/admin, When removing B (per `BR-006`), Then B no longer receives or reads new messages, B's realtime connections stop receiving the group's events immediately, and B can still read the history up to the time of removal (`BR-008`).
- Given B was removed or has left, When B opens the group later, Then B sees edits and recalls of messages inside B's read window, the group name and picture as they were at the removal, and no member count (`BR-008`).
- Given I am a member, When leaving the group, Then the same applies to me.
- Given I am the owner and the group has other members, When leaving the group, Then ownership must be transferred first (`BR-007`).
- Given I am the owner and the only member, When leaving the group, Then I leave and the group becomes `archived` (`BR-007`; EM/PO, 2026-12-25; built in STORY-0204).

**FR-025. Change roles** · M · JTBD-03, UJ-03
- Given I am the owner, When promoting B to admin, demoting an admin to member, or transferring ownership to B, Then the role changes immediately and a system message is posted.
- Given I am an admin, When changing the role of another admin or the owner, Then it is rejected.

**FR-026. Edit group details** · S · JTBD-03
- Given I am owner/admin, When changing the group's name or image, Then all members see the change and a system message.

**FR-027. Conversation list** · M · JTBD-02, UJ-02, UJ-04
*As a user, I want to see conversations by latest message with unread counts, so that I know what to read.*
- Given conversations exist, When opening the app, Then the list is ordered by most recent activity, pinned conversations are on top, and archived conversations are hidden from the main list.
- Given a new message, Then the unread count follows `BR-013` and the conversation moves to the top within ≤ 1 second on every open device.
- Given a 1-1 conversation without messages, Then only the browser in which this user opened it shows it, until it has a message or the user signs out there (EM/PO, 2026-12-25).
- The list MUST use cursor pagination.

**FR-028. Mute a conversation** · S · JTBD-04, UJ-06
- Given any conversation, When muting it for 1 hour, 8 hours, 1 week or until turned back on, Then no push is received for that conversation during that time; the unread count is still shown, but dimmed.

**FR-029. Pin a conversation** · S
- Given the pin limit is not reached (`BR-029`), When pinning, Then the conversation is always at the top of the list on every device.

**FR-030. Archive a conversation** · S
- Given a conversation, When archiving it, Then it leaves the main list on every device and returns according to `BR-030`.

**FR-031. Message requests from strangers** · S · JTBD-06 · `BR-019`
- Given A and B have never had an accepted conversation, When A sends the first message to B, Then the conversation goes to B's "message requests" according to `BR-019`.
- When B accepts, or writes to A, Then the conversation enters the main list; When B declines, Then A is not told and the conversation is hidden from B.
- Given the request is not accepted, Then A sees that it waits for an answer and how many of the 3 messages are left; this looks the same when B has declined (EM/PO, 2027-01-01).
- Given B opens a request, Then A does not learn of it, pictures load only after a click, and links cannot be opened until B accepts (EM/PO, 2027-01-01).

**FR-032. Pictures and files of a conversation** · S · JTBD-05, UJ-05 (EM/PO, 2027-01-01)
- Given a group or 1-1 conversation, When opening its pictures or its files, Then those of all messages I may read (`BR-008`) are listed, newest first and by month, and can be limited to one sender.
- Given a picture or file in this list, When choosing "Show in conversation", Then the conversation opens at its message.
- Given its message was recalled, Then it is not in the list.

### 2.3. Messages

**FR-040. Send a text message** · M · JTBD-01, UJ-02
*As a user, I want to send a text message and know the server has received it, so that I can trust it will not be lost.*
- Given I am online, When sending a message, Then it appears immediately as "sending"; once the server has stored it durably (ACK), Then it becomes "sent" and has a `seq`.
- Given a resend with the same `client_msg_id` (because the ACK was lost), Then the server returns the message stored the first time and creates no duplicate.
- Given content exceeding `BR-009`, Then it is rejected with a clear error and the message is in the "failed, resend" state.
- Content MUST be displayed as plain text (all HTML escaped); only `http(s)` links are auto-detected.

**FR-041. Receive messages in realtime** · M · JTBD-01, UJ-02
- Given the recipient is online on one or more devices, When a new message arrives, Then all those devices receive it (latency target in `QS-001`) in `seq` order, without duplicates.
- Given the recipient receives a message with a `seq` greater than the expected `seq`, Then the client fetches the missing range before displaying it.

**FR-042. History and pagination** · M · JTBD-02, UJ-04
- Given a conversation with many messages, When scrolling up, Then further pages (≤ 50 messages) load by `seq` cursor, without duplicates or gaps.
- Given it is opened from a notification or search result, Then it jumps to that message and loads in both directions around it.
- Users only see messages within the range allowed by `BR-008`.

**FR-043. Send an image** · M · JTBD-05, UJ-05
- Given an image valid under `BR-012`, When choosing to send it, Then upload progress is shown; when it completes, the image message is sent as in `FR-040`; the recipient sees a thumbnail first and the full image when opened.
- Given the real file type (by content) differs from the declared type, Then it is rejected.
- Given the image has metadata (EXIF, GPS location), Then the copy stored for recipients has the metadata removed.

**FR-044. Send a file** · M · JTBD-05, UJ-05
- Given a file valid under `BR-012`, When sending, Then the recipient sees its name, size and type and can download it through a short-lived link.
- Given a user who is not in the conversation (or outside the `BR-008` range), When using the download link, Then it is refused.

**FR-045. Reply to a message** · S · JTBD-01
- Given message X in a conversation, When replying to X, Then the new message shows a short quote of X, and tapping it jumps to X.
- The quote names the person who wrote X, also when X is not loaded on this device.
- Given X has been recalled, Then the quote shows "message recalled".
- Given X is outside my read window (`BR-008`), Then the quote says that X is from before I joined, shows neither name nor content, and leads nowhere.

**FR-046. Reaction** · S · JTBD-01
- Given message X, When adding or removing an emoji (`BR-028`), Then all online members see the change in realtime; repeating the operation is idempotent.

**FR-047. Edit a message** · S · JTBD-01 · `BR-010`
- Given my text message is still within the edit window, When editing it, Then every device of every member sees the new content and an "edited" label.
- Given the window has passed or the message is not mine, Then there is no edit option and the API refuses.

**FR-048. Recall a message** · S · JTBD-01 · `BR-011`
- Given my message is still within the time limit, When recalling it, Then all members see "message recalled" instead of the content, attachments are deleted, and the order and sequence numbers do not change.
- Given I have recalled my own text message, When choosing "Write again" on the same page, Then its text is in the input, below what I was writing already. The text is kept only in the memory of the page: after a reload or a sign-out it is gone, and it is never offered for a message that an administrator removed (EM/PO, 2027-01-01).
- Given a message was removed through a report (`BR-011`), Then everybody sees "This message was removed because it breaks the rules", which does not look like a removal by an administrator of the group (EM/PO, 2027-01-02).

**FR-049. Display unsupported message types** · M · (Phase 2 extension requirement)
- Given the client receives a message with a `type` it does not know, When displaying it, Then the `fallback` content is shown as plain text; no error and no blank.

**FR-050. Automatic resend and offline queue** · M · JTBD-01, UJ-04
- Given I am offline or have not received the ACK, When sending a message, Then it is kept in a queue on the device (surviving page reloads) and resent automatically with the same `client_msg_id` when the network returns.
- Given a permanent send failure (e.g. membership lost), Then the message is in the "failed" state with the reason, and the user can delete it from the queue.
- The resend order MUST preserve the order of composition within a conversation.

### 2.4. Status

**FR-060. Sent / delivered / read** · M · JTBD-01, UJ-02
- Given a message I sent, Then "sent" is shown once acknowledged; "delivered" when at least one device of the recipient (1-1) or of every other member (group) has received it; "read" likewise with the read state (`BR-014`).
- The status MUST be derived from each member's `last_delivered_seq` and `last_read_seq`, not stored per message.

**FR-061. Who has read in a group** · S · `BR-015`
- Given a group of ≤ 50 members, When viewing a message's details, Then the lists of who has received it and who has read it are shown.
- Given a group of > 50 members, Then only the number of readers is shown.

**FR-062. Online and last seen** · M · JTBD-01
- Given user B shares at least one conversation with me (`BR-016`) and does not hide their status, Then I see B as online or "last seen X minutes ago".
- When B opens the app or closes the connection normally (signs out, or closes a tab that sends a close frame), Then B's status updates on my side within ≤ 10 seconds.
- When B's connection drops abruptly (network loss, browser killed), Then B becomes offline on my side within ≤ 75 seconds (60 s presence TTL plus the broadcast cycle; `ASSUMPTION`; revised after comment `RV-022`).

**FR-063. Hide status** · M · JTBD-07
- Given I turn on status hiding, Then nobody sees my online/last seen status, and I do not see other people's either (`BR-016`).

**FR-064. Typing indicator** · S · `BR-017`
- Given someone else is typing in the open conversation, Then I see a "typing" indicator within ≤ 1 second, and it disappears after 6 seconds without a new signal.

**FR-065. Who has reacted** · S · JTBD-01 (EM/PO, 2027-01-01)
- Given a message I may read in a conversation I am a member of, When looking at one of its reactions or at its details, Then I see who has reacted with what, in groups of every size.
- Given I am an outsider or a former member, or the message is outside my read window, Then the API answers `404`.

### 2.5. Multi-device

**FR-070. Several devices at once** · M · JTBD-02, UJ-04
- Given I am signed in on 2 devices, When a new message arrives, Then both receive it; When I send from device A, Then device B also shows that message on "my" side.

**FR-071. Synchronise read state** · M · JTBD-02, UJ-04
- Given a conversation is read on device A, Then the unread count on device B updates within ≤ 2 seconds (`QS-019`) and no push is sent for messages already read.
- The read state only increases, never decreases (`BR-014`).

**FR-072. Catch-up after losing the connection** · M · JTBD-02, UJ-04
- Given a device was disconnected for a while, When it reconnects, Then the conversation list, new messages, edited/recalled messages, reactions, membership changes and read state are updated correctly; no duplicates and no ordering errors.
- Given more than 1,000 missed messages in a conversation, Then the client loads the latest page and fetches older parts as the user scrolls (bounded catch-up).

### 2.6. Notifications

**FR-080. Enable Web Push** · M · JTBD-04, UJ-06
- Given a supporting browser, When the user taps to enable notifications (permission is never requested right after the page opens), Then the push subscription is stored and tied to the device.
- Given the subscription has expired or is rejected by the push service, Then the server deletes it automatically.
- Given the subscription endpoint is not HTTPS or its host is not on the list of allowed push services (those of Chrome/FCM, Mozilla, Apple, Microsoft; configurable), Then the subscription is rejected. The server never sends requests to an arbitrary client-supplied URL (prevents SSRF; added after comment `RV-017`).

**FR-081. Push when offline, with grouping** · M · JTBD-04, UJ-06 · `BR-020`
- Given I have no active device, When a new message arrives in an unmuted conversation, Then I receive a push; consecutive messages in the same conversation are grouped into one updating notification.
- Given I have closed or hidden the page less than 30 seconds ago, When a new message arrives and I neither come back nor read it, Then I receive the push at most about 30 seconds after the message.
- When tapping the notification, Then the right conversation opens at the right message.

**FR-082. Respect notification settings** · M · JTBD-04, UJ-06
- Given the conversation is muted or I have already read the message on another device, Then there is no push (or the old notification is withdrawn if the browser supports it).
- Given I turn off "content preview", Then the push contains only "New message from X".

### 2.7. Trust & Safety

**FR-090. Block a user** · M · JTBD-06, UJ-07 · `BR-018`
- Given I block B, Then B cannot send me 1-1 messages (B sees a generic error and does not know they are blocked), cannot see my online status, and cannot add me to groups.
- When unblocking, Then the restrictions no longer apply, and messages B sent while blocked are not delivered later.
- Given B is in a group with me, Then I see only how many messages B wrote, and their text after a click; quotes of them and the conversation list do not show it either (EM/PO, 2027-01-01).
- Given I have blocked people, When opening the list of them, Then I can unblock each one (EM/PO, 2027-01-01).

**FR-091. Report** · M · JTBD-06, UJ-07 · `BR-023`
- Given a message or user, When reporting with a reason (spam, harassment, illegal content, other), Then the report is recorded with a snapshot of the related content; I am offered the option to block that person.
- Given the report cannot be sent, Then what I have chosen and written stays; Given I have used up `BR-023`, Then I see when I can report again and can still block (EM/PO, 2027-01-01).

**FR-092. Prevent spam with rate limits** · M · JTBD-06
- Given a user sends more than `BR-025` allows, Then the request is rejected with `429`, and the client shows "you are sending too fast" and resends after `Retry-After`.

**FR-093. Administration: handle reports** · M · JTBD-08, UJ-07
- Given I am a platform administrator authenticated with multiple factors (`BR-027`), When opening the report queue, Then I see reports by status (`open`, `actioned`, `dismissed`), together for each reported person, with reason and number but without content; every action is written to the audit log.
- Given I open a person, Then I see the reported messages and what the reporters wrote. Messages before them come only when I ask for them, and those of people who are neither reported nor reporting only when I ask once more; only the reported person is named. Each of these requests is audited (`RV-020`; EM/PO, 2027-01-02).
- Given several reports about one person, When deciding, Then the decision counts for all that were shown, and not for one that came meanwhile; Given another administrator was faster, Then nothing is recorded and I see what they decided (EM/PO, 2027-01-02).
- Given a decision, Then I can take it back, except the removal of a message (EM/PO, 2027-01-02).
- Given new reports, Then administrators get an email with their number and a link, without names or content, at most one per hour (`ASSUMPTION`) (EM/PO, 2027-01-02).
- Given a report about my own chat account, Then I learn only that there is one; another administrator has to handle it. The system knows that account only if it was named when my administrator account was created (EM/PO, 2027-01-02).
- Given the chat, Then nothing there leads to the administration or shows that it exists (EM/PO, 2027-01-02).

**FR-094. Administration: suspend an account** · S · JTBD-08 · `BR-024`
- When suspending account B with a reason, Then B is signed out everywhere within ≤ 5 seconds, cannot sign in, and does not appear in search.
- Given B is the chat account of an administrator, Then it can be suspended like any other, and the administrator account stays (EM/PO, 2027-01-02).

**FR-095. Audit log** · M · JTBD-07, JTBD-08
- Given a sensitive action (successful/failed sign-in, password change, failed password change, session revocation, group role change, member removal, data export/deletion request, any administrative action), Then an audit record of who did what to which object, when, and from which IP/device is stored; the record contains no message content or passwords and cannot be modified through the application.

### 2.8. Search

**FR-100. Search messages** · S · JTBD-02
- Given a keyword with or without diacritics, When searching, Then matching messages are shown only from conversations and `seq` ranges I am allowed to read (`BR-008`); recalled messages do not appear.
- Given a word typed without diacritics, Then every form of it is found, newest first ("hop" finds "họp", "hợp" and "hộp"). Given a word typed with diacritics, Then only the same word is found ("họp" does not find "hợp"), and after those the messages in which it was typed without any ("hop") (EM/PO, 2027-01-02).
- Given I am still typing, Then results appear already, also for an unfinished last word; words in quotes are found only as a phrase. Words are not changed to other forms: "meetings" does not find "Meeting" (EM/PO, 2027-01-02).
- When searching everywhere (the default) or in one conversation, and limiting to a sender or to dates, Then a click on a result opens the conversation at that message, and one more click leads back to where I was (EM/PO, 2027-01-02).
- Given a request I have not accepted or have ignored (`BR-019`), Then its messages are not found. Given messages of a person I blocked in a group, Then one closed row stands in their place (`BR-018`) (EM/PO, 2027-01-02).
- Given messages outside my read window match, Then nothing shows that they exist, neither a number nor an empty page. What I search for is not stored (EM/PO, 2027-01-02).

**FR-101. Find a conversation by its name** · S · JTBD-02 (EM/PO, 2027-01-02)
- Given the field of `FR-100`, When typing the beginning of a word of a name, or a username, Then my conversations with it are shown above the messages by the same rule for diacritics, also those that the list has not loaded yet.
- Given the name of somebody whose request waits (`BR-019`), Then it is shown last, marked as a request and without its text.
- Given somebody I have never written to, Then this field does not find them: `FR-020` does.

### 2.9. Experience

**FR-110. Multiple languages** · S
- Given the browser language is `vi` or `en`, Then the interface uses that language; users can change it in settings; emails are sent in the chosen language.

Accessibility (WCAG 2.2 AA) is a quality requirement: `NFR-060`.

## 3. Business rules

Values labelled `ASSUMPTION` are starting values, accepted by the EM/PO as interim values at G0 (`OQ-008`), and can be adjusted through configuration.

| ID | Rule |
|---|---|
| `BR-001` | **Username:** 3–32 characters `[a-z0-9_.]`, not starting/ending with `.`, unique case-insensitively. Can be changed at most once every 30 days; the old username is held for 30 days before others can use it (`ASSUMPTION`). |
| `BR-002` | **Password:** 12–128 characters, any Unicode character allowed, no mandatory composition rules, checked against a breached password list (`ASSUMPTION`, to be checked against ASVS and NIST SP 800-63B in step 7). |
| `BR-003` | **Accounts with an unverified email** have no password and cannot sign in (`INV-02`); the only things possible are to open the verification link and to ask for another one by entering the email again. They cannot be found and cannot create or receive conversations. Accounts still unverified after 7 days are deleted. (Decided on 2026-12-25, `OQ-030`. A password stored by the registration before STORY-0109 cannot be used either and is replaced when the link is used.) |
| `BR-004` | **1-1 conversation:** exactly one conversation per unordered pair of users; no conversation with oneself. |
| `BR-005` | **Group:** at most 500 members including the owner; name of 1–100 characters. |
| `BR-006` | **Group permissions:** see table 3.1. |
| `BR-007` | **Owner:** every group has exactly 1 owner. The owner must transfer ownership before leaving, except an owner who is the only member: they may leave, and the group becomes `archived` (EM/PO, 2026-12-25; built in STORY-0204). When the owner's account is deleted, ownership passes to the longest-serving admin or, if there is none, the longest-serving member. A group with no members left becomes `archived` (read-only, nobody has access). |
| `BR-008` | **Member read window:** a member can read messages where `joined_at_seq < seq ≤ left_at_seq` (an empty `left_at_seq` means still a member). New members do not see history from before they joined. When someone is added again, the new window replaces the old one. A former member sees messages inside the window in their current state, including later edits and recalls; the group name and picture stay as they were when the member left, and the member count is not returned (EM/PO, 2026-12-25, `OQ-029`). Exception: when the group is archived (`BR-007`), people who left it earlier lose access to their part of the history too (EM/PO, 2026-12-26). |
| `BR-009` | **Message limits:** text ≤ 4,000 characters (Unicode code points); serialised `content` ≤ 16 KiB; ≤ 10 attachments per message (`ASSUMPTION`). |
| `BR-010` | **Editing:** only by the sender, only text messages, within 15 minutes of sending; no version history is kept; an "edited" label is shown (`ASSUMPTION`). |
| `BR-011` | **Recalling:** by the sender within 24 hours; a group's owner/admin can recall every message of a person in the group at any time: other people's (shown as "removed by an administrator") and their own (shown as recalled by the sender; EM/PO, 2027-01-01). A platform administrator can remove a message only through a report about that message, in a 1-1 too, at any time (EM/PO, 2027-01-02). Content and files are deleted; the message keeps its `seq` as a tombstone (`ASSUMPTION`). |
| `BR-012` | **Files:** ≤ 25 MB (`ASSUMPTION`). Allowlist by actual content (magic bytes): images JPEG, PNG, WebP, GIF; documents PDF, DOCX, XLSX, PPTX, TXT, CSV; archives ZIP. Images have EXIF metadata removed and thumbnails created. Non-image files are always downloaded as attachments and never displayed directly in the browser. |
| `BR-013` | **Unread count** = `conversation.last_seq − member.last_read_seq`, displayed as at most "99+". Sending a message advances the sender's `last_read_seq` to that message's `seq`. System messages count; recalled messages still count (a trade-off to keep the calculation O(1), see ADR-0010). |
| `BR-014` | **Receipt pointers only increase:** `last_read_seq` and `last_delivered_seq` are only ever updated upwards; reading up to `seq` N implies having received up to N. |
| `BR-015` | **Read details:** groups of ≤ 50 members have a per-person list; larger groups have only a count. |
| `BR-016` | **Presence:** only people who share at least one conversation see each other's online/last seen status. Hiding is mutual: whoever hides their status also cannot see others'. |
| `BR-017` | **Typing:** the client sends the signal at most once every 3 seconds; the indicator expires after 6 seconds; disabled for groups > 100 members (`ASSUMPTION`). |
| `BR-018` | **Blocking:** applies to 1-1 conversations, group invitations and presence. In a shared group both people remain members; the blocker's client collapses the blocked person's messages (they can be expanded). The blocked person is not told: a 1-1 message is refused with the same code and text for every reason that lies with the other person (they have blocked the sender, or their account is suspended, being deleted or deleted), and name and picture stay visible to them. The blocker does not write to them either until unblocking. No push is sent for their messages in a group; they still count as unread (`BR-013`), and they are not marked as read by themselves, because the group would see that (EM/PO, 2027-01-01). The search shows their messages in a group as one closed row at their place, and openly when it is limited to this person; a 1-1 with them is searched like any other (EM/PO, 2027-01-02). |
| `BR-019` | **Message requests** (Should): the first message between two people without an accepted conversation goes to the requests section; no push and no "read" receipt until accepted; the sender can send at most 3 messages before acceptance, in all: waiting brings no new ones. Members of a shared group are strangers too, because others can add somebody to a group; the request names the shared groups. Whoever writes to the sender has accepted. Conversations that have messages already when this is switched on stay as they are (EM/PO, 2027-01-01). The search does not find what a request says until it is accepted, only the name of its sender (EM/PO, 2027-01-02). |
| `BR-020` | **Push:** sent when the recipient has no active device (a realtime connection with the page visible within the last 30 seconds, reported by the client through the `activity` frame, ADR-0004), the conversation is not muted, the recipient has not blocked the sender (`BR-018`), and the recipient has not read up to that message. A recipient who is active when the message arrives is checked **once more 30 seconds later**: if they have no active device then, and all other conditions still hold, the push is sent. So whoever had the page visible after the message arrived gets none, and whoever had just left gets it up to 30 seconds late (`OQ-039`, EM/PO 2027-01-01). Grouped per conversation: at most 1 notification every 10 seconds per conversation, with later notifications replacing earlier ones (`ASSUMPTION`). Content preview is on by default and can be turned off by the user. |
| `BR-021` | **Account deletion:** 30-day grace period (`ASSUMPTION`); signing in during this time allows cancellation. After it expires: the profile, sessions, devices, push subscriptions and uploaded files are deleted; messages sent in shared conversations are kept and anonymised as "Deleted user"; the user leaves all groups according to `BR-007`. Data in backups expires with the backup lifecycle (ADR-0022). |
| `BR-022` | **Data export:** ready within ≤ 48 hours; download link valid for 7 days; at most 1 request every 24 hours (`ASSUMPTION`). |
| `BR-023` | **Reports:** capture the content of the reported message and up to 20 immediately preceding messages in the same conversation (which the reporter could already read). The reported person does not know who reported them. At most 20 reports per person within 24 hours (`ASSUMPTION`). A report of a person without a message captures no messages; in a 1-1 the client proposes the newest message of that person and shows it before sending (EM/PO, 2027-01-01). Pictures of the reported message are copied with the report, so that they stay when the message is recalled, and deleted 30 days after the report was closed (`ASSUMPTION`); those of the messages before it are not copied (EM/PO, 2027-01-02). |
| `BR-024` | **Account suspension:** all sessions are revoked, sign-in is impossible, and the account cannot be found; messages already sent are kept. Lifting the suspension restores sign-in. |
| `BR-025` | **Default rate limits** (`ASSUMPTION`, adjustable through configuration): sending messages 20/10 seconds per user and 60/10 seconds per conversation; creating new 1-1 conversations 30/hour; creating groups 10/hour; finding users by username 30/minute; searching messages 60/minute; uploading 60 files/hour; sign-in 10/15 minutes per account and 50/15 minutes per IP (only failures; per account counted apart for every address and for every device known to the account, because a stranger must not be able to lock an account for long, EM/PO, 2026-12-25; F01); WebSocket frames 20/second per connection. |
| `BR-026` | **Sessions:** one session per device; expire after 30 days of inactivity, at most 90 days from sign-in; at most 20 sessions per user, beyond which the oldest session is revoked (`ASSUMPTION`). |
| `BR-027` | **Administrator accounts** MUST use multi-factor authentication (TOTP); ordinary users have no MFA in Phase 1 (`OQ-011`). They are accounts of their own, with an email of their own: they cannot chat, nobody finds them, and a chat account never becomes one. The administration has an address of its own (ADR-0033). An account is created with a command on the server, which prints a link for choosing the password and setting up the codes: it works once and for 1 hour (`ASSUMPTION`). Another command gives a new link after a lost phone or password; there are no recovery codes and no reset by email. Every decision needs a code entered within the last 10 minutes. After 1 hour without use the administration asks for a code, and 24 hours after the sign-in the session ends (`ASSUMPTION`, after NIST SP 800-63B-4, AAL2); the session of the chat has nothing to do with it (EM/PO, 2027-01-02). |
| `BR-028` | **Reactions:** Unicode emoji only; each person can place several different emoji on a message; at most 20 different emoji per message. |
| `BR-029` | **Pinning:** at most 10 conversations per user. |
| `BR-030` | **Archiving:** an archived conversation returns to the main list automatically when a new message arrives, unless it is muted. |

### 3.1. Group permission matrix (`BR-006`)

| Operation | owner | admin | member |
|---|---|---|---|
| Send messages, react, reply | ✓ | ✓ | ✓ |
| Edit/recall own messages | ✓ | ✓ | ✓ |
| Recall other people's messages | ✓ | ✓ | |
| Recall own messages after 24 hours (`BR-011`) | ✓ | ✓ | |
| Add members | ✓ | ✓ | |
| Remove a member | ✓ | ✓ | |
| Remove an admin | ✓ | | |
| Promote/demote admins | ✓ | | |
| Transfer ownership | ✓ | | |
| Edit group name and image | ✓ | ✓ | |
| Leave the group | after transferring ownership, or as the only member | ✓ | ✓ |

Phase 2: `member_type` `bot` and `agent` will have their own permissions granted by the owner; the matrix above applies only to `member_type = user`.

## 4. Constraints

| ID | Constraint | Source |
|---|---|---|
| `CON-001` | One full-stack engineer fills every role | `TEAM` |
| `CON-002` | .NET backend (ASP.NET Core) | EM/PO, 2026-11-17 |
| `CON-003` | The only Phase 1 client is a responsive web SPA | `CLIENTS` |
| `CON-004` | Minimal infrastructure budget | Clarifying question 1 |
| `CON-005` | One region; servers in Vietnam or Singapore | Clarifying question 2 |
| `CON-006` | Comply with Vietnam's Law on Personal Data Protection at the design level; no actual legal procedures | PRD, section 1.1 |
| `CON-007` | IDs are UUIDv7 (RFC 9562), time is RFC 3339 UTC, REST follows OpenAPI 3.1, errors follow RFC 9457, realtime follows AsyncAPI 3.x | Prompt, sections 8.7, 11 |
| `CON-008` | Phase 2 (AI agents) must plug in by adding, without modifying the core | Prompt, section 3 |
| `CON-009` | No end-to-end encryption; the server can read content | Assumption A5, PRD |
| `CON-010` | Portfolio project: no real users at large scale; scale is demonstrated by load tests | EM/PO, 2026-11-17 |

## 5. Traceability summary

| JTBD | FR |
|---|---|
| JTBD-01 | FR-021, 040, 041, 045–050, 060–065 |
| JTBD-02 | FR-027, 042, 070–072, 100, 101 |
| JTBD-03 | FR-022–026 |
| JTBD-04 | FR-028, 080–082 |
| JTBD-05 | FR-032, 043, 044 |
| JTBD-06 | FR-031, 090–092 |
| JTBD-07 | FR-001–011, 063, 095 |
| JTBD-08 | FR-093–095 |

The full FR ↔ sequence diagram ↔ story ↔ test matrix is in `traceability-matrix.md` (step 9).

Count: 56 FRs (39 Must, 17 Should, 0 Could).

## Recommendations & future extensions

1. **Prioritise tests for `FR-040`, `041`, `050`, `072`** from M1 onwards: they are the "no loss, no duplicates, no ordering errors" promise, and the reconciliation tool in `success-metrics.md` verifies them.
2. **`FR-031` (message requests)** is the first candidate to cut if M3 is late; blocking and rate limits already cover most of the spam risk.
3. **Phase 2:** add a permission matrix for `member_type = bot/agent`, and requirements for action approval cards and streaming messages (`status = streaming`).
4. **MFA for ordinary users** (TOTP, then WebAuthn/passkeys) is the logical next security step after Phase 1.

## Open questions

| ID | Question | Impact | Interim value | Decision maker |
|---|---|---|---|---|
| `OQ-002` | Message requests from strangers: Must or Should? | `FR-031`, `BR-019` | **Closed on 2027-01-01:** Should; the first to cut if M3 is late | EM/PO |
| `OQ-011` | MFA: mandatory only for administrators (`BR-027`), or available to all users in Phase 1? | Identity scope, achievable ASVS L2 level | **Closed at G1:** administrators only | EM/PO |
| `OQ-029` | What does a former member see of changes after the removal: (a) edits and recalls of messages in the old read window, with their `mod_seq`; (b) the current title, picture and `member_count` of the group in the inbox? `BR-008` limits only which messages can be read | Privacy of the remaining members; `GET …/messages`, `GET /v1/sync/inbox` | **Closed at the review of STORY-0205 (2026-12-25):** (a) edits and recalls inside the read window stay visible; (b) name and picture stop at the removal, and the member count is not returned (`BR-008`). STORY-0203 built (b): `member_count` is no longer required in `ConversationSummary`, and the name and picture at the removal are stored. (a) is built together with edits (STORY-0310) and recalls (STORY-0311) | EM/PO |
| `OQ-036` | `FR-007` asks for an approximate location by IP (country/city) in the session list. Where does it come from? (a) A database file such as DB-IP Lite or GeoLite2: a new dependency with a licence of its own, attribution or an account, and updates every month. (b) A service that is asked for each address: sends addresses of users to somebody else, and costs or limits. (c) A header of a proxy in front (such as Cloudflare): only where such a proxy exists. (d) No location: change `FR-007` to device, browser and last activity. **Closed by the EM/PO (2026-12-26):** (d) until there are real users; then this is decided again, with (a) as the first choice. Licences and prices were not checked | `FR-007`; privacy (`ip_last` is confidential); the field `approx_location` of the contract | The list has no location, and the field is absent (STORY-0103) | EM/PO |
| `OQ-012` | Does a person removed from a group keep read access to the history up to their removal (`BR-008`), or lose all of it? | Read access, `left_at_seq` data | **Closed at G1:** read access up to removal is kept | EM/PO |

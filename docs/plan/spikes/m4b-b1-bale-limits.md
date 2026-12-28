# Spike M4B step B.1: callbacks, edits, files and rate limits of the Bale Bot API

- **Date:** 2026-12-28
- **Status:** the reference is read; the live check is waiting for a test bot
- **Question:** What do the bot flows of M4B (R-0021 FR-8, FR-9, FR-11) need to know about Bale's button callbacks, editing and deleting messages, file downloads and rate limits, which the [spike of step T.3b](m1t-3b-bale-bot.md) left open? Does ADR 0018 stand?
- **Method:** Bale's reference (https://docs.bale.ai/, updated 3 Dey 1405, newer than the one T.3b read), then a live test bot driven by `build/tools/BaleLimitsProbe.cs`.

## From the reference

| Question | Bale's reference | Effect on the design |
| --- | --- | --- |
| Callback answers | `answerCallbackQuery` takes `text` (0–200 characters) and `show_alert`; the button waits until it is called | An outcome can be shown without a new message; whether people see it is checked live |
| Old clients | Callbacks are answered in clients since Khordad 1404; a `callback_query_id` that begins with `1` comes from an older client that does not support the answer | An outcome must never be shown in the callback answer only |
| Editing | `editMessageText` (1–4096 characters), `editMessageCaption`, `editMessageReplyMarkup`; no time limit documented | Checked live |
| Deleting | Only messages less than 48 hours old; in private chats the bot's own and incoming ones | A flow cannot count on removing an older message |
| Files | `getFile` for files up to 20 MB; the link is valid for one hour | Above the 5 MB that a building may allow for a stored file (R-0017 FR-1) |
| Rate limits | The capacity to send is computed from how much people interact with the bot in private chats; no numbers; `retry_after` on refusal | Checked live, on a test bot only: the numbers of a bot in use will differ |
| Notifications | For messages outside an active conversation, and for bulk messages, Bale points to its business API: the same token at `https://tapi.bale.ai/business/bot<token>/`, with its own higher quota, paid per message; `sendMessage`, `sendPhoto` and `sendDocument` among its methods | Not needed to start: paid notifications are out of scope (R-0021). A base URL is all that would change |

## Live check

Not done yet.

# Spike M4B step B.1: callbacks, edits, files and rate limits of the Bale Bot API

- **Date:** 2026-12-28
- **Question:** What do the bot flows of M4B (R-0021 FR-8, FR-9, FR-11) need to know about Bale's button callbacks, editing and deleting messages, file downloads and rate limits, which the [spike of step T.3b](m1t-3b-bale-bot.md) left open? Does ADR 0018 stand?
- **Method:** Bale's reference (https://docs.bale.ai/, updated 3 Dey 1405, newer than the one T.3b read), then a live test bot driven by `build/tools/BaleLimitsProbe.cs` in a private chat with the owner's phone, in two runs. The probe's report holds no personal data.
- **Result:** ADR 0018 stands. No limit was found that the flows of M4B would reach; what they have to respect is in the last column of the tables.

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

## Live check (2026-12-28)

One phone with a current client, long polling.

| Check | Observed | Effect on the design |
| --- | --- | --- |
| Time to answer a press | Accepted at once; refused when sent 3, 6, 10, 15 and 20 seconds after the update came: `400 … query is too old and response timeout expired or query ID is invalid`. The limit is below 3 seconds; the exact value was not measured | The bot answers a press before any other work, as `PlatformBot` does since T.3b, and a refused answer is no error of the flow |
| Text in the answer | With `show_alert` the person saw a box to close; without it the call succeeded but no short note was seen, in either run | Outcomes are sent as messages or edits, never only as the answer |
| Fast presses | Five presses asked for on an unanswered button: one update came. The person said the button could still be pressed | The client seems to hold repeated presses back, which is no guarantee: the record's own idempotency still decides (R-0021 AC-5) |
| Callback data | 64 bytes arrive whole, in Persian too; 65 bytes, over the documented limit, were accepted as well | Stay within 64 bytes; Bale does not catch a mistake here, so our adapter should |
| Edit | The same text again is accepted; an edit without `reply_markup` removes the buttons; `editMessageReplyMarkup` with an empty keyboard removes them too | A decided claim is closed by editing its message without buttons. An edit that should keep them sends them again |
| Length | 4096 characters are sent, 4097 refused: `400 … message is too long` | Long lists are cut into pages |
| Message that is gone | Deleting it again, editing it, or an unknown ID: `404 … message not found` | Treated as done for a delete, and answered with a new message for an edit. `BotApiChannel` counts only 400 and 403 as permanent, so B.2 adds 404 for these calls |
| Files sent by the bot | 5 MiB, 20 MiB and 20 MiB + 1 byte are sent, and `getFile` and the download accept all three, with the right `Content-Length` | The documented 20 MB is not a sharp limit; far above our 5 MB in any case |
| Download speed | From the development machine 66 KB/s for a whole 5 MiB file, and between 60 KB/s and 1 MB/s for the first MiB of others; files of 100 to 220 KB took 1.4 to 2.9 seconds | A download can take most of the 3 seconds of R-0021 NFR-3: the bot confirms the receipt of a file first. To be measured again from the production server |
| Photo | One size only, 1080 pixels wide and about 100 KB, in both `photo` and `document`, with the same bytes; the caption comes in `caption` | Photos fit the 512 KB of R-0017 FR-1 as they are |
| Photo sent as a file | `document` only, unchanged (it begins with an EXIF header, so it may carry a location) | It goes through the same image cleaning as an upload on the site |
| Two photos at once | Two updates with the same `media_group_id`, no text saying how many belong together | A claim takes one receipt: the first photo is used, and the person is told so for the next |
| PDF | `mime_type` was `?/?`; downloads always say `application/octet-stream` | The type is read from the file's signature only (R-0017 FR-1) |
| `file_size` | In every update with a file, and equal to the downloaded size | A file over the limit is refused before it is downloaded |
| Sending rate | 60 messages one after the other in 9.8 seconds and 10 at the same time, 30 edits in 4 seconds, 70 deletes in 10.4 seconds: none refused | No need to pace the outbox beyond one message at a time; it keeps honouring `retry_after` |

## Not answered

- **The real rate limit.** No refusal was seen, so the shape of one (`429`, `retry_after`) is known from the reference only. The quota depends on how much people use the bot; this chat was active, while notifications go to people who may not have written for weeks. Refused messages in the outbox should be visible to the administrator (B.2), and the business API is the way out if they become common.
- **Messages older than 48 hours:** no old message was at hand, so editing or deleting one, and pressing its button, was not tried. A flow falls back to a new message.
- **A file over 20 MB sent by a person:** no update arrived within the five minutes the probe waited. The owner reported that uploading was very slow, so the upload had probably not finished; this was not tried again. Refusing by `file_size` covers such a file if it does arrive. For the flows: an update comes only after the upload, which can take minutes, so a claim that waits for its receipt must not expire quickly. A photo of about 100 KB is the easy way, and the bot's text should suggest it.
- **Older clients** without callback answers were not at hand.

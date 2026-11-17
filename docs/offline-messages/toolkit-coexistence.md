# Moving between the website toolkit's offline page and the built-in service (stub)

> **This page is a stub.** Brief 37 stage 4 writes the whole guide (moving to the built-in service, moving back, what the upgrade does to the table, the page's hazards, the `OfflineMessageURLCompat` option). The one section
> below is written now because the review of stage 2 found a hazard the guide must not leave out.

## Moving back to the toolkit's page: drain first

The page and the service share the `offlines` table, but **a message the service stored is not safe for the page to read**. The service stores text as it was sent, raw `<` and `&`; the page stores `&lt;` for `<` and
builds its reply to the region by joining strings with the stored text unescaped. A service row that contains a `<` (`<3`, `<b>`, a URL in angle brackets) or a bare `&` makes the page's reply not well-formed XML; the region then
gives up on the whole reply and the page **deletes every row of that agent**, delivered or not.

So, before pointing the regions back at `OfflineMessageURL` (the page):

1. Stop sending new messages to the service: remove `OfflineMessageService` from every region's `[Messaging]` (or stop the service), so nothing new is stored.
2. **Drain.** Wait until every waiting message has been delivered, or has expired (30 days a plain message, 90 a friend or inventory offer, invitation or notice, 7 a message from an object), or delete what an operator decides to
   lose. `GET /offline/v1/stats` (`stored`, `claimed`, `exhausted`) says what is left; `SELECT COUNT(*) FROM offlines WHERE expiresAt IS NOT NULL` counts the service's rows.
3. Only then run the page. If a message must move across with rows waiting, convert the text once with the service stopped (see "The website toolkit's offline page" in [api.md](api.md)); that is an operator's decision and nothing runs it.
4. Never run the page and the service against one table at the same time: the page ignores claims and expiry and deletes every row of an agent it is asked for.

Moving the other way (from the page to the service) loses nothing: the rows the page wrote are served with their `&lt;` undone and expire at their timestamp plus the system time to live.

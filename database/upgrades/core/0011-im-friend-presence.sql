-- Core upgrade 11: the instant-message bridge's view of who a resident may see online (handoff brief 41 stage 2 item 2; ADR messaging/0001, docs/in-world-messaging.md section 10).
--
-- Presence for friends on a resident's phone needs two things the bridge must not be granted tables for: whether a friend is online (`agents.agentOnline`, in a table that also holds the
-- session ids, the secure session ids and the addresses of every logged-in agent) and who a resident's friends are (`userfriends`, the whole friend graph of the grid). This view is the
-- one question the bridge asks, answered where the data is, so its database account is granted `SELECT` on the view, on `im_account_state` and on `im_links` and on no base table but
-- `mutelist`:
--
--   ownerId, friendId   a friendship the grid's own friends list shows to `ownerId`: BOTH directions exist in `userfriends` (the friends query of `MySQLUserData.GetUserFriendList`
--                       joins a row to its opposite row; a one-sided row is a friendship offer that was never completed and is not a friend).
--   username, lastname  the friend's two name words, as `users` holds them (the bridge makes the contact address from them).
--   online              1 only when the friend is logged in (`agents.agentOnline`) AND has granted `ownerId` the right to see them online (`FriendRights.CanSeeOnline`, the bit 1 of the
--                       friend's `friendPerms` towards `ownerId`, the same test the messaging server and the friends module make). A friend who did not grant it is never online here, so the
--                       bridge cannot tell the resident's phone what the viewer would not show.
--
-- `agentOnline` is as accurate as the grid's own presence (a viewer that crashed leaves the row online until the region logs the agent out: docs/in-world-messaging.md section 10 says how
-- long that was measured to take). `SQL SECURITY DEFINER` (the default): the view reads the base tables as the account that ran this upgrade. Nothing existing is changed and no row is
-- written; `CREATE OR REPLACE` makes the script safe to run twice. `ImFriendPresenceViewTests` holds the view to these rules.

CREATE OR REPLACE SQL SECURITY DEFINER VIEW `im_friend_presence` AS
SELECT
  `a`.`ownerID` AS `ownerId`,
  `a`.`friendID` AS `friendId`,
  `u`.`username` AS `username`,
  `u`.`lastname` AS `lastname`,
  IF((`b`.`friendPerms` & 1) <> 0 AND IFNULL(`g`.`agentOnline`, 0) <> 0, 1, 0) AS `online`
FROM `userfriends` AS `a`
JOIN `userfriends` AS `b` ON `b`.`ownerID` = `a`.`friendID` AND `b`.`friendID` = `a`.`ownerID`
JOIN `users` AS `u` ON `u`.`UUID` = `a`.`friendID`
LEFT JOIN `agents` AS `g` ON `g`.`UUID` = `a`.`friendID`;

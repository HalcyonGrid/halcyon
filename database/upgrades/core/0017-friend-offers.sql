-- Core upgrade 17: pending friendship offers (handoff brief 20 session B item 3, docs/invitations.md).
--
-- One new table, utf8mb4 with utf8mb4_unicode_520_ci from the start. Until now a friendship offer left no trace in the grid: the offer's instant message carried the offering agent's id as its
-- transaction id, and an accept that named any id made the two accounts friends, whether or not an offer had ever been made. A friendship now needs an offer on record, and the one who
-- answers it can only answer the offers made to them. The record is kept here, in the core database, so that every region reads the same offers (the offer is made in one region and answered in
-- another, or after the recipient has been away a month).
--
-- Columns:
--
--   to_agent_id     the account the offer was made to (`users`.`UUID`): the only account that can accept or decline it. Part of the primary key.
--   from_agent_id   the account that made the offer. Part of the primary key: one offer from one account to another at a time; a second offer only renews the first.
--   offered_at      when the offer was made or last renewed, seconds since the epoch from the database's UNIX_TIMESTAMP(): every region reads one clock. An offer older than
--                   `[Friends] OfferTtlDays` of the region that reads it is not an offer any more.
--
-- An accept or a decline removes the row in the same statement that checks it (a conditional removal keyed on both accounts and the age, and the number of rows removed is the
-- answer), so an offer is answered once whatever number of regions or requests race for it. A recipient holds at most `[Friends] MaxOffersPerAgent` (200) offers, and an account has at most as many outstanding: the oldest goes when a new one
-- arrives. The website toolkit does not know the table; no row is written and nothing existing is changed. Safe to run twice (CREATE TABLE IF NOT EXISTS).

CREATE TABLE IF NOT EXISTS `friend_offers` (
  `to_agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `from_agent_id` char(36) CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_520_ci NOT NULL,
  `offered_at` int unsigned NOT NULL,
  PRIMARY KEY (`to_agent_id`, `from_agent_id`),
  KEY `friend_offers_offered_at` (`offered_at`),
  KEY `friend_offers_from_agent` (`from_agent_id`, `offered_at`)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_unicode_520_ci;

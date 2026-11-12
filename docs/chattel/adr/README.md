# Architecture decision records

These records describe significant decisions evidenced by the repository history. ADR 0000 establishes the convention; the remaining records were backfilled from history through `40a9c99`. Historical dates refer to the relevant commits, not the date of writing. Evidence is linked by commit ID or repository path so the reasoning can be checked with Git. The list is selective, not an assertion that every past decision is known.

- [0000. Record architecture decisions](0000-record-architecture-decisions.md)
- [0001. Arrange asset servers in serial groups of parallel servers](0001-series-parallel-asset-servers.md)
- [0002. Keep asset utilities separate from the communications library](0002-separate-asset-tools.md)
- [0003. Allow applications to provide local asset storage](0003-pluggable-local-storage.md)
- [0004. Let applications choose their logging library](0004-logging-facade.md)
- [0005. Track unfinished upstream writes for recovery](0005-persist-unfinished-writes.md)
- [0006. Leave configuration parsing and connector creation to applications](0006-application-owned-configuration.md)

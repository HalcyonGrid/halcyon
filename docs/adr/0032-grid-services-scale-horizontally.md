# 0032. Every grid-side service other than a region scales horizontally

- Status: Accepted
- Date: 2026-11-16
- Decided by: the owner
- Refines: 0028 (the health endpoints and the orderly stop a balancer relies on), 0029 (the rules for a new service gain a scaling rule)

## Context

Halcyon's grid-side processes were written as single copies. The user, grid and messaging servers come from software that ran one of each; the services built since (Aperture, ADR 0027; the inventory service, inventory/0002; the admin API listener, ADR 0031) were designed as one per host or "one per grid, or several", with no rule that says what "several" has to mean. ADR 0029 decides which jobs may leave the region process and how a viewer reaches them; it does not say how many copies of a service a grid may run. An operator who wants more capacity, or to restart a service without a gap, or to run a service on Kubernetes (ADR 0028) with more than one replica, needs an answer that holds for every service and not one that has to be found service by service.

On 2026-11-16 the owner set the principle:

> Every grid-side service other than a region simulator must be horizontally scalable: several instances of the same service run behind a load balancer, and the grid behaves the same.

A region process is exempt, because it is inherently singular: one process owns one region, its scene and its viewer circuits (ADR 0029 point 3). Everything else in a grid is a service in this sense: the user server, the grid server, the messaging server, the inventory service, Aperture, the admin API and any service built later. Where the code does not meet the principle today, [`docs/scaling.md`](../scaling.md) lists what breaks and what it would take.

"Behaves the same" is a statement about what a viewer, a region, an operator's tool or the website toolkit can observe. Two instances behind a round-robin or least-connections balancer, with no affinity, must give the answers one instance would give, within bounds the service states.

## Decision

1. **Any instance can answer any request.** A service holds no state that only one instance may hold. A request is not tied to the instance that served the one before it: not by a session in memory, not by an object a previous request left in a field, not by a connection a client opened earlier. Where a client keeps a long-lived connection to a service, the connection is to one instance, and the service says what a client does when that instance goes away (reconnects, and nothing is lost that the client cannot recover).

2. **Shared state lives in the database or a shared store.** What more than one instance must see goes in MySQL (the grid's database already) or, when it is needed and exists, the RESP-compatible store of ADR 0019. It does not live in memory with a promise that the others will be told. State that is derived and cheap to rebuild may be held per instance (point 4).

3. **A job that must run once says how.** A timer, a sweep, a queue consumer or a start-up step that must not run on every instance states, in the service's documentation, which of these makes it safe, in this order of preference:
   - **idempotent:** running it on every instance gives the same result as running it on one (the work is bounded, and two runs at once do not conflict);
   - **shared by claiming:** each run claims its work in the shared store with an atomic statement (a row update that returns the number of rows changed, or a database lock with an expiry), so exactly one instance does each unit;
   - **designated by configuration:** one instance is told to run it (`run_<job> = true`) and the service is correct, only degraded in a stated way, while none does. This is the last resort, because an operator has to keep it true.

4. **A cache is allowed only with a stated bound, and one that works across instances.** An in-process cache is permitted when the service documents the longest a viewer, a region or an operator can see a stale answer from it, and that bound holds with several instances, each with its own copy. A cache that needs invalidating needs an invalidation that reaches every instance (a version or timestamp read from the shared store, or a lifetime short enough to be the bound); "the writer clears its own copy" is not enough, because the writer is one instance of several, or a region. A cache whose staleness would change what a viewer shows beyond the stated bound is not allowed. AGENTS.md rule 7 (no asset caching in the simulator) and the version rule of inventory/0002 (point 8, item 4) are examples already written.

5. **Capability and session URLs work through a balancer.** A URL a service hands a viewer or a region is built from a configured public address (the balancer's), never from the instance's own host name or port. Whatever the URL names (a capability, a session, an upload) must be answered by any instance: its meaning is in the URL and the shared state, or every instance has been told (point 7). A service that builds such URLs has a `public_url`-style setting (ADR 0030, when it lands, makes this uniform).

6. **A stop is graceful, and a balancer can tell.** On SIGTERM or SIGINT an instance turns `/health/ready` to 503 first, finishes the requests it has, then exits with 0 (ADR 0028 point 5), so a balancer or Kubernetes stops sending it traffic before it goes. The three health endpoints are polled by the balancer: liveness, start-up and readiness, answering as ADR 0028 and AGENTS.md rule 10 say, and reading only state inside the process. A service's grace period is longer than its longest request. An instance is ready when its own process can answer. A service whose instances are filled by pushes (point 7) cannot know from inside whether its peers' state has reached it, so it states the time a new instance needs to be complete and how a client behaves until then; readiness never probes a peer or the database.

7. **A service whose state is inherently per instance meets the principle by one of two patterns.** Aperture is the example: it holds, per viewer, a registered capability and a bandwidth throttle that a region sets, and its throttle and pause state belong to the process that sends the bytes.
   - **Control fan-out and re-sync.** The party that owns the state (the region) sends every control call to every instance, so every instance can answer every request, and sends it again on a schedule (renewal with a lease) and whenever an instance appears or comes back, so a new or restarted instance is complete within a stated time. The service documents that time; until it passes, an instance may answer "unknown" for a capability another instance knows, and the balancer must not send traffic to it (point 6) or the client must retry. An instance's address is configured on the owner (a list), or found by name resolution.
   - **Routing by a consistent hash** of the identifying part of the URL (the capability ID), so that one instance holds a given registration and the balancer always reaches it. The owner sends control calls to the instance the same hash picks. This needs a balancer that can hash a path segment (Kubernetes ingress controllers and most proxies can); it avoids fan-out and costs the registration when that instance fails, which the owner then re-sends to the instance the hash now picks. A service uses this pattern only if it states how it behaves when the set of instances changes.
   A service chooses one and says which. Neither is a reason to put per-instance state where another instance would have to ask for it.

8. **A brief states its scaling position.** Every brief that adds or changes a grid-side service has a line "scaling:" with one of three values, and a sentence if it is not the first:
   - `scaling: stateless`: no state of its own beyond configuration; any number of instances;
   - `scaling: shared-state`: its state is in the database or the shared store, with the points above for caches and jobs;
   - `scaling: per-instance with fan-out`: point 7, with the pattern named and the time to completeness stated.
   A service whose brief says nothing is read as not meeting the principle, and the audit in [`docs/scaling.md`](../scaling.md) lists it.

## What this does not require

- **Regions.** A region simulator is exempt. Several regions run, each its own process, but that is a different thing from several instances of one service.
- **A particular balancer.** The principle is that a balancer can be put in front; the test grids use one (an overlay, not the default), and an operator uses whichever they already run (a cloud load balancer, Kubernetes, HAProxy, Caddy, nginx). Affinity ("sticky sessions") is not required and a service must not need it. If an operator adds it, nothing may depend on it.
- **Autoscaling.** A service may be run as one instance, and the default Compose grid does so. The principle only means that running two is correct. It says nothing about when to add one.
- **Several databases or a clustered database.** MySQL is the shared store; making it highly available is the operator's concern.
- **Everything at once.** The audit shows where services fall short today, and the order of the work is the owner's. The inventory service is first (the rest of this record's Consequences); a service that is known not to meet the principle says so in its own documentation until it does.

## Consequences

- AGENTS.md gains a rule, "Grid-side services scale horizontally", in its list of rules that are easy to break; ADR 0029's rules for a new service (point 5, whose "stateless where it can be" this record makes a requirement) are read together with this one; `docs/architecture.md` gains a "Scaling" section that says where each process stands; `docs/containers.md` describes the overlay that runs two copies of the inventory service behind a balancer.
- [`docs/scaling.md`](../scaling.md) is the audit: for each non-region process, the state it holds, what breaks with two copies behind a round-robin balancer, and the work to fix it, estimated so briefs can be written. It is a snapshot of one day; the table in it is updated when a service changes.
- The inventory service is made load-balanceable first. Its registrations stay in memory with control fan-out and re-sync (inventory/0002 point 6), which is point 7's first pattern, so that decision stands and is stated as a scaling position, `per-instance with fan-out`.
- **Note (2026-11-16, ADR 0034):** the owner then moved the inventory service's registrations into one shared store per grid (a Valkey or Garnet, the one the admin API's tokens use), so its position is now `shared-state` and the previous bullet is history (inventory/0003's amendment). Point 2's "shared state in the database" has a second home, and the rule that follows from it is ADR 0034's: **a grid that runs more than one copy of any service needs one such store**; one copy of everything needs none. A cache over it has the stated bound that point 4 asks for (`registration_cache_seconds`), and no probe reads it (point 6).
- A service that keeps a cache today (the user server's profile and agent caches, the region's grid caches) either gets the bound and the cross-instance invalidation point 4 asks for, or says it does not meet the principle. Some of this is large (the user server holds a good deal in memory; the messaging server's presence table is its whole job). The audit sizes it and does not hide it.
- A new service costs a little more to design: its brief names a position, and its tests include two instances behind one database where a state is shared. In return the question "can we run two" has one answer for every service.

## Evidence

- ADR 0028 (health endpoints, `SIGTERM`), 0029 (what moves out, and its rules for a new service), 0027 (Aperture's control protocol, point 7's example), 0019 (the shared store); inventory/0002 points 5, 6 and 8 (the lease, the registrations, the version rule); AGENTS.md rules 7, 10 and 11.
- The owner's statement of the principle, 2026-11-16, quoted above.
- The state each service holds today is in [`docs/scaling.md`](../scaling.md), with the files and lines it was read from.

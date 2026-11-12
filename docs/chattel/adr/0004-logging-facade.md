# 0004. Let applications choose their logging library

- Status: Accepted (retrospective)
- Date: 2018-01-09

## Context

A direct dependency on log4net constrains applications that already use another logging system.

## Decision

Replace the direct log4net dependency with the embedded LibLog facade so Chattel can use a compatible logging provider selected by the host application.

## Consequences

Consumers have more freedom in their logging stack. Logging compatibility and provider detection depend on LibLog's supported providers and runtime setup; the facade itself becomes code maintained in the repository.

## Evidence

- `65ab513` removes the log4net dependency, adds `Source/Chattel/LibLog.cs`, and states that users can choose their own logging library.
- The README describes logging provider detection.

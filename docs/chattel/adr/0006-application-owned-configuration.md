# 0006. Leave configuration parsing and connector creation to applications

- Status: Accepted (retrospective)
- Date: 2018-02-03

## Context

The Nini-based configuration constructor both introduced a dependency and created server connectors whose ownership and disposal were unclear. Its removal commit identifies potential memory leaks and connectors not closing properly.

## Decision

Remove the Nini constructor and dependency. Applications parse their own configuration and supply constructed `IAssetServer` instances to `ChattelConfiguration`, including the desired serial/parallel grouping. Server implementations were subsequently made public.

## Consequences

Applications gain control over configuration and connector lifetimes but must perform parsing, construction, and appropriate disposal themselves. Removing the constructor is a breaking API change, including for users of the earlier INI server syntax.

## Evidence

- `4c39b09` removes the constructor and explains the dependency and ownership concerns.
- `26c2669` makes server implementations public; `Source/Chattel/ChattelConfiguration.cs` accepts server instances and `IAssetServer.cs` defines a disposable connector.

# Halcyon.Whip.Client

Client library to access the WHIP asset server from .NET. Targets .NET 10 and .NET 11.

It was developed in `HalcyonGrid/whip-dotnet-client` and moved into the Halcyon repository
with its history (ADR 0026), next to Chattel, which uses it. Version 2.0.0 is the 2018
rename of `InWorldz.Whip.Client` (last published as 1.1.0.6): change `using
InWorldz.Whip.Client;` to `using Halcyon.Whip.Client;`.

Architecture and historical context are recorded in `docs/whip-client/adr` in the Halcyon
repository (cited as `ADR whip-client/NNNN`). Build, test and release steps are those of
Chattel: see `docs/chattel/releasing.md`. Licence: Apache-2.0, see `LICENSE`.

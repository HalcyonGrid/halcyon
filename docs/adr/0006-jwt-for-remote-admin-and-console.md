# 0006. JWT for remote admin and remote console, with a hand-written implementation

- Status: Superseded by 0019
- Date: 2016-09-08 (implementation chosen); 2017-03-06 (extended to remote admin)
- Recorded: 2026-11-11, retrospectively from git history

## Context

Two management interfaces let an operator control a running region. The remote console (`OpenSim/Framework/Console/RemoteConsole.cs`) takes a user name and password for a local maintenance user at `/StartSession/` and then a session. Its Swagger spec, `doc/remote_console.swagger.yaml`, says of the password field "(really... This needs to be done differently.)". The remote admin interface is XML-RPC (`InWorldz/InWorldz.RemoteAdmin`), documented by a Swagger spec added on 2016-07-04 (669e8a8a, "a near generic XMLRPC spec"). Neither had token-based authentication.

## Decision

Operators authenticate once to the User Server and receive a signed JSON Web Token, which regions then verify with a public key. This was built in 2016 and 2017:

- 2016-08-16 to 08-17 (David Daeschler): documents and first classes for "JWT user auth" (`doc/JWT Authentication/UserAuthentication.gliffy` is the flow diagram; db9b69aa).
- 2016-09-04 to 09-13 (Ricky Curtice, branch `jwt-remote-console`, merged as PR #273 and #274): a JWT endpoint and gateway in the User Server (`JWTUserAuthenticationGateway`, `JWTAuthenticator`), then the remote console accepting tokens (fd20b3ce, 2016-09-10, "The region's remote console now is accessible via JWT auth"). Code moved to its own library, `InWorldz.JWT` (1b046d99). bce80a22 (2016-09-13) made it optional: it is only on when the configuration has a `[JWT]` section with `enabled = true`.
- 2017-02-10 and 2017-03-06 to 03-07 (Michael Heilmann, from the M-O-S-E-S project, PR #341 and #342): signature validated before the token is decoded (739d936e), and JWT added as an additional authentication path for the remote admin (9ed08780).
- 2017-03-19 (Ricky Curtice, PR #345 and #348): the User Server also issues tokens for remote admin (666f2532), using the same user level as the remote console, and the certificate paths became configuration (8d45b22e). The sample ini names `SSLCertFile` as the "Path to public key for verifying JWTs", and `doc/JWT Authentication/CreatingSelfSignedCert.txt` gives the `openssl` steps for a self-signed certificate.

Signing is RSA with SHA-256 over an X.509 certificate (`JWTSignatureUtil`).

### Hand-rolled implementation, not a package

The first version used a package. c3b3333b (2016-08-17, David Daeschler) added the NuGet package `JWT` version 1.3.4 to `OpenSim/Framework/Communications/packages.config` alongside the first classes. On 2016-09-08 Ricky Curtice began "Rolling my own JWT" (424ceb7b): `JWTSignatureUtil` and, within days, `JWToken` and `PayloadOptions`. On 2016-09-11 he removed the package (a8a0b9a3, "Removed the unused and unwanted JWT package") with the reason: "It is an unmaintained library with known bugs and security flaws." That is the only rationale recorded. The commits do not say which bugs or flaws, and there is no comparison with other libraries.

## Consequences

- Halcyon owns a security-sensitive component. The JWT code is small (`InWorldz/JWT`, six files) but has had at least three fixes after the first version: a fix to the expiration date (bd18a6e1), "a little more secure and corrected a missing decode" (ac26b210), and validation of the signature before decoding (739d936e). Review changes to it with the same care as any cryptographic code, and keep in mind that changing the token format or claims affects every region and tool that holds a token.
- The region side expects a bearer token in the `Authorization` header and verifies it with the public part of the certificate named by `SSLCertFile` in `[Network]`; the User Server needs the private key.
- When `[JWT] enabled` is false, the earlier user-and-password paths remain in use. The remote console's `StartSession` still accepts the "legacy system username and password" form (it logs that wording at 3125cc15); this record does not remove it.
- Use of a maintained JWT library is a possible later change; it would need a new record superseding this one.

## Evidence

- c3b3333b, 424ceb7b, a8a0b9a3, fd20b3ce, bce80a22, 1b046d99, bd18a6e1, ac26b210, 739d936e, 9ed08780, 666f2532, 8d45b22e, 669e8a8a, db9b69aa, merges b192e092 (#273), ac5586df (#274), caa5e1ae (#341), a41e8a42 (#345).
- `doc/JWT Authentication/`, `doc/remote_console.swagger.yaml`, `doc/remote_admin.swagger.yaml`, `InWorldz/JWT/`, `bin/Halcyon.sample.ini` at 3125cc15.

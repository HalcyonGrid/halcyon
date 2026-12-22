# Public address and TLS

How viewers find your grid is one answer to `grid init`, and it decides the addresses written into every process. This page helps you choose it. Part of [Setting up a new grid](README.md).

## The three choices

| Choice | Viewers log in at | Use it for |
| --- | --- | --- |
| **This machine only** (`--public-address 127.0.0.1`, the default) | `http://127.0.0.1:8002/` | Trying Halcyon out, with a viewer on the same machine |
| **A public name, plain HTTP** (`--public-address grid.example.org`) | `http://grid.example.org:8002/` | A private grid on a network you trust, or a grid behind a VPN |
| **Two public names behind a TLS proxy** (`--tls caddy` or `--tls external`) | `https://grid.example.org/login` | **Any grid on the internet** |

> [!WARNING]
> Without TLS, a viewer's login and the capability addresses a viewer is handed (each one works like a password for that resident's requests) cross the network unencrypted. Use TLS for any grid that people reach over the internet. [security.md](../../security.md) explains what is at risk.

Whichever you choose, the viewer's **UDP** traffic (chat, movement, object updates) is never encrypted: no viewer supports that.

## A public name, plain HTTP

Give `--public-address` a DNS name (or an address) that viewers can reach. Every service that viewers use gets its own port on it: the login on 8002, Aperture on 8000, the inventory service on 8004, the grid pages on 8009, and each region on its port from 9000, TCP and UDP. Open those ports in the firewall.

## Behind a TLS proxy

With TLS, viewers reach everything except the regions' UDP through **one proxy on port 443**, which holds the certificates and routes each request by its host name and path. Halcyon's processes never do TLS themselves.

You need **two DNS names**, both pointing at the machine that runs the proxy:

| Name | Option | What is behind it |
| --- | --- | --- |
| The grid's | `--public-address grid.example.org` | The login (`/login`), Aperture (`/aperture`), the inventory service (`/inventory`) and the grid pages (`/`) |
| The regions' | `--region-address sim.example.org` | One route per region process (`/region-9000`, `/region-9001`, ...) |

They must be different names, because a script in a region can serve web pages from the region's address, and those must not share a host with the login.

You also give **`--region-ip`**: where viewers send their UDP. An IPv4 address, or a DNS name with exactly one IPv4 address (looked up by each region when it starts). IPv6 cannot be used: a viewer is told a region's address as four bytes.

### With Caddy in the Compose project (`--tls caddy`)

The simplest choice with [Docker Compose](compose.md). `grid init` adds a Caddy service on port 443 that gets certificates for both names by itself from Let's Encrypt or another ACME authority.

```sh
./halcyon-admin grid init ... \
  --tls caddy \
  --public-address grid.example.org --region-address sim.example.org \
  --region-ip 203.0.113.10 \
  --acme-email ops@example.org \
  --emit compose --output /srv/halcyon
```

1. Create the two DNS records (`A` or `AAAA`) for the machine **before** starting the grid.
2. Open **443 TCP** to the internet: the certificate authority checks your names through it. Open the regions' **UDP** ports (9000, 9001, ...) at `--region-ip`. Nothing else needs to be public; the plain TCP ports are not published at all.
3. `--acme-email` is the address the certificate authority writes to about expiring certificates. It is not secret.
4. Start the grid. The certificates and Caddy's account key are kept in the `proxy-data` volume.

If 443 cannot be reached from the internet (a private grid, a machine behind carrier NAT), the authority cannot check the names that way. Use DNS validation instead, with a Caddy built with your DNS provider's module, as [containers.md](../../containers.md#running-with-a-public-hostname-the-proxy-tier-tls) describes.

### With your own proxy (`--tls external`)

For [systemd](systemd.md) or [by-hand](by-hand.md) grids, or when you already run a proxy or load balancer:

```sh
./halcyon-admin grid init ... \
  --tls external \
  --public-address grid.example.org --region-address sim.example.org \
  --region-ip 203.0.113.10 \
  --trusted-proxies 10.0.0.2 \
  --emit systemd --output /srv/halcyon
```

- **`--trusted-proxies`** lists the exact address of each proxy (no ranges). The user server believes the `X-Forwarded-For` header, which says which address a viewer logged in from, only from these.
- `grid init` writes the routing table as a Caddyfile, `config/proxy/Caddyfile`: use it as it is in your own Caddy, or as the list of hosts, prefixes and ports to set up in another proxy. Each route's health check is `/health/ready`, and no route needs a sticky session.
- The plain ports are published on this machine only, for the proxy to reach. With Compose, `HALCYON_PROXY_BIND` in `.env` changes that when the proxy is on another machine; keep those ports closed to everyone else.
- Run `grid init` again with `--force` after you add a region process, and copy the new table to your proxy.

### Certificates

Use certificates from a public authority. Firestorm, and most other viewers, refuse a self-signed certificate. The Compose test grid's `internal` mode, which uses Caddy's own authority, is for automated tests only.

## Changing your mind later

Run `grid init` again with the new answers and `--force`. It rewrites the configuration that depends on the addresses (keeping every old file as `NAME.bak`), keeps every secret, and leaves the databases alone. Then restart the grid. Residents need the new login address.

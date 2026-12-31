# MatOS Services: the Mattiverse Cloud (`services.mattiverse.de`)

MatOS is for people who do not know Docker, and most of them have no domain of their own. MatOS Services, shown to people as the **Mattiverse Cloud**,
gives such an installation a **free address**: the person signs in with a **Mattiverse account** (below), picks a name in the setup assistant (`anna`), the
service checks that it is free, and from then on

| | |
|---|---|
| the installation | `anna.my.mattiverse.de` |
| MatOS itself | `matos.anna.my.mattiverse.de` |
| an app | `<app>.anna.my.mattiverse.de` (`matnote.anna.my.mattiverse.de`) |

with a real HTTPS certificate, reachable from anywhere, **without a domain, a DNS account or a router setting**.

It is one container (`ghcr.io/real-ttx/matos-services`, project `src/MatOS.Services`) that runs on the owner's server1. One instance serves
every MatOS installation. It is the provider of the hosted address that MatDesign's `docs/APP-MODEL.md` foresees ("a hosted `dns.record` for people without
their own domain").

## Mattiverse accounts

The cloud features need an account: **MatOS itself works fully without one** (at home, or with a domain of its own and its DNS account); a free address,
the tunnel, the port check of MatOS and new DynDNS names come with a Mattiverse account. MatOS never refuses to run without one.

- **Sign-up** (`/account/signup`): the e-mail address is the user name, the password follows the rules of every Mat app (`AccountRules` of MatOS.Core,
  linked: 8 to 128 characters, none of the passwords tried first, not the e-mail address), PBKDF2 as MatOS's hasher writes it. The account waits for its
  **confirmation**: a mail with a link of a single use (24 hours); opening it shows a button (a POST confirms, so a mail scanner that opens every link
  confirms nothing). Until then nothing of the cloud can be used and the sign-in says so (with *Send the link again*). The page says the same for a known
  address: a confirmed account gets a mail that says somebody tried (nobody learns which addresses have an account); one that still waits gets the new
  password and a new link (the link always confirms the password chosen last, so somebody who signed up with another person's address first gains nothing).
  An account never confirmed is removed after `Services__Accounts__UnconfirmedDays` (7). New accounts per address: `SignUpsPerIpPerDay` (5, an IPv6
  address counts as its /48).
- **Sign-in** (`/account/signin`): limited like the admin area's (20 forms a minute per address, `AccountGuard`: 5 wrong passwords per e-mail address
  and network lock it for 15 minutes from there, 30 of everybody a minute stop the sign-in from unknown networks), its own counts. The **second step** is a
  time-based code (TOTP, RFC 6238, any authenticator app; the QR code is drawn by the page) with ten **recovery codes** (shown once, kept as hashes, each used
  once); a code is taken once. The page of the code carries a protected ticket of five minutes in the form, never in the address.
- **Sessions**: a cookie of its own (`matos-services.account`, path `/account`, `HttpOnly`, `SameSite=Lax` so the link from MatOS arrives signed in,
  `Secure` behind https) holds a token; the table `AccountSession` keeps only its SHA-256 and the **network** of the sign-in (an IPv4 /24, an IPv6 /48), not
  the address. 30 days, sliding; the portal lists them and ends one or all others. A new password ends every other session.
- **A new password** (`/account/forgot`, `/account/reset`): a link of one hour; the page says the same whether an account has the address.
  **Another address**: a link to the new address (24 hours) with the password; the old one stays until the link is opened.
- **Deleting the account** (with the password and a checkbox): its names are given back (a blocked one stays blocked, without its account), its
  installations, sessions and links go, and the row keeps no address and no password (`deleted-{id}`, soft deleted as every table of the service).
- **The admin area** keeps its own accounts (`User`, `/admin`): an account of the cloud never opens it, and the two cookies never meet.

### The System mail

Every mail the service sends itself goes through **the System mail**: the owner's own mail server, set in the admin area (*System mail*, `/admin/mail`). No
paid provider, and server1 never sends on port 25 itself: the service submits to the owner's server like a mail program, and that server signs and delivers.

- **The setting** (table `MailSetting`, one row): the host, the port, the TLS mode (**STARTTLS**, usually 587: the connection is secured before the sign-in or
  nothing is sent; **implicit TLS**, usually 465; **none**, only for a server in the same trusted network), the user name and the password of the submission
  account (none for a server that takes mails without a sign-in), the sender address and the sender name. The **password is protected at rest** (Data
  Protection, its keys in the volume) and **never shown again**: the page says only whether one is set; left empty on saving it stays, a checkbox removes it.
  The values live only there: never in the environment, the compose file or the code.
- **Saving checks first**: the service connects, secures the connection as chosen, signs in, and sends nothing; it saves only what worked, else the page says
  why in plain words (the server cannot be reached, it did not answer within 15 seconds, the TLS handshake failed and whether the mode fits the port, the
  server offers no STARTTLS, the user name or the password was refused, the sender was refused). The certificate of the server must be valid for its host name.
- **A test mail** goes to an address the administrator types in; the page says what the server answered.
- **Which mails go out** (plain text, UTF-8, from the sender address and name; `CloudMails`): the confirmation of a sign-up, a sign-up with an address that
  has an account, a new password, a new e-mail address, "your account was deleted"; later the relay below. They leave out of the request (`MailQueue`: the time
  of an answer tells nobody whether a mail went); a mail that cannot be sent is logged without its address, and **every failure is kept for the admin area**
  (the last failure and when, the last mail sent, the last check that worked).
- **Without a System mail nothing fails silently**: the sign-up says that the mail of the Mattiverse Cloud is not set up (no form), *Forgot your password?* says
  that no link can be sent, a new e-mail address is refused with the same words, and every page of the admin area shows a warning that links to *System mail*.
  Development and the browser checks write the mails as `.eml` files to `Services__Mail__PickupDirectory` instead (in Development `{DataPath}/mail`) while no
  System mail is set.

**What the owner sets on the mail server's side** for the sender domain (say the sender is `cloud@mattiverse.de`), so the mails are not spam:

- **SPF**: the TXT record of the sender domain names the mail server that delivers (`v=spf1 mx -all` when the MX is that server, or
  `v=spf1 a:mail.example.com -all`, or the `include:` its host documents). The service's own address does not belong in it: server1 only submits.
- **DKIM**: the mail server signs mails of the sender domain; its public key is the TXT record `<selector>._domainkey.mattiverse.de` (the selector and the key come
  from the mail server).
- **DMARC**: `_dmarc.mattiverse.de TXT "v=DMARC1; p=quarantine; rua=mailto:<an address of the owner>"` once SPF and DKIM pass.
- The submission account must be allowed to send as the sender address, and the mail server's own address should have a reverse DNS name that matches its
  greeting (the usual setup of a mail server).

## Linking a MatOS

MatOS signs in with the account **without ever seeing the password**: the device flow of RFC 8628.

1. In MatOS (the first start, step *How do you reach your apps?*, or *Settings, Address*), *Sign in with your Mattiverse account*: MatOS asks
   `POST /api/v1/link {label, version}` and gets a **device code** (its secret) and a **user code** of eight letters (`BCDF-GHJK`; no vowels, nothing that looks
   alike), valid 15 minutes. It shows the code and *Open the Mattiverse Cloud* (`https://services.mattiverse.de/link?code=BCDF-GHJK`); *Create one* opens the
   sign-up.
2. The person signs in (or signs up, confirms, signs in) and sees on `/account/link` the code, the network MatOS asked from (an IPv4 /24, an IPv6 /48), its
   version and its name (to change); *Link this MatOS* or *Refuse*. An account links at most `Services__Accounts__InstallationsPerAccount` (10).
3. MatOS asks `POST /api/v1/link/token {deviceCode}` every 5 seconds: `authorization-pending`, `slow-down` (faster than that), `denied`, `expired` (also
   after it was used once), or the **key of the installation** (`mvi_...`, 32 random bytes; the service keeps its SHA-256 in `Installation`), the e-mail
   address and the installation. MatOS keeps the key protected (`SystemConfig.Cloud`).

At most 10 links wait per network. The rows of `DeviceLink` keep the codes as hashes and go a day after they ran out.

**A linked installation** calls with `Authorization: Bearer mvi_...` (every call keeps its last contact and its version from `User-Agent: MatOS/<version>`;
MatOS calls `GET /api/v1/installation` every ten minutes, `CloudHeartbeat`). A key of a blocked account is refused like an unknown one.

### Names from before the accounts

Names registered before the accounts keep working with their keys, unchanged. Right after the link MatOS **claims** its name
(`POST /api/v1/installation/claim {key}`): the name joins the account and is assigned to that installation; its key stays the same, so nothing changes for the
tunnel. A claim is never refused for the limit (the name exists already), a name of another account is `claimed`. The admin area filters the names nobody
claimed yet (*Held by an account: No*). Whether such names should end one day is the owner's decision; nothing ends them today.

## Several addresses per account

An account holds up to `Services__Accounts__AddressesPerAccount` (3) names, or the limit an administrator set for it (`Account.AddressLimit`; a lower limit
takes nothing away, it stops new names). Every name it holds counts, a router's and an own domain's tunnel name too. A name is assigned to **one installation
of the account at most** (`Instance.InstallationId`), or to none:

- **For a MatOS**: MatOS gets it with `POST /api/v1/installation/addresses {name}` (assigned to itself, its key in the answer), or the portal makes one and
  assigns it; MatOS uses a name the portal assigned to it (or to none) with `POST /api/v1/installation/addresses/{name}/use`, which gives it a new key.
- **For a router or a script** (DynDNS): made in the portal, its key shown once with the settings of a FritzBox, ddclient, Matddns and curl; *New key* in the
  portal makes another (the old one stops at once).
- **The key belongs to whoever uses the name**: assigning it to another installation or to none, using it, or a new key gives it a new key; the old one stops
  at once and its tunnel ends. An installation that is unlinked (in MatOS or in the portal) leaves its names with the account, assigned to none, with new keys.

**Blocking an account** (admin area) ends its sessions, refuses its sign-in and the keys of its installations, and blocks every name it holds (`BlockedByAccount`:
unblocking the account gives back only those blocks; a block of a name of its own stays).

## The portal

`/account`, on the host of the API only (`services.mattiverse.de`; in Development also the machine itself; never on the zone or below it, 404 there), Razor
Pages in MatUi like the admin area (the layout `_Portal`: the menu *My MatOS*, *Addresses*, *Account*; `_Bare` with the brand *Mattiverse Cloud* for the pages
before the sign-in), every form with the antiforgery token, the strict policy of the admin area with `no-referrer` (the links of the mails carry their token)
and `noindex`. `/link?code=` leads to `/account/link?code=`.

- **My MatOS**: each linked installation with its name, **online or offline** (a connected tunnel, or a call in the last 15 minutes), its **route**
  (tunnel, direct, the tunnel not connected, no free address), its addresses, its version and when it was last seen; its page adds the **last port check**
  (what MatOS asked with its key, in plain words) and renaming and unlinking it.
- **Addresses**: every name of the account (for which MatOS or a router, the mode, the state); a new one (the live check of the name, for a MatOS or a router),
  and each one's page: assign it, a new key (a router's), give it back.
- **Account**: the e-mail address (and another one), the signed-in browsers (end one, end the others), the password, the second step (on with the QR code and
  a code of the app, then the recovery codes once; off with the password), and deleting the account and its data.

`/` of the host of the API is the start page of the Mattiverse Cloud (what it is, *Create an account*, *Sign in*).

## Two ways in: tunnel and direct

The service manages both, per installation (`mode`):

- **Tunnel** (the default; works behind every firewall and CGNAT, like Synology QuickConnect). MatOS keeps an outgoing connection to the service.
  `*.anna.my.mattiverse.de` points to server1; the service's **edge** takes a connection on 443 (or 80), reads the host name (TLS SNI, or the HTTP `Host`
  header) **without decrypting anything**, and passes the raw bytes through the tunnel to Matcad's Caddy in the installation. The certificate lives in the
  installation (one for `*.anna.my.mattiverse.de` through the DNS challenge of the service, "One certificate for a free address"; an older Matcad gets one per
  app name by TLS-ALPN-01 or HTTP-01 through the tunnel), so server1 never sees the content. Costs: the traffic goes through server1.
- **Direct**. `*.anna.my.mattiverse.de` points to the public IP of the installation (kept current by Matddns through the DynDNS endpoint of the service).
  Nothing goes through server1, but the router must forward 80 and 443 to the host. Needs the zone `my.mattiverse.de` to be delegated to the service (below).

The setup assistant always starts with the tunnel. *Settings → Address* shows the state and offers the switch to direct after a check that the
installation is reachable from outside.

## One certificate for a free address

An installation gets **one wildcard certificate** for `*.anna.my.mattiverse.de` instead of one per app (`matos.anna...`, `matnote.anna...`, ...), through the
**DNS challenge** (ACME DNS-01, RFC 8555 8.4) that the service answers in its own zone. It works in both modes (the challenge needs no open port, and the edge
still passes TLS by SNI), a new app needs no new certificate, and the 50 certificates a week Let's Encrypt allows for `mattiverse.de` ("Setting it up",
*Certificates and cookies*) go much further: one per installation, not one per app.

- **The credential** (`POST /api/v1/instance/acme` with the key of the name): a user (a UUID) and a password (`mad_` + 32 random bytes) that may do **one thing
  only**: set the TXT record `_acme-challenge.<name>.{zone}`. It is not the key of the name, so the Caddy that holds it can neither switch the mode, open a tunnel
  nor change an address. The service keeps the SHA-256 of the password and the hash of the key of the name it was made for: a new key of the name (it was used
  by another MatOS, "Several addresses per account") ends the credential, a blocked name too, a new credential ends the one before,
  `DELETE /api/v1/instance/acme` removes it.
- **The API of acme-dns** (`POST /acme-dns/update`, headers `X-Api-User` and `X-Api-Key`, body `{subdomain, txt}`): what Caddy's DNS module
  `acmedns` (`github.com/caddy-dns/acmedns`) sends, so Matcad needs nothing of its own (its provider type *MatOS Services*). `subdomain` must be the name of the
  credential (else `400 bad_subdomain`), `txt` a challenge value (43 characters of base64url, the SHA-256 of a key authorization; else `400 bad_txt`, so
  nobody's text gets into the zone); a wrong or ended credential is `401 forbidden`. `200 {txt}` is the only success the client knows.
- **The values** are kept **in memory**, the last two per name (as acme-dns does: `*.name` and `name` in one order need two at once, and the client never
  deletes), each for an hour; a restart forgets them and Caddy tries again. The zone answers them as `TXT` at `_acme-challenge.<name>.{zone}` with a TTL of
  10 seconds ("DNS"). Every value set counts in the statistics (*DNS challenges*); the address of the caller is never kept.
- **It needs the zone delegated to the service** (`my NS services.mattiverse.de`, "Setting it up"): Let's Encrypt asks the name servers of the zone.
- **MatOS** (`HostedCertificates`, `ProxyPublisher`): with a free address and a Matcad that lists the provider type `acmedns` (its Caddy has the module), it
  asks for the credential once (kept protected with the hash of the key it was made for; a new key or another name asks again), gives it to Matcad as the
  provider *MatOS DNS* and publishes the wildcard route `*.<name>.{zone}`, as for an own domain with a DNS account. The routes of the apps stay as they are; Caddy
  serves them from the wildcard certificate once it is there. Without the module (an older Matcad) or without a credential (an older service, not reachable)
  everything stays as before: a certificate per app name.

## The container

| Port (inside) | What |
|---|---|
| `8080` | HTTP: the API below, the tunnel endpoints (WebSocket), the public pages (a short start page, DynDNS) and the admin area `/admin`; published behind server1's existing proxy as `https://services.mattiverse.de` |
| `8443` | the **edge** for TLS (SNI passthrough): names below the zone go into the tunnel of their installation, any other name to `Services__Edge__FallbackHttps` (host:port) if set, else the connection is closed |
| `8081` | the **edge** for plain HTTP (`Host` header): the same; ACME HTTP-01 and the redirect to https |
| `5353` (UDP + TCP) | the authoritative **DNS** for the zone (only needed for the direct mode) |

Configuration (environment, section `Services`):

| Key | Default | |
|---|---|---|
| `Services__Zone` | `my.mattiverse.de` | the zone the names live in |
| `Services__PublicUrl` | `https://services.mattiverse.de` | how installations reach the API |
| `Services__Edge__PublicIpv4` / `PublicIpv6` | – | server1's address: the answer for installations in tunnel mode and for the zone itself |
| `Services__Edge__FallbackHttps` / `FallbackHttp` | – | where other host names go (so the edge can sit in front of an existing proxy) |
| `Services__Dns__NameServers` | `services.mattiverse.de` | the NS names the zone answers with |
| `Services__RegistrationsPerIpPerDay` | `5` | successful registrations in the last 24 h per IPv4 address, or per /48 of an IPv6 address (a home or a server usually holds a whole /56 or /48) |
| `Services__RegistrationsPerHour` | `60` | successful registrations of everybody in the last hour: the ceiling for somebody with very many addresses |
| `Services__ExpireUnusedAfterDays` | `7` | a name that was never used (no tunnel ever connected, no address ever came through `/nic/update`) is given back this many days after its registration; `0` keeps every name. Names in use never expire |
| `Services__ProofOfWorkBits` | `16` | the proof of work the public DynDNS page asks for before it registers a name (about 65,000 SHA-256 hashes, a second in a browser); `0` asks for none |
| `Services__DataPath` | `/data` | SQLite database `services.db` |
| `Services__TrustedProxies` | `10.0.0.0/8,172.16.0.0/12,192.168.0.0/16,127.0.0.0/8,::1/128,fc00::/7` | whose `X-Forwarded-For`/`-Proto` counts (the client address decides the rate limits and the address of `/nic/update`); a header from anybody else is ignored |
| `Services__ListenAddress` | `::` | where the edge and the DNS bind (`::` takes IPv4 too and falls back to `0.0.0.0` without IPv6) |
| `Services__Edge__HttpsPort` / `HttpPort` | `8443` / `8081` | |
| `Services__Edge__MaxStreamsPerInstance` / `MaxConnections` / `MaxFallbackConnections` | `256` / `4096` / `4096` | visitors of one installation at once / connections into all tunnels at once / connections to the fallback at once (a budget of its own, so the installations and the existing sites cannot crowd each other out); beyond that a visitor is turned away (`503` on 80, closed on 443) |
| `Services__Edge__MaxPendingConnections` | `1024` | connections whose host name is not known yet (the first 5 s), counted apart from the established ones; beyond that a new connection is closed at once |
| `Services__Edge__MaxConnectionsPerAddress` / `NewConnectionsPerAddressPerMinute` | `64` / `600` | connections of one visitor address (IPv4 address, IPv6 /64) at once / new ones per minute. Not applied to a trusted proxy in front of the edge (it is the address of every visitor) unless it sends the PROXY protocol |
| `Services__Edge__IdleTimeoutSeconds` | `300` | a connection without a byte in either direction for this long is closed |
| `Services__Edge__ProxyProtocol` / `HttpProxyProtocol` | `false` / `false` | every connection to the TLS edge / the HTTP edge starts with a PROXY protocol header (v1 or v2) from a trusted proxy, which names the visitor (Option A); anything else is closed |
| `Services__Edge__FallbackProxyProtocol` | `false` | the edge sends a PROXY protocol v2 header to the fallback before the visitor's bytes (Option B), so the existing proxy sees the visitor and not the container. **Required for Option B** (see "Setting it up") |
| `Services__Dns__Enabled` / `Port` / `Ttl` | `true` / `5353` / `60` | |
| `Services__Tunnel__PingSeconds` / `PongTimeoutSeconds` / `StreamTimeoutSeconds` | `30` / `90` / `10` | |
| `Services__Accounts__Required` | `true` | new names and the port check of the API need a Mattiverse account: the anonymous `POST /api/v1/instances` is `403 account-required`, the DynDNS page registers no name (it points to the portal), `POST /api/v1/ports/check` without a key `401 account-required`. Names from before keep working. `false` is the service of before (the tests of the edge and the tunnel use it) |
| `Services__Accounts__AddressesPerAccount` / `InstallationsPerAccount` | `3` / `10` | names an account may hold (an administrator sets another limit per account) / MatOS it may link |
| `Services__Accounts__SignUpsPerIpPerDay` / `UnconfirmedDays` | `5` / `7` | new accounts per address (IPv6 /48) in 24 hours / days after which an account never confirmed is removed |
| `Services__Mail__PickupDirectory` | – (Development: `{DataPath}/mail`) | while no System mail is set, the mails are written there as `.eml` files (Development, the browser checks). The System mail itself is set in the admin area, never here ("The System mail") |

Data: one volume (`/data`), tables `Instance` (a name; `AccountId` and `InstallationId` since the accounts), `Registration` and `CustomDomain`, the
accounts `Account`, `AccountSession`, `AccountToken` (the links of the mails), `Installation` (a linked MatOS), `DeviceLink` and `SignUp`, and the tables of the
admin area and of the statistics (EF Core migrations, applied on start). Every key and token is stored as a SHA-256 hash only: the key of a name, of an
installation, a session, a link of a mail, a device and a user code, the password of the credential of the DNS challenge (`Instance.AcmeKeyHash`, with the
hash of the key it was made for, `AcmeForKeyHash`); the secret of the second step is protected with Data Protection (its keys in the volume).

Project: `src/MatOS.Services` (minimal APIs and Razor Pages; the cloud in `Cloud/`: `CloudAccounts`, `CloudAddresses`, `DeviceLinks`, `CloudApi`,
`PortalArea`/`PortalAuth`, `Totp`, `CloudMail`/`MailQueue`, `AccountAdmin`, `CloudCleanup`; the portal in `Pages/Account`; the DNS challenge in
`Api/AcmeDnsApi` and `Instances/AcmeDns`), tests `tests/MatOS.Services.Tests`, image `Dockerfile.services`, server1 setup `deploy/services/`.

## API v1

JSON, `camelCase`, `null` fields left out. An installation authenticates with `Authorization: Bearer <key>` (the key it got at registration);
without a valid key the answer is `401`. Errors are `{error}` with the code named below.

| Method and path | |
|---|---|
| `GET /api/v1/names/{name}` | anonymous. `200 {name, available, reason?, address?}`; `reason` is `invalid`, `reserved`, `taken` or `blocked` (an administrator blocked the name; a client treats it like `taken`); `address` = `{name}.{zone}` (left out for an invalid name); `name` is the lowered form |
| `POST /api/v1/link` | anonymous, rate-limited. `{label?, version?}` → `{deviceCode, userCode, verificationUri, verificationUriComplete, expiresIn, interval}` ("Linking a MatOS"); `429 too-many-links` beyond 10 waiting per network |
| `POST /api/v1/link/token` | `{deviceCode}` → `200 {key, email, installation: {id, label}}` once approved; else `400` `authorization-pending`, `slow-down`, `denied`, `expired` or `invalid` |
| `GET /api/v1/installation` | with the key of a linked installation (`mvi_`): `{id, label, email, version, lastSeen, addressLimit, addresses: [{name, zone, address, kind, mode, assigned, tunnelConnected, blocked}]}`; `kind` is `matos` or `dyndns`, `assigned` `here`, `other` or `none`. Unknown key or blocked account: `401` |
| `PUT /api/v1/installation` | `{label}` → the same; `400 invalid-label` |
| `DELETE /api/v1/installation` | `204`: unlinks; its names stay with the account, assigned to none, with new keys |
| `POST /api/v1/installation/addresses` | `{name}` → `201 {name, zone, key, mode}`: a new name of the account assigned to this installation, the key once. `409` `taken`/`reserved`/`address-limit`, `400 invalid`, `403 blocked-name`, `429 too-many-registrations` |
| `POST /api/v1/installation/addresses/{name}/use` | → `200 {name, zone, key, mode}`: a name of the account assigned to this installation or to none is assigned here with a new key; `409 assigned-elsewhere`, `dyndns-only`, `404 unknown-address`, `403 blocked` |
| `POST /api/v1/installation/claim` | `{key}` (the key of a name from before) → `200 {name, zone, mode}`: the name joins the account, assigned here, its key unchanged; `400 invalid-key`, `409 claimed`, `assigned-elsewhere`, `403 blocked` |
| `POST /api/v1/instances` | **only with `Services__Accounts__Required=false`** (else `403 account-required`): anonymous, rate-limited. `{name, version?}` → `201 {name, zone, key, mode}`. The key is returned **once**. `409` `taken`/`reserved`/`blocked`, `400` `invalid`, `429` `too-many-registrations` from this address (or from everybody in the last hour) |
| `GET /api/v1/instance` | `{name, zone, mode, publicIp, publicIpv4, publicIpv6, tunnelConnected, lastSeen}`; `publicIp` is the IPv4 address, else the IPv6 one; `lastSeen` is ISO 8601 in UTC with its `Z` (`2026-11-26T16:02:18.1234567Z`), as every time of the API |
| `PUT /api/v1/instance` | `{mode: "tunnel" \| "direct"}` → the same as `GET`; direct is refused (`409` `no-public-ip`) while no public IP is known; tunnel is refused for a DynDNS-only name (`409` `dyndns-only`); another mode is `400` `invalid-mode` |
| `POST /api/v1/instance/check` | the service tries to reach the installation directly on 80 and 443 (the IP of the request if it is a public one, else the stored one): `{publicIp, http, https, detail}`; `http` is true only when the answer comes from Caddy (`Server: Caddy`), `https` when a TLS handshake for `{name}.{zone}` succeeds (`detail` says whether the certificate is valid yet). Addresses that are not public are never probed |
| `DELETE /api/v1/instance` | `204`: gives the name back (the tunnel is closed, the records disappear) |
| `POST /api/v1/instance/acme` | a new credential for the DNS challenge of the name ("One certificate for a free address"): `200 {serverUrl, username, password, subdomain, fulldomain}` (`serverUrl` is `<PublicUrl>/acme-dns`, `fulldomain` `_acme-challenge.{name}.{zone}`); the password comes once, an earlier credential ends. `403 blocked` |
| `DELETE /api/v1/instance/acme` | `204`: the credential ends and its values leave the zone |
| `POST /acme-dns/update` | the update of acme-dns: headers `X-Api-User` and `X-Api-Key` (the credential, not the key), body `{subdomain, txt}` → `200 {txt}`; `401 forbidden` (wrong, ended, blocked), `400 bad_subdomain` (not the credential's name), `400 bad_txt` (not 43 characters of base64url) |
| `GET /nic/update?hostname=…&myip=…` | the DynDNS2 protocol for Matddns: Basic auth `name:key` (the user may also be `{name}.{zone}`); answers `good <ip>`, `nochg <ip>`, `badauth`, `nohost`, `notfqdn` (one line per host name; `numhost` for more than 10), and `dnserr` for an address that is not a public one or not an address (also one line per host name: `dnserr` for the own names, `nohost`/`notfqdn` for the others). `myip` may hold an IPv4 and an IPv6 address (comma-separated), `myipv6` is accepted too; a family that is not sent stays as it is. Without either the IP of the request. `hostname` is `{name}.{zone}` or `*.{name}.{zone}`. Without credentials `401` with a Basic challenge |
| `GET /healthz` | anonymous `ok` |
| `POST /api/v1/ports/check` | with the Bearer key of a name or of a linked installation (`mvi_`, the check of an own domain); anonymous only with `Services__Accounts__Required=false` (else `401 account-required`). "Check my ports" (below): optional body `{"port": 8443}` (one more port, 1–65535; else `400 invalid-port`). `200 {ipv4, ipv6, checkedAt, ports: [{port, ipv4, ipv6, web}]}`: 80 and 443 always first, then the extra port; per family `open`, `closed` (refused) or `filtered` (no answer in 3 s), `null` for the family that was not checked; `web` is `caddy`, `other` or `null`. Null fields are written (`"ipv6": null`). `422 not-public` when the caller's address is not a public one; `429 {error: "too-many-checks", retryAfter}` (seconds, also as `Retry-After`) beyond 6 checks per address (IPv6 /64) or 20 per installation in 10 minutes. With a key the result is kept as the installation's last check; a wrong key is `401` |
| `GET /api/v1/instance/domains` | the installation's own domains on the tunnel: `[{domain, status, checkedAt, detail}]`, `status` `pending`, `verified` or `failed` |
| `GET /api/v1/instance/domains/{domain}` | one of them, the same shape; `404 unknown-domain` (what MatOS polls while it waits for the verification) |
| `POST /api/v1/instance/domains` | `{domain}` → `201 {domain, status, checkedAt, detail}`, checked at once (a second POST of the same domain checks again). `400 invalid-domain` / `forbidden-domain` (the zone, its parent `mattiverse.de` and every name below them), `409 domain-taken` (verified by another installation), `too-many-domains` (5), `dyndns-only` |
| `DELETE /api/v1/instance/domains/{domain}` | `204`; `404 unknown-domain` |
| `GET /ip` | anonymous: the caller's address as plain text (for ddclient's `use=web` and scripts) |

Rate limits per client address (an IPv6 address counts as its /64) and minute: 120 for the name check, 60 for the rest of the API and
`/nic/update`; beyond that `429`. The sign-in of `/admin` allows 20 requests per minute per IPv4 address or IPv6 /48 (the rest of the admin area 300), 5 wrong passwords per e-mail address and network in 15 minutes (then that address is locked for 15 minutes from that network, whether an account has it or not; a wrong current password on Change password counts the same), and 30 wrong passwords per minute of everybody
together (then refused without looking at the password, except from a network an administrator signed in from in the last 30 days); see "The admin area". The tunnel endpoints have no limit per request (every visitor is a stream request), but
12 control connections per installation and minute, and 30 failed sign-ins (a key that does not exist) per address and minute, after which that
address gets `429` on both tunnel endpoints for the rest of the minute. The client address is the one the trusted proxy names; see
`Services__TrustedProxies` and "Setting it up" for how it must reach the service.

**Names**: 3 to 32 characters, `a-z`, `0-9` and `-`, not at the start or the end, not `--` in positions 3–4 (punycode). Reserved: `www`, `mail`, `smtp`, `imap`,
`ns`, `ns1`, `ns2`, `dns`, `api`, `admin`, `root`, `services`, `service`, `matos`, `my`, `mattiverse`, `status`, `support`, `help`, `test`, `demo`, `app`, `apps`,
`login`, `auth`, `id`, `cdn`, `static`, `assets`, `ftp`, `vpn`, `tunnel`, `edge`, `relay`, `localhost`. Upper case input is lowered.
A name that is never used expires (`Services__ExpireUnusedAfterDays`).

## The pages: one stack, the stack of every Mat app

Every page of the service is ASP.NET Core **Razor Pages** with the tag helpers, the list models and the partials of MatOS.Web, in the look of
**MatUi** (the toolkit of MatDesign): `mat-*` classes, icons of its sprite, no inline style, no inline script, no event-handler attribute, colours
as tokens only, a phone width of 390 px without sideways scrolling. Nothing of it is copied: `MatOS.Services.csproj` links MatOS.Web's copy of
the toolkit (`wwwroot/matui`, brought by `scripts/update-matui.ps1`), its controls and its partials, so one update reaches both apps. The few
classes of the service's own are `msv-*` in `wwwroot/css/services.css` (tokens only); its behaviour is plain JavaScript without a build step
(`wwwroot/js/services.js` for the admin area, `wwwroot/js/dyndns.js` for the DynDNS pages). The data is EF Core with SQLite in the volume
(`services.db`, migrated at every start). `tests/MatOS.Services.Tests/ServicesUiTests.cs` checks the source of the pages as MatOS's WebUiTests do,
and `tests/e2e/services.js` every page in a real browser: `cd tests/e2e && npm install && node services.js` starts a local `dotnet run` of the
service in `Development` (a data folder of its own in the temp folder, free ports, the test account), checks every page of the admin area and the
public pages light, dark and at 390 px (one `h1`, no inline style or script, no sideways scrolling, the strict policy, no script error), and the
portal: it signs up (the link of the mail, read from `<data>/mail`), links a MatOS through the device flow, checks every page of the portal the same way,
gets a name for a router with its key and manages it on the DynDNS page, turns the second step on (a code computed by the script) and off, and deletes the
account; then it stops the service again (`node services.js <url>` checks one that runs already; `MATOS_SERVICES_MAIL` names its mail folder).
`tests/e2e/service-run.js` starts the service for it and for MatOS's `run.js` (`MATOS_E2E_ONLY=cloud`: the sign-in of a MatOS end to end).

- **The public pages** (the layout `_Public`: a bar with the name and the theme of this browser, the page, the links at its foot):
  `GET /` is a short page on what the service is (`noindex`); on the host of the zone itself, `my.mattiverse.de`, `/` is the DynDNS page below.
  Their policy is as strict as the admin area's: `default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; connect-src 'self';
  form-action 'self'; frame-ancestors 'none'; base-uri 'none'; object-src 'none'`, with `nosniff`, `X-Frame-Options: DENY`, `no-store` and
  `Referrer-Policy: same-origin` (not `no-referrer`, with which a browser sends `Origin: null` on a POST and the same-origin check would refuse
  the forms). They set **no cookie**: their forms carry no antiforgery token but the guards of `FormGuard` (below). A request no form takes
  (`GET /dyndns/register`, a POST to a page without a form) is `405`; the pages are limited to 120 views and 60 forms per address and minute.
- **The portal** (`/account`, the layout `_Portal`, `_Bare` for the pages before the sign-in): "The portal" above. Its pages carry the antiforgery token
  (one cookie `matos-services.af` of the host, path `/`, shared with the admin area; the public pages never write it) and a cookie of their own. The forms that
  take a password or send a mail (sign-in, sign-up, a new password) are limited to 20 a minute per address (an IPv6 /48), the rest to 300.
- **The admin area** (`/admin`, the layout `_Layout` with the menu, `_Bare` for the sign-in): below.

## The admin area

`/admin`, only on the host of `Services__PublicUrl` (`services.mattiverse.de`; in `Development` also on the machine itself), never on the zone or
below it (`404` there, as if it did not exist). While no account exists every address of it leads to `/admin/setup` ("The first administrator" below). Its menu: Overview, Accounts, Installations, Tunnels, Domains, Statistics, Users, System mail ("The System mail"),
Settings (read-only: the zone, the public address, the edge, the limits, the trusted proxies, the PROXY protocol, the retention; nothing secret),
the account and the sign-out at its foot.

- **Accounts** like every Mat app: the tables `User` (the e-mail address is the user name, a PBKDF2 hash like MatOS's, the role, the theme) and
  `UserSession` (a `Token` per browser, checked on every request, so a sign-out ends it on the server). In `Development` the first
  is the test account `admin@example.com` / `Start12345`. After that the accounts live on the page Users (a list and a page to edit, the last one cannot
  be deleted); Account changes the own password and signs out the other sessions. The Basic auth of before is gone.
- **The first administrator** is created on the page `/admin/setup`, never by a setting or an environment variable. While no account exists, each start
  writes a new **setup code** to the log (a warning: `docker logs matos-services`), and the page asks for it with the e-mail address and the password: the
  page is on the internet, so only somebody who can read the log of the container may become the administrator. The code (99 bits, `FirstAdmin`) is kept in
  memory only, works once, and is limited like the sign-in; with an account there is no code and `/admin/setup` leads to `/admin`.
  `Services__AdminEmail` and `Services__AdminPassword` of older versions are not read any more and can be removed.
- **Protection**: the sign-in is limited to 20 requests per minute per address (an IPv6 address counts as its /48), an e-mail address is
  locked for 15 minutes from a network (an IPv4 address, an IPv6 /48) after 5 wrong passwords from it in 15 minutes (whether an account has it or not;
  a wrong current password on Change password counts the same), so somebody who knows an administrator's address locks it only for themselves; and
  30 wrong passwords per minute of everybody together stop the sign-in for the rest of the minute (a warning in the log), except from a network an
  administrator signed in from in the last 30 days (kept in memory, and read from the sessions at the start), so a flood cannot keep the administrators
  out. Every guess is counted before its password is checked (`AdminGuard.Begin`): guesses sent at once cannot slip past the limits. The cookie is
  `HttpOnly`, `SameSite=Strict`, `Secure` behind https and only for the path `/admin`, which browsers match by case: every address the pages make
  (forms, redirects) is lowercase (`RouteOptions.LowercaseUrls`; the values of the query keep theirs); an antiforgery token on every form; the strict policy above with `no-referrer`, `noindex, nofollow` and no secret on any page (keys are hashes, the
  admin password is never shown).
- **Accounts** (the Mattiverse accounts): a list (search by address, the filter confirmed, not confirmed, blocked; sort, pages) with what each holds, and a
  page per account with its facts, its linked MatOS (online, route, version), its names, the history, and the actions: the **limit of addresses** (empty is
  the default), *Confirm the address* (a person whose mail does not arrive), **block** (with a reason: its sessions end, its sign-in and the keys of its MatOS
  are refused, and every name it holds is blocked) and unblock (only the blocks of the account's block go), and *Delete the account*. *New account* makes one
  without a mail (`/admin/accounts/new`): the page shows a link once (3 days, one use, `AccountTokenPurpose.Invite`), the administrator passes it on, and the
  person sets the password with it, which confirms the account; a confirmed account gets no such link. Each is an `AdminAction`
  with the account (`AdminAction.AccountId`).
- **Installations**: a list (search, filters for the kind, the mode, the tunnel, blocked and *Held by an account*, sort, pages) and a page per name with its facts,
  live tunnel, own domains, last port check, statistics and history, and the actions disconnect, back to tunnel mode, block/unblock and give back,
  each written to the table `AdminAction` (who, what, which name, when). A blocked name is refused by the API (`409 blocked` on registration,
  `403 blocked` on a change or a give-back), the tunnel (`403`), the edge (`403` over HTTP, closed over TLS), the DNS (`NXDOMAIN`),
  `/nic/update` (`abuse`) and the DynDNS page Manage (`403`: no update, no port check, no give-back), it never expires and cannot be given back
  until it is unblocked (`Registrar.ReleaseAsync` refuses it whoever asks). The block also ends the visitors' connections that are already
  piped (kept alive, WebSockets, downloads), not only the tunnel: the edge leases every stream by name (`TunnelRegistry.LeaseStream`), and
  the block cancels them (`EndStreams`).

## The statistics

Counted in memory and written every minute and when the service stops. Per installation, hour, host
(the installation itself, `<app>`, its own domain; more than 32 hosts of one installation in an hour count together as `*`) and way (TLS, HTTP), the table
`UsageHour` holds the connections, the refusals by reason (no tunnel, a limit, the stream not picked up in time, blocked), the bytes each way, the connection
seconds, the peak of open connections and the distinct visitors (a visitor counts once per installation and hour, in the row of the host and way it came
through first: http, the redirect to https and an app are one visitor; so the visitors of an app or a way are those that came there first); the fallback to server1's proxy has rows of its own (an empty name). `TunnelSession` holds every
tunnel that ended (connected, disconnected, why, the address it came from, the MatOS version, streams and bytes), `DnsHour` the answers of the DNS per name
(A, AAAA, other) and the accepted `/nic/update` calls and address changes, with the NXDOMAIN answers of the zone only as a total, and `ApiDay` the
registrations, give-backs, port checks, name checks, the values of the DNS challenge set (`CertificateChallenges`) and rate-limit refusals per day (the API and the DynDNS page of the installations: a registration
refused by its limit counts as a rate-limit refusal; an administrator's give-back is in `AdminAction`, not here). The rows are keyed by the name; a name
given back and registered again by somebody else keeps the earlier holder's rows for the totals, and the views of one installation read only the rows
from its registration on (`Usage/InstanceUsage.cs`). The lists per installation (the overview, Statistics, the tunnels that dropped often) split the same
way, so a name has the same numbers there as on its page; the rows of a name given back, or of its earlier holder, are an entry of their own marked
*given back*, without a link. The API is counted per day, so for the last 24 hours its numbers are of today and yesterday (only today when the 24 hours
start at midnight), and the page says so.

**What is stored, and what never is.** The visitors of an installation are other people, so:

- **Never stored**: a visitor's address, or a path or URL a visitor opens (the edge does not decrypt TLS and reads nothing of HTTP but the host).
- **Visitors** are counted as HMAC-SHA256 hashes of the address with a random salt per hour, kept in memory per installation for that hour only
  (up to 50,000) and dropped (never written) with the hour's counters; only their number is stored, so the same visitor in two hours counts twice in a day's total.
- **Stored**: the addresses of installations (`CreatedFromIp`, `PublicIpv4/6`, a tunnel's address), the operator's evidence, as before; the
  counts above; the administrators' actions (`AdminAction`) and sessions (`UserSession`: the browser and the address of a sign-in).
- **Of a Mattiverse account**, as little as works: the e-mail address, the hash of the password, when it was confirmed and last signed in, the secret of the
  second step (protected) and the hashes of its recovery codes; its sessions with the browser and the **network** of the sign-in (not the address); its
  installations (a name, the version, the last contact, the last port check). Not stored: the address a person signed up from (only a counter per address
  for one day, `SignUp`, removed after two days). Ended sessions, used or old links of the mails and links of MatOS that ran out are removed for real every
  hour (`CloudCleanup`); deleting the account removes the rest.

**Retention** (`Services__Usage__HourlyDays`, `DailyDays`, `TunnelSessionDays`): hourly rows 35 days, then rolled up into `UsageDay` and
`DnsDay`, which are kept 400 days like `ApiDay`; tunnel sessions 180 days. A daily job rolls up and removes them for real.

The admin area shows them for a period of 24 hours, 7 days, 30 days or 12 months (`?period=24h|7d|30d|12m`, UTC, up to a minute behind): the overview
(the numbers of now and today, the traffic, the installations with the most traffic and visitors, the latest registrations, the tunnels that ended three
times or more in 24 hours), Statistics (the traffic and visitors over time, by installation, by app, by way and by mode, the refusals by reason, the DNS and
the API per day), an installation's own page (its traffic and visitors per app, its tunnel sessions, its DNS answers and DynDNS updates) and Tunnels (the
connected ones, refreshed every 5 seconds from `GET /admin/api/tunnels`, signed in only, and the ones that ended last). The charts are SVG drawn on the
server (`Admin/Charts.cs`, the colours in `wwwroot/css/services.css`), each with the table of its numbers; a chart's `<title>` and `<desc>` have
ids of their own (`chart-<id>-title`), never those of the page's headings.

## The tunnel

1. MatOS opens `wss://services.mattiverse.de/api/v1/tunnel` (Bearer key): the **control** connection. One per installation; a new one replaces the old.
   The service sends `{"type":"ping"}` every 30 s, MatOS answers `{"type":"pong"}`; MatOS reconnects with a back-off of 1, 2, 5, 10, 30, 60 s.
2. A visitor connects to the edge on 443 (or 80). The edge reads the ClientHello (or the request head) up to 16 KiB / 5 s, finds the installation by the
   host name (`anna.my…` or `*.anna.my…`) and sends on the control connection `{"type":"open","id":"<uuid>","port":443}` (or `80`).
3. MatOS opens `wss://services.mattiverse.de/api/v1/tunnel/stream/{id}` (Bearer key), connects to Matcad's Caddy on its shared Docker network
   (port 443 or 80) and copies bytes both ways as binary WebSocket frames. The edge first sends the bytes it has read already. A stream that MatOS does not
   pick up within 10 s is closed.
4. Either side closing ends the stream (a close of one direction is passed on as a half-close first). An installation that is not connected:
   the edge closes the connection (443) or answers `502` with a short page "This MatOS is offline" (80). A stream that is not picked up in time:
   closed (443) or `502` "did not answer" (80). A name in the zone that nobody holds: closed (443) or `404` (80).

Which names go where: `{name}.{zone}` and `<app>.{name}.{zone}` go to the installation `{name}`; a name deeper than that
(`a.b.{name}.{zone}`) is held by nobody (closed on 443, `404` on 80): MatOS never uses one, and every further level would be one more name a tenant
could order certificates for against the shared quota (below). The zone itself, names outside it, a ClientHello without SNI and a request without
`Host` go to the fallback (`Services__Edge__FallbackHttps`/`FallbackHttp`, raw TCP, the peeked bytes first) or are closed (`404` on 80) when none is
set. What is not TLS on 8443 or not HTTP on 8081, is larger than 16 KiB before the name or slower than 5 s, is closed.

**Port 80 is routed per request, 443 per connection.** A TLS connection cannot change its SNI. A plain HTTP connection can carry many requests, and a
proxy in front of the edge (server1's Caddy or Traefik) reuses its idle connections for any host. So the HTTP edge reads every request head and the
framing of its body (`Content-Length`, `chunked`) and ends the connection at the first request for another destination (another installation, or
the fallback): a client retries such a request on a new connection, and no request ever reaches an installation it was not meant for (otherwise
installation A could answer the ACME HTTP-01 challenge of B's name). Anything two servers could read differently (two `Host` headers, both body
framings, a bare line feed, `CONNECT`) ends the connection. A protocol switch (a WebSocket on port 80) works as the first request of a connection
only; after its `101` the connection passes unread. The proxy in front should still not keep idle connections to 8081 (`deploy/services/README.md`).

A connection without a byte in either direction for 5 minutes is closed (`Services__Edge__IdleTimeoutSeconds`), and each visitor address has its share
of the edge (`MaxConnectionsPerAddress`, `NewConnectionsPerAddressPerMinute`), so one host can neither fill the edge nor all streams of one installation.

A control connection may be open in either mode (the edge passes on whatever arrives); MatOS stops it in direct mode. One that does not answer
the pings is closed at the last ping tick before 90 s without a pong would be passed (with pings every 30 s: 90 s after the last pong).

Limits: the visitors' IP addresses are not passed on to the installation (Caddy sees the tunnel); a later PROXY protocol header in the stream can
change that. The edge itself reads the PROXY protocol from a proxy in front of it (`Services__Edge__ProxyProtocol`) and writes it to the fallback
(`Services__Edge__FallbackProxyProtocol`).

## DNS (direct mode)

The service is the name server of the zone when it is delegated: `SOA`, `NS` (the configured names), and for every installation
`{name}.{zone}` and `*.{name}.{zone}` (`A`/`AAAA`, TTL 60): its public IP in direct mode, the edge (server1) in tunnel mode. The zone itself answers the edge.
`TXT` only at `_acme-challenge.{name}.{zone}`: the values of the DNS challenge the installation set (TTL 10, "One certificate for a free address"); everywhere
else a `TXT` query has no data.
Unknown names are `NXDOMAIN`, a type without data `NOERROR` with the `SOA` (negative caching), other zones and classes `REFUSED` (no recursion),
other opcodes `NOTIMP`, malformed queries `FORMERR`, zone transfers (`AXFR`, `IXFR`) `REFUSED`. A name server inside the zone
(`ns1.my.mattiverse.de`) answers the edge's address. Answers over UDP are at most 512 bytes (else `TC`, the client retries over TCP). A label that
holds a byte a name cannot (a `.` inside a label above all) matches no name. Names deeper than `<app>.{name}.{zone}` are `NXDOMAIN`, as on the edge.
The names and addresses are kept in memory (refreshed by every change through the API, reloaded every 5 minutes), so a flood of random names
never reaches the database. TCP: at most 8 connections per address, each ends after 2 minutes or 100 queries.

## DynDNS for everybody (`https://my.mattiverse.de`)

The same names, for people **without MatOS**: a FritzBox, ddclient, Matddns, a script. The page is the zone itself, `https://my.mattiverse.de`
(any request whose `Host` is `Services__Zone`; the same page is at `/dyndns` on every host, so `https://services.mattiverse.de/dyndns` works too).
Razor Pages in the look of every Mat app (`Pages/DynDns`: Index, Manage, Rules; the layout `_Public`), with one script of the service's own
(`/js/dyndns.js`) beside MatUi's; the strict policy of the public pages ("The pages" above). No cookies, no third party, no captcha service.

- **With the accounts** (`Services__Accounts__Required`, the default) a new name comes from the portal (*Addresses, New address, For a router or a
  script*): the page says so with *Create an account* and *Sign in*, and its registration form is refused (`403`). *Manage your name* and the port check stay
  for everybody, with the key of a name. The rest of this section is the page without the accounts.
- **Pick a name**: a field with a live check (`GET /api/v1/names/{name}`, the same name rules); *Get my name* registers it through the same
  registration as the API (the same limits per address and per hour). Such a name is marked **DynDNS-only** (`Instance.DynDnsOnly`), starts in
  **direct** mode without an address (the DNS answers it with no data until the first update) and never uses the tunnel: the tunnel endpoint
  answers `403`, `PUT /api/v1/instance {mode: "tunnel"}` `409 dyndns-only`, custom domains `409 dyndns-only`.
- The answer shows the **key once** (with a copy button) and the settings:
  - FritzBox (*Internet > Permit Access > DynDNS*, provider *User-defined*): Update URL
    `https://services.mattiverse.de/nic/update?hostname=<domain>&myip=<ipaddr>&myipv6=<ip6addr>`, domain name `name.my.mattiverse.de`, user name
    `name`, password the key. A FritzBox without IPv6 sends `myipv6=` empty; the stored IPv6 then stays.
  - Matddns: a domain group of the kind `DynDns`, `updateUrl` `…/nic/update?hostname={hostname}&myip={ipv4}&myipv6={ipv6}`, user `name`, password the key.
  - ddclient: `protocol=dyndns2`, `use=web, web=https://services.mattiverse.de/ip`, `server=services.mattiverse.de`, `ssl=yes`, `login`, `password`, the name.
  - curl: `curl -u 'name:key' 'https://services.mattiverse.de/nic/update?hostname=name.my.mattiverse.de'`.
- **Manage your name** (`/dyndns/manage`): name and key in a POST form, nothing kept after the page (each further form carries them again as hidden
  fields; the page is `no-store`). It shows IPv4, IPv6, the last update and the last change, *Update now from this browser* (the browser's own
  address, only a public one), the port check (only when the browser comes from the name's own address), and *Give the name back* (a checkbox
  confirms). A name of a MatOS installation is refused there ("manage it in MatOS").
- **Rules** (`/dyndns/rules`): what a name is, the limits, the expiry, no abuse, what is stored.

**Abuse protection.** Every form is a POST that must pass the **same-origin check** (`Origin`, else `Referer`, must name the request's host; else
`403`). The registration form carries a **signed one-time token** (HMAC with a key made at start, 30 minutes, used once) with a **proof of work** on
it: SHA-256 of `token:nonce` must start with `Services__ProofOfWorkBits` zero bits (the page's script finds the nonce, about a second), and a
**honeypot** field people never see. On top of that the registration limits of the API (5 names per address and day, 60 of everybody per hour)
and the rate limits per minute. A name that receives **no address within 7 days** of its registration is given back automatically: the same
`InstanceExpiry` as for MatOS names, whose "used" is a tunnel or an address through `/nic/update` (a DynDNS name has no tunnel, so it is its first
address). A name that is used stays.

**DNS.** A DynDNS-only name is an instance in direct mode, so the authoritative DNS answers `name.my.mattiverse.de` and `*.name.my.mattiverse.de`
with its stored IPv4 (`A`) and IPv6 (`AAAA`); names in tunnel mode still answer the edge, and the zone itself (`my.mattiverse.de`, the page) the
edge's address (server1) too. The page is reached through the normal reverse proxy (Matcad terminates TLS for `my.mattiverse.de` and proxies to
port 8080): the edge's passthrough only takes names **with** a label below the zone (`anna.my…`, `x.anna.my…`), never the apex.

## Check my ports

"Is my router forwarding?" for everybody, on the page and as `POST /api/v1/ports/check` (MatOS's setup assistant calls it from the home server, so
the caller is the home connection). The service connects to the **caller's own address** (the client address after the trusted-proxy rules; one
request has one address, IPv4 or IPv6) and **never** to an address from the request, never to one that is not public (`422 not-public`). Ports 80
and 443 always, plus one port the person chooses; a TCP connect with a 3 s timeout (`open`, `closed` when refused, `filtered` when nothing
answers), and on 80/443 a `GET /` (over TLS on 443) whose `Server` header says whether a web server answers and whether it is Caddy (MatOS).
Limits: 6 checks per address (IPv6 /64) in 10 minutes, 20 per installation when MatOS signs in with its key; the installation's last result is
kept (`Instance.LastPortCheck`). The page explains the result in plain words and how to forward a port on a FritzBox.

## Your own domain through the tunnel

For people with a domain of their own whose router cannot forward ports: the domain's names reach the installation through the tunnel, like the
free names. MatOS registers a **suffix** (`POST /api/v1/instance/domains {"domain": "apps.example.com"}`); the person sets at their DNS provider

```
*.apps.example.com.   CNAME   anna.my.mattiverse.de.
```

(the apex of a domain cannot be a CNAME; MatOS uses names below it: `matnote.apps.example.com`). The service then **verifies** the record: it
asks for a name only a wildcard answers (`matos-check-<random>.apps.example.com`), else the domain itself, and follows up to 5 CNAMEs (DnsClient
against the system's name servers, 3 s a question, 10 s in all); verified when the chain reaches `{name}.{zone}` of that installation. Only a
verified domain is routed: the edge (SNI on 443, `Host` on 80) sends the domain and **every name below it** into the installation's tunnel
(the longest verified suffix wins); everything else as before. The DNS of the service is not involved: the domain lives at the person's provider,
its CNAME leads to the installation's free name, which in tunnel mode answers the edge. The certificates are the installation's (Caddy's
TLS-ALPN-01/HTTP-01 through the tunnel).

Checks run again every 6 hours (a pending domain every 15 minutes); a check that fails marks a verified domain `failed` (no longer routed), and a
domain whose checks fail for **3 days** (or that is never verified in 3 days) is removed. At most **5** domains per installation; a domain belongs
to one installation at most (unique). A verified domain cannot be taken by another installation; a pending or failed one goes to whoever proves
the CNAME (nobody can block a domain by registering it first). Never the zone, its parent (`mattiverse.de`) or a name below them. A given-back
name takes its domains with it.

The traffic for these names must reach the edge on server1: with Option B (the container holds 80/443) it does; with Option A the layer-4 routing
must send SNI it does not know to the edge (deploy/services/README.md, "Custom domains").

## Setting it up on server1 (once)

1. DNS of `mattiverse.de` (at its provider): the wildcard `*.mattiverse.de → server1` exists already; it covers `services.mattiverse.de` **and every name
   below `my.mattiverse.de`**, so the tunnel mode needs nothing more. For the direct mode and DynDNS for everybody add `my  NS  services.mattiverse.de` (the service answers for the zone
   from then on; the wildcard no longer applies below it).
2. Run the container (`deploy/services/docker-compose.yml`) with `Services__Edge__PublicIpv4` = server1's IP.
3. Publish `https://services.mattiverse.de` **and `https://my.mattiverse.de`** (the DynDNS page; a normal route with TLS ending at the proxy, Matcad on server1) → container port 8080 through the existing proxy, and the names below `my.mattiverse.de` (not the apex) on 80/443 **unencrypted
   / passthrough** to 8081/8443: either the container takes 80/443 itself and passes every other name to the existing proxy (`FallbackHttps`/`FallbackHttp`),
   or the existing proxy routes by SNI (Caddy `layer4`, nginx `stream` with `ssl_preread`, Traefik `HostSNI`; examples in `deploy/services/README.md`).
4. For the direct mode and the DynDNS names: 53/udp and 53/tcp → container port 5353.

**The client address must survive the way in.** The registration limits, the API's rate limits and the address `/nic/update` stores all use the
client address that the proxy in front of port 8080 reports in `X-Forwarded-For`. If that proxy only sees a constant address (`127.0.0.1` behind an
nginx `stream` server, the container's own address when the edge passes `services.mattiverse.de` to it as a fallback in Option B), every visitor of the
world becomes one client: five registrations a day for everybody, and a forged `X-Forwarded-For` passes as the client (the constant address is a
trusted private one). So whatever passes TLS at layer 4 in front of the existing proxy must send the PROXY protocol, and the existing proxy must read
it: in Option B `Services__Edge__FallbackProxyProtocol=true`, in the nginx variant of Option A a `stream` server with `proxy_protocol on`. The same
keeps the IP allow-lists of server1's other sites working. Examples in `deploy/services/README.md`.

**Certificates and cookies: `my.mattiverse.de` must be on the [Public Suffix List](https://publicsuffix.org) before the service is opened to the
public.** Until browsers and Let's Encrypt know that entry, every installation is a subdomain of the one registrable domain `mattiverse.de`, shared by
strangers and by the owner's own sites:

- Let's Encrypt allows 50 new certificates per registered domain and week. One tenant can order 50 certificates for app names of its own through its
  tunnel and leave no certificate for any other installation, nor for the owner's own sites on `mattiverse.de`, for the rest of the week. The edge
  only serves `<app>.{name}.{zone}`, no deeper names, which narrows this but does not prevent it. The wildcard certificate of the DNS challenge ("One
  certificate for a free address") makes it one certificate per installation for a MatOS that uses it, but a tenant can still order certificates per name
  through the tunnel.
- Cookies: a page on `evil.my.mattiverse.de` may set a cookie for `Domain=my.mattiverse.de` or `Domain=mattiverse.de`. Every installation then receives
  it with its own requests (session fixation, a login as the attacker, or a cookie bomb that makes every installation answer `431` for that
  browser), and every cookie one of the owner's sites scopes to `.mattiverse.de` is sent to every installation.

With the entry each installation is a site of its own for browsers (cookies stay inside it) and counts on its own for Let's Encrypt. Better still,
serve the free names from a registrable domain that is used for nothing else (`Services__Zone`), so the owner's sites never share a cookie scope or a
certificate quota with strangers.

## MatOS's side

- `SystemConfig.Hosted`: `name`, `zone`, the key (protected), `mode`. `SystemConfig.Cloud`: the link to the Mattiverse account (the e-mail address, the
  name of this MatOS, the installation, its key protected). `MatOS__ServicesUrl` (default `https://services.mattiverse.de`).
- **The Mattiverse account** (`CloudLinkService`, the card `_CloudLink` with `js/cloud-link.js`, `/api/cloud/link`): *Sign in with your Mattiverse account*
  in the first start (the panel of the free address) and in *Settings, Address* starts the device flow, shows the code and *Open the Mattiverse Cloud*, and asks
  until the person confirmed it; then the key is stored and a free address from before the accounts is claimed. *Create one* opens the sign-up. *Unlink*
  (Settings) is a job: the cloud forgets the installation, MatOS forgets the free address (it stays in the account). `CloudHeartbeat` calls the cloud every
  ten minutes; a key it refuses (unlinked in the portal, the account deleted) ends the link here too. Without a link MatOS works on: at home, or with a domain
  of its own; only the free address, the tunnel and the check from outside wait for it.
- The setup assistant: *How do you reach your apps?* — **a free address** `<name>.my.mattiverse.de` (the default; the account first, then the name, checked while
  typing), **my own domain** (with the DNS account), or **only here at home** (no address: every app gets a port of this machine). For a free address it
  registers the name through the account (`POST /api/v1/installation/addresses`; without a link the test says *Sign in with your Mattiverse account first*), sets the base domain to `<name>.my.mattiverse.de` without a DNS account of the person and starts the tunnel. The certificate is one for `*.<name>.my.mattiverse.de` through the DNS challenge of the service ("One certificate for a free address"; an older Matcad or service: one per app name with the HTTP/TLS challenge).
- `TunnelClient` (a hosted service in MatOS): keeps the control connection while `Hosted.Mode` is `tunnel` and pipes the streams to Matcad's Caddy.
- Direct mode: a Matddns domain group of kind `DynDns` with
  `updateUrl` = `<ServicesUrl>/nic/update?hostname={hostname}&myip={ipv4}&myipv6={ipv6}` (Matddns takes the URL as a template: it fills the
  placeholders and appends nothing, and drops the parameter of the family a record does not have; a bare `/nic/update` would arrive without
  `hostname` and get `notfqdn`), `username` = name, `password` = key, the record `<name>.my.mattiverse.de`, `managedBy: matos`. MatOS creates the
  group first and waits for its first `good`: `PUT /api/v1/instance {mode: "direct"}` is refused (`409 no-public-ip`) until an address is stored.
  Then the tunnel stops.
- *Settings → Address*: the Mattiverse account, the addresses of the account this MatOS can use (*Use it here*), a new one, the address, the mode, whether the
  tunnel is connected, *Check direct access*, the switch, *Give the name back*.
- The tunnel name of an own domain ("Your own domain through the tunnel") is a name of the account too; the port check of an own domain uses the key of the link.

## The notification relay (designed, not built)

**Not built and not deployed.** MatOS Services is deployed only on the owner's go; this relay is a design for later (docs/ARCHITECTURE.md "Notifications", "The
fallback relay in MatOS Services"). MatOS sends its mail only through MatSMTP, and MatSMTP needs an account to deliver through. For a person without one, MatSMTP
could choose **MatOS Services** as its upstream. The service would then pass the mail on through **the System mail** (the owner's own mail server, "The System
mail" above; decided: no paid provider, no port 25 from server1) and deliver only mail it can never be abused for:

- **Who may use it:** only an instance linked to a Mattiverse account (its key `mvi_`), or one registered for the free address with the key it already has; a
  blocked account or name, or a returned one, ends it at once.
- **To whom:** only the instance's own **verified addresses**. An instance asks to verify an address (`POST /api/v1/instance/mail/addresses {address}`); the service
  sends one mail with a link of a single use, the address counts once the link is opened, and at most a few addresses per instance. A mail whose recipients are not
  all verified is refused (`403 not-verified`); there is no BCC and no other recipient.
- **How much:** a strict **daily limit** per instance (say 50 mails, 256 KB each), counted like the statistics; above it `429 limit` and MatSMTP keeps the mail queued
  until the next day. An admin can lower the limit or block the relay for an instance in */admin*.
- **As whom:** the sender is the System mail's sender address (or another address the owner's mail server may send as), the display name the instance's name,
  `Reply-To` the verified address; SPF, DKIM and DMARC are those of the System mail's sender domain, set at the owner's mail server ("The System mail"). The
  instance cannot choose another sender.
- **The API** (a sketch): `POST /api/v1/instance/mail` with the message (subject, text, optional HTML, the recipients), answered `202` with an id; MatSMTP treats the
  service as one more upstream with its own queue and retries; the service submits each accepted mail through the System mail (`SystemMail.SendAsync`).
- **Decided** (2026-11-29): the upstream is the System mail, the owner's own mail server; no paid transactional provider, no port 25 from server1.

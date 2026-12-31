# The shop on one server

Everything runs from `infra/server` with one command, `./shop`. The server runs the site, the API, Keycloak, Redis
and Caddy, which takes care of the HTTPS certificates. The database and the product photos live
outside, so losing the server loses no orders.

One server has a price: while it is down, the shop is down. [Bringing the shop back](#bringing-the-shop-back) is
tested by a drill, so do not be afraid to use it.

## What you need

| What | Details |
|---|---|
| A server | Ubuntu or Debian, 2 processors, 4 GB of memory, 40 GB of disk. Open ports 80, 443 and SSH only |
| Three names in DNS | For the shop, the API and sign-in, such as `shop.`, `api.` and `auth.example.com`, all pointing to the server |
| Managed PostgreSQL | Point-in-time recovery on, at least 50 connections. Two empty databases, `netcommerce` and `keycloak`, that belong to the user of the shop |
| The CA certificate of the database | The service offers it for download, often as `ca-certificate.crt` or a “CA bundle”. Without it the shop does not start: this is how it knows that nobody stands between it and the database |
| A photo bucket | S3-compatible, public to read |
| A backup bucket | S3-compatible, private, best at another company |
| SendGrid, Stripe | A verified sender. Live keys. The Stripe webhook goes to `https://<API_HOST>/api/webhooks/stripe` |
| A heartbeat check | At [healthchecks.io](https://healthchecks.io) or a similar service: period 5 minutes, grace 10 minutes. Connect your email and Telegram there |

The site has the addresses built in. Before the first release set `PROD_API_ORIGIN` (`https://api.example.com`),
`PROD_PUBLIC_ORIGIN` and `PROD_STORAGE_ORIGIN` in GitHub: **Settings → Environments → production**. They must match `.env`.

## First install

```bash
curl -fsSL https://get.docker.com | sudo sh
sudo git clone https://github.com/NikaNats/NetCommerce.git /opt/netcommerce
cd /opt/netcommerce/infra/server
sudo ./shop init              # creates .env with fresh secrets
sudo nano .env                # fill in the empty values
sudo nano database-ca.crt     # paste the CA certificate of the database
sudo ./shop update v1.0.0
sudo ./shop backup
sudo ./shop schedule          # a backup every night, a check every 5 minutes
```

**Put a copy of `.env` in a password manager.** Backups are encrypted with `BACKUP_PASSWORD`, and nobody can open them
without it.

`DB_HOST` must be the name that the database service gives, not an IP address, because the certificate is for that name.

If the images on GitHub are private, first run `sudo docker login ghcr.io` with a token that can read packages.

### The first administrator

The Keycloak console is not on the internet. Open a tunnel from your computer:

```bash
ssh -L 8081:localhost:8081 you@server
```

Open `http://localhost:8081/admin`, sign in as `admin` with `KEYCLOAK_ADMIN_PASSWORD`, choose the realm `netcommerce` and
give the realm role `admin` to the account of the person. In the realm `master` create your own administrator and delete
the temporary `admin`.

## Every day

| Command | What it does |
|---|---|
| `./shop update v1.2.0` | Backs up, updates the database, starts that version. If it does not answer within 4 minutes, the old version starts again |
| `./shop rollback` | Starts the version before. Changes in the database stay |
| `./shop backup` | Copies both databases and the photos to the backup bucket, encrypted. Dumps are kept for `BACKUP_KEEP_DAYS` |
| `./shop check` | Looks for problems and tells the heartbeat service |
| `./shop status`, `./shop logs api` | What runs, and what it says |

An update takes the shop down for less than a minute. `rollback` works once after an update. A release must
therefore only add to the database: the version before it has to work with the new tables.

To change a setting, edit `.env` and run `./shop update` with the version that is already running. Settings that
`compose.yaml` does not name, such as coupons, go into `api.env`, one `Name__Of__Setting=value` a line.

## Alerts

| What happened | How you learn |
|---|---|
| The server, the network or the site is down | The heartbeat stops and the service writes to you |
| A part stopped, the disk is 85% full, a message failed for good, or there was no backup for 26 hours | `./shop check` reports it to the same service |
| An order was paid, could not be completed and could not be refunded | Email to `ALERT_EMAIL` |
| Stripe and the shop disagree about a payment, or a buyer disputes one | Email to `ALERT_EMAIL` |

## Bringing the shop back

For a new server: repeat the first install up to `./shop init`, but put your saved `.env` there instead, and
`database-ca.crt` next to it.

- **The database is fine:** run `./shop update` with the version that was running. Nothing else is lost
  except baskets and sign-in sessions.
- **The database is damaged or gone:** try the point-in-time recovery of the database service first. It loses minutes, a
  backup loses up to a day. If that is not possible, create two empty databases, put their address into `.env`, then:

  ```bash
  git checkout v1.0.0 && echo 1.0.0 > .version    # the version the backup was made with
  ./shop restore                                  # the newest backup, or name one
  ```

  `restore` refuses a database that is not empty. The time it took is in `restore.log`.

After restoring a backup, compare the lost hours with the payments in Stripe. The daily comparison reports payments that
have no order.

Personal data that was erased from the shop stays in backups until they expire. After a restore, erase it again.

## The drill

`infra/server/drill/drill.sh <api image> <web image>` does all of the above on an empty machine: installs, updates, survives a
broken release, rolls back, loses the server with both databases and the photos, and restores them. GitHub runs it for
every change of the server setup. Do it once by hand on the real server before launch, and write down how long it took.

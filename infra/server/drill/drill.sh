#!/usr/bin/env bash
# Proves on an empty machine that ./shop can install, update, roll back, back up and bring the
# shop back after the server and the database are gone. Everything it starts is thrown away.
#
#   infra/server/drill/drill.sh <api image> <web image>
#
# The committed version of the repository is what gets tested. Needs ports 80 and 443.
set -euo pipefail

api_image=${1:?api image}
web_image=${2:?web image}
repository=$(git -C "$(dirname "$0")" rev-parse --show-toplevel)
export DRILL_DIR; DRILL_DIR=$(mktemp -d)
export COMPOSE_FILE=compose.yaml:drill/compose.yaml COMPOSE_PROJECT_NAME=netcommerce-drill
hosts=(shop.drill.test api.drill.test auth.drill.test)

step() { printf '\n=== %s\n' "$*"; }
fail() { echo "DRILL FAILED: $*" >&2; exit 1; }
expect() { [ "$2" = "$3" ] || fail "$1: expected '$3', got '$2'"; echo "ok: $1"; }

cleanup() {
  local status=$?

  (compose --profile tools down -v --remove-orphans) >/dev/null 2>&1 || true
  docker image rm -f drill/netcommerce-{api,web}:0.0.{1,2,3} >/dev/null 2>&1 || true
  rm -rf "$DRILL_DIR"
  exit $status
}
trap cleanup EXIT

server=$DRILL_DIR/server
compose() { cd "$server/infra/server" && VERSION=$(cat .version 2>/dev/null || echo 0.0.1) docker compose "$@"; }
shop() { (cd "$server/infra/server" && ./shop "$@"); }
sql() { (compose exec -T postgres psql -XAtU drill -d "$1" -c "$2"); }
rclone() { (compose --progress quiet run --rm --quiet-pull -T rclone "$@"); }
version() { (compose exec -T api printenv >/dev/null 2>&1 || true; compose ps --format '{{.Image}}' web); }
heartbeats() { (compose logs heartbeat) | grep -c "\"uri\":\"/ping$1\"" || true; }

new_server() {
  rm -rf "$server"
  git clone -q "$DRILL_DIR/origin" "$server"
}

outside_services() {
  (compose up -d --wait postgres) >/dev/null 2>&1
  (compose up -d photo-bucket backup-bucket heartbeat) >/dev/null 2>&1
  sql netcommerce 'create database keycloak' >/dev/null
}

step "Preparing three releases; the third one has a broken site"
git clone -q --no-hardlinks "$repository" "$DRILL_DIR/origin"
for n in 1 2 3; do
  git -C "$DRILL_DIR/origin" -c user.name=drill -c user.email=drill@drill.test tag -a "v0.0.$n" -m drill
  docker tag "$api_image" "drill/netcommerce-api:0.0.$n"
  docker tag "$web_image" "drill/netcommerce-web:0.0.$n"
done
docker pull -q redis:8-alpine >/dev/null
docker tag redis:8-alpine drill/netcommerce-web:0.0.3

mkdir "$DRILL_DIR/ca"
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 3650 -subj '/CN=Drill CA' \
  -addext basicConstraints=critical,CA:TRUE -addext keyUsage=critical,keyCertSign,cRLSign \
  -keyout "$DRILL_DIR/ca/ca.key" -out "$DRILL_DIR/ca/ca.crt" 2>/dev/null
# The certificate of the database, signed by the same authority. "wrong" is for the check below.
openssl req -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -subj '/CN=postgres' \
  -keyout "$DRILL_DIR/ca/database.key" -out "$DRILL_DIR/ca/database.csr" 2>/dev/null
openssl x509 -req -in "$DRILL_DIR/ca/database.csr" -CA "$DRILL_DIR/ca/ca.crt" -CAkey "$DRILL_DIR/ca/ca.key" -CAcreateserial \
  -days 3650 -extfile <(echo subjectAltName=DNS:postgres) -out "$DRILL_DIR/ca/database.crt" 2>/dev/null
openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -days 3650 -subj '/CN=Another CA' \
  -keyout /dev/null -out "$DRILL_DIR/wrong-ca.crt" 2>/dev/null
chmod -R a+rX "$DRILL_DIR/ca" && chmod a+r "$DRILL_DIR/ca/"*.key
chmod a+rx "$DRILL_DIR"
export CADDY_OPTIONS=$'local_certs\npki {\nca local {\nroot {\ncert /drill/ca.crt\nkey /drill/ca.key\n}\n}\n}'
SHOP_CURL_OPTIONS="--noproxy drill.test --cacert $DRILL_DIR/ca/ca.crt"
for host in "${hosts[@]}"; do SHOP_CURL_OPTIONS+=" --resolve $host:443:127.0.0.1"; done
export SHOP_CURL_OPTIONS

new_server
shop init
set_values() {
  local pair
  for pair in "$@"; do sed -i "s|^${pair%%=*}=.*|$pair|" "$server/infra/server/.env"; done
}
set_values SHOP_HOST="${hosts[0]}" API_HOST="${hosts[1]}" AUTH_HOST="${hosts[2]}" \
  DB_HOST=postgres DB_USER=drill DB_PASSWORD=drill-password \
  STORAGE_ENDPOINT=http://photo-bucket:9000 STORAGE_ACCESS_KEY=drill STORAGE_SECRET_KEY=drill-secret \
  STORAGE_BUCKET=photos STORAGE_PUBLIC_URL=https://photos.drill.test \
  BACKUP_ENDPOINT=http://backup-bucket:9000 BACKUP_ACCESS_KEY=drill BACKUP_SECRET_KEY=drill-secret BACKUP_BUCKET=backups \
  ALERT_EMAIL=owner@drill.test HEARTBEAT_URL=http://127.0.0.1:18000/ping \
  SENDGRID_API_KEY=SG.drill MAIL_FROM=shop@drill.test MAIL_FROM_NAME=Drill \
  STRIPE_SECRET_KEY="sk_live_$(openssl rand -hex 12)" STRIPE_PUBLISHABLE_KEY="pk_live_$(openssl rand -hex 12)" \
  STRIPE_WEBHOOK_SECRET="whsec_$(openssl rand -hex 16)" \
  SHOP_LEGAL_NAME=Drill SHOP_IDENTIFICATION_NUMBER=000000000 SHOP_ADDRESS=Tbilisi SHOP_EMAIL=shop@drill.test SHOP_PHONE=+995000000000
echo IMAGE_REPOSITORY=drill >> "$server/infra/server/.env"
cp "$DRILL_DIR/ca/ca.crt" "$server/infra/server/database-ca.crt"
outside_services

step "A database with a certificate of someone else is refused"
database_answers() { (compose --progress quiet run --rm --quiet-pull -T postgres-tools psql -XAtd netcommerce -c 'select 1') 2>&1 || true; }
expect "the right certificate" "$(database_answers)" 1
cp "$DRILL_DIR/wrong-ca.crt" "$server/infra/server/database-ca.crt"
[[ $(database_answers) == *"certificate verify failed"* ]] || fail "a wrong certificate was accepted"
echo "ok: the wrong certificate"
cp "$DRILL_DIR/ca/ca.crt" "$server/infra/server/database-ca.crt"

step "First install"
shop update v0.0.1
expect "running version" "$(version)" drill/netcommerce-web:0.0.1
expect "admin console is not public" \
  "$(curl -s $SHOP_CURL_OPTIONS -o /dev/null -w '%{http_code}' "https://${hosts[2]}/admin/")" 404
expect "sign-in page answers" "$(curl -s $SHOP_CURL_OPTIONS -o /dev/null -w '%{http_code}' \
  "https://${hosts[2]}/realms/netcommerce/protocol/openid-connect/auth?client_id=netcommerce-web&response_type=code&scope=openid&redirect_uri=https://${hosts[0]}/callback&code_challenge=E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM&code_challenge_method=S256")" 200

step "The check reports what is wrong"
if shop check; then fail "the check missed that there is no backup"; fi
expect "heartbeat was told about the problem" "$(heartbeats /fail)" 1

step "Something to lose: a product, a photo and a customer"
sql netcommerce "insert into catalog.categories(\"Id\",\"Name\",\"Slug\",\"DisplayOrder\") values ('11111111-1111-1111-1111-111111111111','Lamps','lamps',1);
insert into catalog.products(\"Id\",\"Name\",\"Description\",\"Sku\",price,currency,\"WeightKg\",\"CategoryId\",\"Status\",\"Slug\") values ('22222222-2222-2222-2222-222222222222','Desk lamp','-','LAMP-1',120,'GEL',1,'11111111-1111-1111-1111-111111111111','Published','desk-lamp')" >/dev/null
(compose --progress quiet run --rm -T --entrypoint sh rclone -c 'echo photo > /tmp/lamp.jpg && rclone copy /tmp/lamp.jpg photos:photos/products')
(compose exec -T keycloak sh -c '/opt/keycloak/bin/kcadm.sh config credentials --config /tmp/kc --server http://localhost:8080 --realm master --user admin --password "$KC_BOOTSTRAP_ADMIN_PASSWORD" && /opt/keycloak/bin/kcadm.sh create users --config /tmp/kc -r netcommerce -s username=nino@drill.test -s email=nino@drill.test -s enabled=true') >/dev/null 2>&1

step "Update; a backup is made first"
shop update v0.0.2
expect "running version" "$(version)" drill/netcommerce-web:0.0.2
shop check
expect "heartbeat was told that all is well" "$(heartbeats '')" 1

step "A release that does not work goes back by itself"
sed -i 's/SECONDS + 240/SECONDS + 40/' "$server/infra/server/shop"
git -C "$server" -c user.name=drill -c user.email=drill@drill.test commit -qam 'shorter wait' && git -C "$server" tag -f v0.0.3 >/dev/null 2>&1
git -C "$DRILL_DIR/origin" fetch -q "$server" 'refs/tags/v0.0.3:refs/tags/v0.0.3' --force
if shop update v0.0.3; then fail "a broken release counted as a success"; fi
expect "running version" "$(version)" drill/netcommerce-web:0.0.2

step "Rollback by hand"
shop update v0.0.1
expect "running version" "$(version)" drill/netcommerce-web:0.0.1
shop rollback
expect "running version" "$(version)" drill/netcommerce-web:0.0.2

step "The server, the database and the photos are gone"
cp "$server/infra/server/.env" "$DRILL_DIR/password-manager.env"
(compose --profile tools stop) >/dev/null 2>&1
(compose --profile tools rm -f) >/dev/null 2>&1
for volume in $(docker volume ls -q --filter "label=com.docker.compose.project=$COMPOSE_PROJECT_NAME" | grep -v backup-bucket); do docker volume rm "$volume" >/dev/null; done
new_server
cp "$DRILL_DIR/password-manager.env" "$server/infra/server/.env"
cp "$DRILL_DIR/ca/ca.crt" "$server/infra/server/database-ca.crt"
git -C "$server" checkout -q v0.0.2
echo 0.0.2 > "$server/infra/server/.version"
outside_services

step "Restore on an empty server"
shop restore
expect "the product is back" "$(sql netcommerce 'select "Slug" from catalog.products')" desk-lamp
expect "the customer is back" "$(sql keycloak "select username from user_entity where username like 'nino%'")" nino@drill.test
expect "the photo is back" "$(rclone cat photos:photos/products/lamp.jpg | tr -d '\r')" photo
expect "the site shows the product" \
  "$(curl -s $SHOP_CURL_OPTIONS -o /dev/null -w '%{http_code}' "https://${hosts[0]}/products/desk-lamp")" 200
if shop restore 2>/dev/null; then fail "restore ran over a living shop"; fi
echo "ok: restore refuses a database that is not empty"

step "All passed. $(cat "$server/infra/server/restore.log")"

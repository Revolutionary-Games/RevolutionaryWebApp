# README

This is a web app that has various features to help in the development of Thrive.

## System dependencies

### Database setup

RevolutionaryWebApp requires a PostgreSQL database to operate.

You can create a new account and a database for the account with `psql`:
```sql
CREATE USER revolutionarywebapp WITH LOGIN PASSWORD 'PUTAPASSWORDHERE';
CREATE DATABASE revolutionarywebapp OWNER revolutionarywebapp;
```

Data protection keys are stored in a separate database, which can be
created the same way (for example `revolutionarywebapp_keys` with its
own user). Its connection string is `ConnectionStrings:KeyDBConnection`.
Without it the keys are stored in Redis, which is only recommended for
development.

### Redis (compatible)

Redis is basically required to run the app. A Redis alternative like
KeyDB is recommended.

The connection string to redis is configured in the app
configuration. It's recommended to have a password on the redis.

Weekly download quotas use the shared Redis connection. Set `DownloadQuota:ExemptIPs`
(`DownloadQuota__ExemptIPs` as an environment variable) to a comma-separated list
of IP addresses to exempt anonymous downloads, such as requests from CI. The
default is `::1,127.0.0.1`. Authenticated downloads count toward the user's quota.
The app trusts forwarded headers from `127.0.0.1` and `::1` by default, so a
local Caddy reverse proxy needs no extra configuration. For a proxy that connects
from another address, add its IP to the `ForwardedHeaders:KnownProxies` JSON array.

### Remote S3 Storage

Various features require (but these features are optional so you can
setup a site without this but many features will be unavailable) an S3
storage bucket. It's recommended to have a separate LFS and general
file storage buckets.

The buckets need to specify their access details, and the keys for the
buckets need the following kind of permissions:
```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": [
        "s3:Get*",
        "s3:List*",
        "s3:Put*",
        "s3:Delete*",
        "s3:AbortMultipartUpload"
      ],
      "Resource": [
        "arn:aws:s3:::bucket-name/*"
      ]
    },
    {
      "Effect": "Allow",
      "Action": [
        "s3:ListMultipartUploadParts",
        "s3:ListBucketMultipartUploads",
        "s3:ListBucket"
      ],
      "Resource": [
        "arn:aws:s3:::bucket-name"
      ]
    }
  ]
}
```

Note that LFS bucket doesn't require the multipart permissions as that
is not used there.

For providing downloads a CI system from bunny.net is used. To
configure that you should add separate access key with only the `Get`
and `List` actions allowed on it.

## Site configuration

To configure the site in production you should use environment
variables with double underscores, for example: `Tasks__ThreadCount=1`

One of the most important things is to define the `BaseUrl` with a
trailing slash. For development environment this is already included
in the template.

To setup local running in development mode, copy the
`appsettings.Development.json.template` file without the `.template`
suffix and edit with your database details and potentially other
tweaks.

Now you can use the dotnet tool to setup the local database (run in the Server folder):
```sh
dotnet ef database update --context ApplicationDbContext
```

Note that this repo contains a helper tool that allows more easily
running the `ef` tool:

```sh
dotnet run --project Scripts -- ef -m
```

There's also an option to install or update the `ef` tool to the right
version.

After that running in development should work if you execute
the following in the Server folder:
```sh
dotnet watch run
```

Then the development site should be available at http://localhost:5000
now.

A data protection certificate is required, it can be generated with:
```sh
openssl req -x509 -newkey rsa:4096 -keyout key.pem -out cert.pem -sha256 -days 3650 -nodes
```

In the future changing the key algorithm to `ed25519` might be possible.

Once generated the contents of the files need to be put into the right
`Certificate` and `KeyPEM` fields in the web app config JSON /
environment variable.

## Running

When cloning this repository, you need to clone
recursively. Alternatively (and also when submodules are updated) you
need to run:

```sh
git submodule update --init --recursive
```

The server computer needs the `aspnetcore-runtime-10.0` package (at
the time of writing) and Caddy installed. The production setup runs the
app as a systemd service with Caddy in front of it serving the static
files and acting as a reverse proxy. Additionally of course the database
and redis can be ran on the same server. If you want to run everything
in containers instead, see "Running with Docker" below.

There are example Caddy and systemd files in the `templates` folder:

- `revolutionarywebapp.service.template` goes to
  `/etc/systemd/system/revolutionarywebapp.service`
- `service_config.template` goes to `/etc/revolutionarywebapp/env`
  (make it readable only by root as it contains secrets)
- `Caddyfile` goes to `/etc/caddy/Caddyfile`. Replace `{$SITE_DOMAIN}`
  with your domain. Caddy automatically gets TLS certificates for it
  once the DNS points to the server and ports 80 and 443 are open. The
  config uses a rate limit plugin, which can be installed with
  `caddy add-package github.com/mholt/caddy-ratelimit`.

Create the `revolutionarywebapp` Linux account for running the app, and
put the server files in `/opt/revolutionarywebapp/` and the client files
(the server's published `wwwroot` folder) in
`/var/www/revolutionarywebapp/`. The deploy script mentioned below can
prepare these files. Then enable and start the service with
`systemctl daemon-reload && systemctl enable --now revolutionarywebapp`,
check that it is running with `systemctl status revolutionarywebapp`, and
finally start (or reload) Caddy.

Before starting the server you need to migrate the database. To do
this use the dotnet entity framework tool to update the localhost
server, or generate SQL scripts and run them on the database server.
There's an utility script provided that can do both:

```sh
# Migrate the configured database
dotnet run --project Scripts -- ef -m
dotnet run --project Scripts -- ef -t Keys -m

# Or create an idempotent migration.sql file
dotnet run --project Scripts -- ef --sql
```

The data protection keys are stored in a separate database (configured
with `ConnectionStrings__KeyDBConnection`) which has its own migrations
(selected with `-t Keys` above).

### Getting an admin account

Migrate the database and sign in with the account that should become an
admin. On your profile (`/me`), set up two-factor authentication with an
authenticator app, confirm it with a code from the app, and save your
backup codes. Admin codes can only be redeemed after two-factor
authentication is enabled on the account.

Generate a random UUID and calculate the Base64-encoded SHA-256 hash of
its lowercase, hyphenated text. The hash is used for the database
lookup to protect against timing attacks. On Linux, run the following
commands to print the UUID and its hash in that order.

```sh
code_id="$(uuidgen --random | tr '[:upper:]' '[:lower:]')"
printf '%s\n' "$code_id"
printf '%s' "$code_id" | openssl dgst -binary -sha256 | openssl base64
```

Insert the code into the database used by the running app, substituting the
two values printed above.

```sql
INSERT INTO redeemable_codes (id, hashed_id, granted_resource)
VALUES ('UUID_GOES_HERE', 'HASH_GOES_HERE', 'GroupAdmin');
```

Enter the same UUID text under **Redeem Code** in your profile. Successful
redemption grants admin membership and deletes the single-use code. If the
request returns HTTP 400 asking you to enable two-factor authentication,
complete the setup and retry with the same code.

### CI executor

Note that when running locally (and not with the deploy script) the
CIExecutor executable is not automatically moved to the webroot,
meaning that running CI jobs on controlled servers is not possible
without a little bit of manual work.

### Stackwalk

The DevCenter uses a stackwalk service in order to decode crash dump files. This
is accessed through HTTP. You can use for example 
https://github.com/hhyyrylainen/StackWalkAsAService running on the local host.
You can find instructions in that repo on how to run the service. Note that
there needs to be a folder that both the service container and RevolutionaryWebApp
can access to have correct symbol files.

This can be setup for example with:
```sh
useradd stackwalk -s /sbin/nologin
mkdir /var/lib/revolutionarywebapp/
mkdir /var/lib/revolutionarywebapp/symbols
mkdir /var/lib/revolutionarywebapp/symbols/production
chown root:revolutionarywebapp /var/lib/revolutionarywebapp/symbols/production
chmod g+w /var/lib/revolutionarywebapp/symbols/production
```

Then the stackwalk service configured to have 
`/var/lib/revolutionarywebapp/symbols/production` as the symbols folder mounted
inside the container. The container needs to also have the same port configured
as in the following RevolutionaryWebApp configuration:
```
Crashes__Enabled=true
Crashes__StackwalkService=http://localhost:3115
Crashes__StackwalkSymbolFolder=/var/lib/revolutionarywebapp/symbols/production
```

Refer to the repository linked above for full instructions but the following
will get a running stackwalk service going:
```sh
podman run -d --rm -p 127.0.0.1:3115:9090 --mount type=bind,src=/var/lib/revolutionarywebapp/symbols/production,destination=/Symbols,ro=true,relabel=shared --name stackwalkweb hhyyrylainen/stackwalk:latest --http-port 9090
podman generate systemd --new --name stackwalkweb > /etc/systemd/system/stackwalkweb.service
# Add `User=stackwalk` to the service section and replace `%t/` with `/home/stackwalk/`
emacs /etc/systemd/system/stackwalkweb.service
systemctl daemon-reload
su - stackwalk -s /usr/bin/bash
podman run --rm --name stackwalkweb hhyyrylainen/stackwalk:latest
exit
systemctl enable --now stackwalkweb
```

Note that running as root is not recommended.

## Testing

To test the project (run the xunit tests), you need to have some extra
services setup for integration tests to work.

### Test database

Testing requires separate databases. See the database setup part for
how to setup new accounts. In addition to the other permissions the
account needs to be able to create databases:

```sql
ALTER USER revolutionarywebapp_test CREATEDB;
```

Note that while you can use a single user for testing, the unittest
and test databases need to be separate.

Now set the secrets by running in the Server.Tests folder:
```sh
dotnet user-secrets set UnitTestConnection 'User ID=revolutionarywebapp_test;Password=PASSWORDHERE;Server=localhost;Port=5432;Database=revolutionarywebapp_unittest;Pooling=true;'
```

And in the AutomatedUITests folder:
```sh
dotnet user-secrets set IntegrationTestConnection 'User ID=revolutionarywebapp_test;Password=PASSWORDHERE;Server=localhost;Port=5432;Database=revolutionarywebapp_test;Pooling=true;'
```

### Test browsers

After building the solutions, you need to install the needed playwrigth browsers using:
```
pwsh AutomatedUITests/bin/Debug/net10.0/playwright.ps1 install
```

### Running the tests

Most tests can be ran like normal.

### Local mail server

You can use mailcatcher to work as a local test email server.

## Running with Docker

The app can be ran entirely in containers instead of a system install
with the provided `compose.yaml`. It starts PostgreSQL, a Redis
compatible cache (Valkey), the app, and Caddy as the reverse proxy.
Caddy automatically gets TLS certificates for the configured domain, so
the domain's DNS needs to point to the server and ports 80 and 443 need
to be reachable from the internet.

First copy `templates/docker.env.template` to `.env` in the repository
root and fill in the values (at least `SITE_DOMAIN`, the passwords and
secrets, and the data protection certificate). Then build and start
everything:

```sh
docker compose up -d --build
```

Database migrations are ran automatically when the app container starts.
To update, pull the latest code and run the same command again. The
certificates are stored in the `caddy_data` volume.

Creating an admin redeem code:
```sh
docker compose exec db psql -U revolutionarywebapp -d revolutionarywebapp
```

And now follow the instructions in the "Getting an admin account"
section.

## Code checks

Code checks can be ran with:
```sh
dotnet run --project Scripts -- check
```

### CI container

To build a CI container image for running tests in it, use the
following command (4 is the version number):
```sh
dotnet run --project Scripts -- container 4
```

## Deploying

The official instances are installed and deployed with Ansible
playbooks kept outside this repository. Those follow the system install
described in the "Running" section, and the files in `templates` are
simplified versions of the configuration used there.

First prepare the server with all the software. For AlmaLinux / Rocky
Linux / Fedora you can install things with (Caddy is available from the
`@caddy/caddy` COPR):
```sh
dnf install aspnetcore-runtime-10.0 git rsync postgresql-server keydb caddy dnf-automatic
```
Note that the database and cache can also be on separate servers.

Additional recommended server setup:

```sh
useradd -s /usr/sbin/nologin -m revolutionarywebapp
systemctl enable firewalld --now
firewall-cmd --permanent --add-service http
firewall-cmd --permanent --add-service https
firewall-cmd --reload
```

Edit auto config to have just security upgrades (and enable it):
```sh
nano /etc/dnf/automatic.conf
systemctl enable --now dnf-automatic-install.timer
```

This repository contains a script for building the files to deploy and
creating the database migration script. The output then needs to be
copied to the server (and the migration ran on the database):
```sh
dotnet run --project Scripts -- deploy --help
```

### Extra tools

To get better release binaries some extra tools are needed.

Runtime relinking will reduce the runtime size clients need to
download. It should enable if you run the following:
```sh
dotnet workload install wasm-tools
```

Though it seems only to apply when using AOT compilation. To enable that
edit the client `.csproj` to include:

```xml
<PropertyGroup>
  <RunAOTCompilation>true</RunAOTCompilation>
</PropertyGroup>
```

Note that this increases the app download size but should help performance.

### Backups

Backup jobs run on the Ansible control node. Create a `BackupStatus` key in
**Admin → Access Keys** for the reporter. It sends JSON to
`POST /api/v1/BackupStatus` with the key in the `X-Access-Code` header.
Admins can view the run history under **Admin → Backups**.

### Launcher Signing Keys

To create a new launcher signing key, run the following command:

```sh
CN="production3.dev.revolutionarygamesstudio" \
START_IN_DAYS=1460 \
P12_FILE="production_3.p12" \
CERT_FILE="production_3.cert" \
./create_launcher_certificate.sh
```

Adjust the START_IN_DAYS and name to create 2 partially overlapping certificates to get started and then add a new certificate whenever the first one expires.

The script requires Bash, OpenSSL, and GNU `date`. `START_IN_DAYS` sets the validity start relative to today,
and `DAYS_VALID` sets the validity duration from that start (default: 1825 days). It sets these dates directly
without changing the system clock. Enter and confirm the PKCS#12 export password when OpenSSL prompts for it.

## Developing

This section has some info on developing the RevolutionaryWebApp.

### Creating DB migrations

After creating a new model and putting registration of it into
`ApplicationDbContext`, a database migration needs to be created that
will actually create the right data in the database about the new
model. Again, the `ef` helper tool can be used to create the migration:

```sh
dotnet run --project Scripts -- ef -c AddedSomeStuff
```

After confirming the migration looks good (the tool also has an option
to delete and recreate the migration), you need to migrate your local
database.

## Maintenance

### Out of sync sequences

HiLo sequences can be synced with actual data with a provided script:
```sh
psql -d revolutionarywebapp < fix_hilo_sequences.sql
```

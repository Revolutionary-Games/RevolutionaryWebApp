#!/bin/bash
# Connection details for psql come from the PGHOST, PGUSER, and PGPASSWORD environment variables

echo "Running database migrations..."

if ! psql -v ON_ERROR_STOP=1 -q -d "${PGDATABASE:-revolutionarywebapp}" -f /migration.sql; then
    echo "Failed to run database migrations"
    exit 1
fi

if ! psql -v ON_ERROR_STOP=1 -q -d "${KEYS_PGDATABASE:-revolutionarywebapp_keys}" -f /keys_migration.sql; then
    echo "Failed to run data protection key database migrations"
    exit 1
fi

echo "Migrations successfully ran"

# Then run the command passed in
echo "Starting web server..."
exec "$@"

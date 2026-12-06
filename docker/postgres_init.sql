-- Ran by the postgres container only when initializing an empty data volume
-- Data protection keys are stored in a separate database, like in production
CREATE DATABASE revolutionarywebapp_keys;

using Npgsql;

public static class CatalogSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource source)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS catalog_schema_versions (
                version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE routes ADD COLUMN IF NOT EXISTS version BIGINT NOT NULL DEFAULT 1;
            ALTER TABLE routes ADD COLUMN IF NOT EXISTS is_active BOOLEAN NOT NULL DEFAULT true;
            ALTER TABLE buses ADD COLUMN IF NOT EXISTS version BIGINT NOT NULL DEFAULT 1;

            CREATE OR REPLACE FUNCTION catalog_bump_route_version() RETURNS trigger AS $$
            BEGIN NEW.version := OLD.version + 1; RETURN NEW; END $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS catalog_route_version_trigger ON routes;
            CREATE TRIGGER catalog_route_version_trigger BEFORE UPDATE OF origin_station_id, destination_station_id, distance_km, duration_min, is_active
            ON routes FOR EACH ROW EXECUTE FUNCTION catalog_bump_route_version();

            CREATE OR REPLACE FUNCTION catalog_bump_bus_version() RETURNS trigger AS $$
            BEGIN NEW.version := OLD.version + 1; RETURN NEW; END $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS catalog_bus_version_trigger ON buses;
            CREATE TRIGGER catalog_bus_version_trigger BEFORE UPDATE OF operator_id, plate_number, bus_type, total_seats
            ON buses FOR EACH ROW EXECUTE FUNCTION catalog_bump_bus_version();

            CREATE OR REPLACE FUNCTION catalog_bump_template_bus() RETURNS trigger AS $$
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    UPDATE buses SET version = version + 1 WHERE id = OLD.bus_id;
                    RETURN OLD;
                END IF;
                IF TG_OP = 'UPDATE' AND OLD.bus_id <> NEW.bus_id THEN
                    UPDATE buses SET version = version + 1 WHERE id = OLD.bus_id;
                END IF;
                UPDATE buses SET version = version + 1 WHERE id = NEW.bus_id;
                RETURN NEW;
            END $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS catalog_template_bus_trigger ON seat_templates;
            CREATE TRIGGER catalog_template_bus_trigger AFTER INSERT OR UPDATE OR DELETE ON seat_templates
            FOR EACH ROW EXECUTE FUNCTION catalog_bump_template_bus();

            CREATE OR REPLACE FUNCTION catalog_bump_operator_buses() RETURNS trigger AS $$
            BEGIN
                UPDATE buses SET version = version + 1 WHERE operator_id = NEW.id;
                RETURN NEW;
            END $$ LANGUAGE plpgsql;
            DROP TRIGGER IF EXISTS catalog_operator_bus_trigger ON operators;
            CREATE TRIGGER catalog_operator_bus_trigger AFTER UPDATE OF status ON operators
            FOR EACH ROW EXECUTE FUNCTION catalog_bump_operator_buses();

            INSERT INTO catalog_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }
}

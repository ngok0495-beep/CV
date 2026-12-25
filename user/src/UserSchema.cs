using Npgsql;

public static class UserSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource source)
    {
        await using var connection = await source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            CREATE TABLE IF NOT EXISTS user_schema_versions (
                version INTEGER PRIMARY KEY, applied_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            ALTER TABLE user_profiles DROP CONSTRAINT IF EXISTS user_profiles_role_check;
            UPDATE user_profiles SET role = 'USER' WHERE role = 'CUSTOMER';
            UPDATE user_profiles SET role = 'EMPLOYEE' WHERE role = 'OPERATOR';
            ALTER TABLE user_profiles ADD CONSTRAINT user_profiles_role_check CHECK (role IN ('ADMIN','USER','DRIVER','EMPLOYEE'));
            ALTER TABLE user_profiles ADD COLUMN IF NOT EXISTS address VARCHAR(300);
            INSERT INTO user_schema_versions(version) VALUES (1) ON CONFLICT DO NOTHING;
            """, connection, transaction);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }
}

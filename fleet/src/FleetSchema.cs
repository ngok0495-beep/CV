using Npgsql;

public static class FleetSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "fleet.schema.sql"));
        await using var command = db.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}

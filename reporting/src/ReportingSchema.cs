using Npgsql;

public static class ReportingSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        var sql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "db", "reporting.schema.sql"));
        await using var command = db.CreateCommand(sql);
        await command.ExecuteNonQueryAsync();
    }
}

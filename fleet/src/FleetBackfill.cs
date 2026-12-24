using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;

public static class FleetBackfill
{
    public static async Task RunAsync(NpgsqlDataSource db, IHttpClientFactory clients)
    {
        await using (var check = db.CreateCommand("SELECT EXISTS(SELECT 1 FROM fleet_migration_state WHERE name='catalog-v1')"))
            if (await check.ExecuteScalarAsync() is true) return;

        var client = clients.CreateClient("catalog-migration");
        var buses = await ReadAllWithRetry(client, "/buses");
        var layouts = await ReadAllWithRetry(client, "/seat_templates");
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        foreach (var item in buses)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO vehicles(id,operator_id,plate_number,bus_type,total_seats,version)
                VALUES (@id,@operator,@plate,@type,@seats,@version) ON CONFLICT (id) DO NOTHING
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", Id(item, "id"));
            insert.Parameters.AddWithValue("operator", Id(item, "operator_id"));
            insert.Parameters.AddWithValue("plate", item.GetProperty("plate_number").GetString()!);
            insert.Parameters.AddWithValue("type", item.GetProperty("bus_type").GetString()!);
            insert.Parameters.AddWithValue("seats", (int)Id(item, "total_seats"));
            insert.Parameters.AddWithValue("version", Id(item, "version"));
            await insert.ExecuteNonQueryAsync();
        }
        foreach (var item in layouts)
        {
            await using var insert = new NpgsqlCommand("""
                INSERT INTO seat_layouts(id,vehicle_id,seat_code,floor,row_no,col_no)
                VALUES (@id,@vehicle,@code,@floor,@row,@col) ON CONFLICT (id) DO NOTHING
                """, connection, transaction);
            insert.Parameters.AddWithValue("id", Id(item, "id"));
            insert.Parameters.AddWithValue("vehicle", Id(item, "bus_id"));
            insert.Parameters.AddWithValue("code", item.GetProperty("seat_code").GetString()!);
            insert.Parameters.AddWithValue("floor", (short)Id(item, "floor"));
            insert.Parameters.AddWithValue("row", (short)Id(item, "row_no"));
            insert.Parameters.AddWithValue("col", (short)Id(item, "col_no"));
            await insert.ExecuteNonQueryAsync();
        }
        await using (var sequences = new NpgsqlCommand("""
            SELECT setval(pg_get_serial_sequence('vehicles','id'), COALESCE((SELECT max(id) FROM vehicles),1),
                EXISTS(SELECT 1 FROM vehicles));
            SELECT setval(pg_get_serial_sequence('seat_layouts','id'), COALESCE((SELECT max(id) FROM seat_layouts),1),
                EXISTS(SELECT 1 FROM seat_layouts));
            """, connection, transaction)) await sequences.ExecuteNonQueryAsync();
        await using (var checkpoint = new NpgsqlCommand("""
            INSERT INTO fleet_migration_state(name,vehicle_count,seat_count) VALUES ('catalog-v1',@vehicles,@seats)
            """, connection, transaction))
        {
            checkpoint.Parameters.AddWithValue("vehicles", buses.Count);
            checkpoint.Parameters.AddWithValue("seats", layouts.Count);
            await checkpoint.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    private static async Task<List<JsonElement>> ReadAll(HttpClient client, string path)
    {
        var result = new List<JsonElement>();
        for (var offset = 0; ; offset += 100)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{path}?limit=100&offset={offset}");
            request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")!);
            using var response = await client.SendAsync(request);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (page.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("Catalog migration response is not an array");
            result.AddRange(page.EnumerateArray().Select(value => value.Clone()));
            if (page.GetArrayLength() < 100) break;
        }
        return result;
    }

    private static async Task<List<JsonElement>> ReadAllWithRetry(HttpClient client, string path)
    {
        for (var attempt = 0; attempt < 30; attempt++)
        {
            try { return await ReadAll(client, path); }
            catch (Exception error) when ((error is HttpRequestException or TaskCanceledException) && attempt < 29)
            { await Task.Delay(1000); }
        }
        throw new InvalidOperationException("Catalog migration source is unavailable");
    }

    private static long Id(JsonElement item, string field) => long.Parse(item.GetProperty(field).ToString(),
        System.Globalization.CultureInfo.InvariantCulture);
}

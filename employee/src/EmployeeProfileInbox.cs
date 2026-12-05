using Bus.Api;
using Npgsql;

public sealed class EmployeeProfileInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source != "auth" || message.Type is not ("account.provisioned" or "account.disabled" or "account.enabled")) return;
        if (message.Payload.GetProperty("role").GetString() != "EMPLOYEE") return;
        var active = message.Payload.GetProperty("is_active").GetBoolean();
        await using (var state = new NpgsqlCommand("""
            INSERT INTO auth_account_states(account_id,active,event_at) VALUES (@id,@active,@at)
            ON CONFLICT (account_id) DO UPDATE SET active=EXCLUDED.active,event_at=EXCLUDED.event_at
            WHERE auth_account_states.event_at < EXCLUDED.event_at
            """, connection, transaction))
        {
            state.Parameters.AddWithValue("id", message.AggregateId);
            state.Parameters.AddWithValue("active", active);
            state.Parameters.AddWithValue("at", message.OccurredAt.UtcDateTime);
            await state.ExecuteNonQueryAsync();
        }
        if (message.Type == "account.provisioned")
        {
            var email = message.Payload.GetProperty("email").GetString();
            if (string.IsNullOrWhiteSpace(email) || email.Length > 320) throw new InvalidOperationException("Invalid Employee account event");
            await using var provision = new NpgsqlCommand("""
                INSERT INTO employees(id,email,auth_active,auth_event_at)
                SELECT @id,@email,s.active,s.event_at FROM auth_account_states s WHERE s.account_id=@id
                ON CONFLICT (id) DO UPDATE SET auth_active=EXCLUDED.auth_active,
                    auth_event_at=EXCLUDED.auth_event_at,updated_at=now()
                WHERE employees.auth_event_at < EXCLUDED.auth_event_at
                """, connection, transaction);
            provision.Parameters.AddWithValue("id", message.AggregateId);
            provision.Parameters.AddWithValue("email", email.Trim().ToLowerInvariant());
            await provision.ExecuteNonQueryAsync();
        }
        else
        {
            await using var update = new NpgsqlCommand("""
                UPDATE employees e SET auth_active=s.active,auth_event_at=s.event_at,updated_at=now()
                FROM auth_account_states s WHERE e.id=@id AND s.account_id=e.id AND e.auth_event_at<s.event_at
                """, connection, transaction);
            update.Parameters.AddWithValue("id", message.AggregateId);
            await update.ExecuteNonQueryAsync();
        }
    }
}

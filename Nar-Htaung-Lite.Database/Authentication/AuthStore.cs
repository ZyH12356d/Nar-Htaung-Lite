using MySqlConnector;

namespace NarHtaungLite.Database.Authentication;

public sealed record Account(string Id, string Email, string DisplayName, string PasswordHash);

public sealed class AuthStore(MySqlDataSource dataSource)
{
    public async Task<bool> InsertAsync(Account account, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO users (id, email, display_name, password_hash)
            VALUES (@id, @email, @name, @hash)
            """;
        command.Parameters.AddWithValue("@id", account.Id);
        command.Parameters.AddWithValue("@email", account.Email);
        command.Parameters.AddWithValue("@name", account.DisplayName);
        command.Parameters.AddWithValue("@hash", account.PasswordHash);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken);
            return true;
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            return false;
        }
    }

    public async Task<Account?> FindAsync(string email, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, email, display_name, password_hash FROM users WHERE email = @email";
        command.Parameters.AddWithValue("@email", email);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new Account(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3))
            : null;
    }
}

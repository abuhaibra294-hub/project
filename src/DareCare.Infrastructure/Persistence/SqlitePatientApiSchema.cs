using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DareCare.Infrastructure.Persistence;

public static class SqlitePatientApiSchema
{
    public static async Task InitializeAsync(DareCareDbContext db, CancellationToken ct = default)
    {
        if (await db.Database.EnsureCreatedAsync(ct)) return;

        // EnsureCreated handles empty development databases. Existing SQLite demos need
        // only the additive changes made since their previous model, in one transaction.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.Transaction = tx.GetDbTransaction();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'PatientFamilyMembers'";
        if (await command.ExecuteScalarAsync(ct) is null)
        {
            using var stream = typeof(SqlitePatientApiSchema).Assembly.GetManifestResourceStream(
                "DareCare.Infrastructure.Persistence.Migrations.CompletePatientApi.Sqlite.sql")
                ?? throw new InvalidOperationException("Missing SQLite Patient API migration.");
            using var reader = new StreamReader(stream);
            command.CommandText = await reader.ReadToEndAsync(ct);
            await command.ExecuteNonQueryAsync(ct);
        }
        command.CommandText = "SELECT 1 FROM pragma_table_info('PharmacyOrders') WHERE name = 'DeliveryAddress'";
        if (await command.ExecuteScalarAsync(ct) is null)
        {
            command.CommandText = "ALTER TABLE \"PharmacyOrders\" ADD COLUMN \"DeliveryAddress\" TEXT NULL";
            await command.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }
}

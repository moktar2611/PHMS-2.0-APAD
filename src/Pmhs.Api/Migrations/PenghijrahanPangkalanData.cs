using DbUp;

namespace Pmhs.Api.Migrations;

/// <summary>Applies the embedded V*.sql scripts in name order, once each (journal: public.schemaversions).</summary>
public static class PenghijrahanPangkalanData
{
    public static void Jalankan(string connectionString, ILogger logger)
    {
        var upgrader = DeployChanges.To
            .PostgresqlDatabase(connectionString)
            .WithScriptsEmbeddedInAssembly(typeof(PenghijrahanPangkalanData).Assembly,
                name => name.Contains(".Migrations.", StringComparison.Ordinal))
            .WithTransactionPerScript()
            .LogToNowhere()
            .Build();

        var result = upgrader.PerformUpgrade();
        if (!result.Successful)
        {
            throw new InvalidOperationException($"Database migration failed on {result.ErrorScript?.Name}", result.Error);
        }

        foreach (var script in result.Scripts)
        {
            logger.LogInformation("Applied migration {Script}", script.Name);
        }
    }
}

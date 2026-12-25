
using MySqlConnector;

namespace LegendSystems.API.Database
{
    public interface IDatabaseMigration
    {
        string Version { get; }

        string Description { get; }

        Task UpAsync(MySqlConnection connection);
    }
}

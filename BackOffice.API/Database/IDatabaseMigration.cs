
using MySqlConnector;

namespace BackOffice.API.Database
{
    public interface IDatabaseMigration
    {
        string Version { get; }

        string Description { get; }

        Task UpAsync(MySqlConnection connection);
    }
}

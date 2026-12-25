namespace LegendSystems.API.Database
{
    public interface IDatabaseMigrationChecksum
    {
        string ChecksumContent { get; }
    }
}

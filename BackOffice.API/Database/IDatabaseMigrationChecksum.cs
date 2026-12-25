namespace BackOffice.API.Database
{
    public interface IDatabaseMigrationChecksum
    {
        string ChecksumContent { get; }
    }
}

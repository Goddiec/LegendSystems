namespace LegendSystems.API.DTOs
{
    public class BackupParametersDto
    {
        public int AutoBackup { get; set; }
        public long EveryHour { get; set; }
        public string DaysValues { get; set; }
        public string DaysOld { get; set; }
        public string OnSuccessEmail { get; set; }
        public string OnFailEmail { get; set; }
        public int Email { get; set; }
        public int Hourly { get; set; }
    }
}

namespace LegendSystems.API.DTOs
{
    public class SaveAiSettingsDto
    {
        public string AccountSid { get; set; }

        public string AuthToken { get; set; }

        public string AppUrl { get; set; }

        public string MarketingMsg { get; set; }

        public string AiApiKey { get; set; }

        public string GrokApiKey { get; set; }

        public bool UseOpenAi { get; set; }

        public bool UseGrokAi { get; set; }
    }
}

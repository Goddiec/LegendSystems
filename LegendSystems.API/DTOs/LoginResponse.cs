namespace LegendSystemsAPI.DTOs
{
    public class LoginResponse
    {
        public bool Success { get; set; }

        public string Message { get; set; } = string.Empty;

        public string? Token { get; set; }

        public UserLoginInfo? User { get; set; }

        public Dictionary<string, int> Permissions { get; set; } = new();
    }

    public class UserLoginInfo
    {
        public int Id { get; set; }

        public string Code { get; set; } = string.Empty;

        public string Username { get; set; } = string.Empty;

        public string Description { get; set; } = string.Empty;

        public string Email { get; set; } = string.Empty;

        public int GroupId { get; set; }

        public string GroupName { get; set; } = string.Empty;

        public bool Admin { get; set; }

        public bool Explorer { get; set; }
    }
}
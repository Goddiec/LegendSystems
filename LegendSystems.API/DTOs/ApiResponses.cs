namespace LegendSystems.API.DTOs
{
    public class ApiResponses<T>
    {
        public bool success { get; set; }

        public string message { get; set; }

        public T data { get; set; }

        public static ApiResponses<T> Success(T data, string message = "")
        {
            return new ApiResponses<T>
            {
                success = true,
                message = message,
                data = data
            };
        }

        public static ApiResponses<T> Fail(string message)
        {
            return new ApiResponses<T>
            {
                success = false,
                message = message,
                data = default
            };
        }
    }

}

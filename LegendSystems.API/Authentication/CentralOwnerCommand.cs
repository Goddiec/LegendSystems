using MySqlConnector;

namespace LegendSystems.API.Authentication;

internal static class CentralOwnerCommand
{
    public const string Argument = "--provision-central-owner";

    public static async Task<int> RunAsync(IConfiguration configuration)
    {
        if (Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Owner bootstrap requires an interactive terminal.");
            return 1;
        }

        string Read(string label)
        {
            Console.Write(label);
            return Console.ReadLine()?.Trim() ?? "";
        }

        try
        {
            var store = CentralAuthStore.FromConfiguration(configuration);
            await using (var validation = store.CreateConnection(bootstrap: true))
            {
                // Validate the explicit local connection configuration without opening it.
            }

            Console.WriteLine("Provision the first platform owner on the explicitly configured local backoffice_auth database.");
            if (Read("Type VERIFIED to attest that you independently verified the owner's email: ") != "VERIFIED")
                return 1;

            var firstName = Read("First name: ");
            var lastName = Read("Last name: ");
            var email = Read("Verified email: ");
            var hash = CreatePasswordHash(ReadPassword("Password: "), ReadPassword("Confirm password: "));
            await store.BootstrapOwnerAsync(firstName, lastName, email, hash);
            Console.WriteLine("Platform owner provisioned. Complete mandatory MFA enrollment before using platform administration.");
            return 0;
        }
        catch (CentralAuthSetupException error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
        catch (MySqlException error)
        {
            Console.Error.WriteLine(DatabaseFailure(error.Number));
            return 1;
        }
        catch (InvalidOperationException)
        {
            Console.Error.WriteLine("Owner provisioning could not use this terminal or complete its transaction.");
            return 1;
        }
    }

    internal static string CreatePasswordHash(string password, string confirmation)
    {
        if (!CentralPasswordHasher.IsSupported(password))
            throw new CentralAuthSetupException($"Enter a nonempty password of at most {CentralPasswordHasher.MaximumLength} characters.");
        if (!string.Equals(password, confirmation, StringComparison.Ordinal))
            throw new CentralAuthSetupException("Passwords do not match.");
        return new CentralPasswordHasher().Hash(password);
    }

    private static string DatabaseFailure(int number) => number switch
    {
        1044 or 1045 or 1142 or 1143 => "MySQL denied the bootstrap account. Check its credential and limited backoffice_auth grants.",
        1049 => "The backoffice_auth schema is missing.",
        1054 or 1146 => "The approved central migrations are missing or incomplete.",
        1062 => "That email is already registered. The owner was not created.",
        1449 => "A central database trigger has a missing definer. Ask the local database administrator to review it.",
        0 or 1042 or 2002 or 2003 => "The local MySQL server could not be reached.",
        _ => $"Owner provisioning returned MySQL error {number}. Verify the bootstrap marker before retrying."
    };

    private static string ReadPassword(string prompt)
    {
        Console.Write(prompt);
        var chars = new char[CentralPasswordHasher.MaximumLength];
        var length = 0;
        try
        {
            while (true)
            {
                var key = Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.Enter)
                    return new string(chars, 0, length);
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (length > 0) chars[--length] = '\0';
                }
                else if (key.KeyChar != '\0')
                {
                    if (length == chars.Length)
                        throw new CentralAuthSetupException($"Password exceeds {CentralPasswordHasher.MaximumLength} characters.");
                    chars[length++] = key.KeyChar;
                }
            }
        }
        finally
        {
            Array.Clear(chars);
            Console.WriteLine();
        }
    }
}

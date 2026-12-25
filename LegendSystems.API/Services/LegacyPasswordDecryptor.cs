using System.Security.Cryptography;
using System.Text;

namespace LegendSystems.API.Services
{
    public class LegacyPasswordDecryptor
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<LegacyPasswordDecryptor> _logger;

        public LegacyPasswordDecryptor(
            IConfiguration configuration,
            ILogger<LegacyPasswordDecryptor> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public string Decrypt(string cipherText)
        {
            if (string.IsNullOrWhiteSpace(cipherText))
                return string.Empty;

            string key = _configuration["Security:CryptoKey"]
                ?? throw new InvalidOperationException(
                    "Security:CryptoKey is missing.");

            byte[] keyBytes = Encoding.UTF8.GetBytes(key);
            byte[] iv = new byte[16];
            byte[] buffer = Convert.FromBase64String(cipherText);

            using (Aes aes = Aes.Create())
            {
                aes.Key = keyBytes;
                aes.IV = iv;

                using (var decryptor =
                    aes.CreateDecryptor(aes.Key, aes.IV))
                using (var memoryStream = new MemoryStream(buffer))
                using (var cryptoStream = new CryptoStream(
                    memoryStream, decryptor, CryptoStreamMode.Read))
                using (var reader = new StreamReader(cryptoStream))
                {
                    return reader.ReadToEnd();
                }
            }
        }

        public bool Verify(
            string encryptedPassword,
            string suppliedPassword)
        {
            if (string.IsNullOrWhiteSpace(encryptedPassword) ||
                string.IsNullOrWhiteSpace(suppliedPassword))
                return false;

            try
            {
                string decryptedPassword = Decrypt(
                    encryptedPassword.Trim());

                string inputPassword = suppliedPassword.Trim();

                string reversedInput = new string(
                    inputPassword.Reverse().ToArray());

                return decryptedPassword == inputPassword ||
                       decryptedPassword == reversedInput;
            }
            catch (Exception ex) when (
                ex is CryptographicException ||
                ex is FormatException ||
                ex is ArgumentException)
            {
                _logger.LogWarning(
                    "Legacy password decryption failed. Error: {Error}",
                    ex.Message);

                return false;
            }
        }
    }
}
# BackOffice ERP secret configuration

## API local development

`BackOffice.API` loads .NET User Secrets in the Development environment. The existing local secret values were preserved in its User Secrets store before the committed `appsettings.json` was sanitized. User Secrets is for local development only; it is not encrypted and should not be copied into source control.

To set or update values locally, run these commands from the solution root and enter the values only in your local terminal:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<local MySQL connection string>" --project .\BackOffice.API\BackOffice.API.csproj
dotnet user-secrets set "Security:CryptoKey" "<existing encryption key>" --project .\BackOffice.API\BackOffice.API.csproj
dotnet user-secrets set "Jwt:Key" "<existing JWT signing key>" --project .\BackOffice.API\BackOffice.API.csproj
dotnet user-secrets set "Smartcall:Username" "<Smartcall username>" --project .\BackOffice.API\BackOffice.API.csproj
dotnet user-secrets set "Smartcall:Password" "<Smartcall password>" --project .\BackOffice.API\BackOffice.API.csproj
dotnet user-secrets set "Smartcall:SmartloadId" "<Smartcall account identifier>" --project .\BackOffice.API\BackOffice.API.csproj
```

Do not paste actual values into scripts, documentation, tickets, or terminal transcripts that are retained.

## Production environment variables

Provide the following variables through the production secret manager or deployment environment. .NET maps double underscores to configuration section separators.

| Setting | Environment variable |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | `ConnectionStrings__DefaultConnection` |
| `Security:CryptoKey` | `Security__CryptoKey` |
| `Jwt:Key` | `Jwt__Key` |
| `Smartcall:Username` | `Smartcall__Username` |
| `Smartcall:Password` | `Smartcall__Password` |
| `Smartcall:SmartloadId` | `Smartcall__SmartloadId` |

Non-secret settings such as JWT issuer, audience, expiry, Smartcall base URL, logging, CORS, and allowed hosts remain in appsettings and are also represented in `BackOffice.API/appsettings.example.json`.

## Web and POS

`BackOffice.Web` and `BackOffice.POS` are clients of the API. They must not contain database credentials, encryption keys, or JWT signing keys. The Web appsettings template contains only non-secret host/logging settings. POS currently has no server secrets in appsettings; configure only the API endpoint and client-specific non-secret settings there.

## Reports.Design local configuration

`BackOffice.Reports.Design/app.config` is a local, ignored configuration file and is intentionally preserved on this machine. For a fresh checkout, copy `app.config.example` to `app.config` and enter local connection settings there. Do not commit `app.config`; do not place production credentials in report layout files.

## Compatibility

The API encryption key has not been changed. Both password-encryption controllers read `Security:CryptoKey`, and their AES implementation remains unchanged. JWT key, issuer, audience, expiry and validation settings are preserved. No database records or production configuration were changed.

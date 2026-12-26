# Legend Systems secret configuration

## API local development

`LegendSystems.API` loads .NET User Secrets in the Development environment. The existing local secret values were preserved in its User Secrets store before the committed `appsettings.json` was sanitized. User Secrets is for local development only; it is not encrypted and should not be copied into source control.

To set or update values locally, run these commands from the solution root and enter the values only in your local terminal:

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "<local MySQL connection string>" --project .\LegendSystems.API\LegendSystems.API.csproj
dotnet user-secrets set "Security:CryptoKey" "<existing encryption key>" --project .\LegendSystems.API\LegendSystems.API.csproj
dotnet user-secrets set "Jwt:Key" "<existing JWT signing key>" --project .\LegendSystems.API\LegendSystems.API.csproj
dotnet user-secrets set "Smartcall:Username" "<Smartcall username>" --project .\LegendSystems.API\LegendSystems.API.csproj
dotnet user-secrets set "Smartcall:Password" "<Smartcall password>" --project .\LegendSystems.API\LegendSystems.API.csproj
dotnet user-secrets set "Smartcall:SmartloadId" "<Smartcall account identifier>" --project .\LegendSystems.API\LegendSystems.API.csproj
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

Non-secret settings such as JWT issuer, audience, expiry, Smartcall base URL, logging, CORS, and allowed hosts remain in appsettings and are also represented in `LegendSystems.API/appsettings.example.json`.

## Web and POS

`LegendSystems.Web` and `LegendSystems.POS` are clients of the API. They must not contain database credentials, encryption keys, or JWT signing keys. The Web appsettings template contains only non-secret host/logging settings. POS currently has no server secrets in appsettings; configure only the API endpoint and client-specific non-secret settings there.

## Reports.Design local configuration

`LegendSystems.Reports.Design/app.config` is tracked with placeholder local connection settings so the designer project can build. Replace those placeholders only in `app.config.local` or another untracked local file. Do not commit production credentials or place them in report layout files.

## Compatibility

Legend Systems uses its own User Secrets ID, JWT signing key, issuer `LegendSystemsAPI`, and audience `LegendSystemsERP`. Do not reuse IQora keys, issuer, audience, cookies, or database credentials. Password-encryption controllers still read `Security:CryptoKey`, and the AES implementation remains unchanged.

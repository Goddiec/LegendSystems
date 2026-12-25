# Legend Systems

Legend Systems is an independent copy of the approved IQora application from BackOffice-ERP `main` commit `9e2e5df008eeb52f6468a2c769cc65b32c30a156`.

Internal project names and namespaces remain `BackOffice.*` so existing behaviour stays compatible. User-facing branding is Legend Systems.

The original static prototype is preserved on branch `backup/legend-prototype`.

## Local ports

These ports are different from IQora so both applications can run at the same time.

| Application | HTTPS | HTTP |
| --- | --- | --- |
| Legend Systems API | https://localhost:7361 | http://localhost:5311 |
| Legend Systems Web | https://localhost:7155 | http://localhost:5309 |
| Legend Systems POS | https://localhost:7115 | http://localhost:5408 |
| Print Agent | | http://127.0.0.1:18865 |

## Visual Studio

1. Open `BackOffice.API.sln` for the full solution, `LegendSystems.API-Web.slnf` for API and Web, or `LegendSystems.API-POS.slnf` for API and POS.
2. Configure a separate local MySQL database and unique JWT, crypto, and SMTP secrets with .NET User Secrets. Do not reuse IQora production credentials.
3. In Visual Studio, right-click the solution, choose **Configure Startup Projects**, select **Multiple startup projects**, and start **BackOffice.API** together with either **BackOffice.Web** or **BackOffice.POS**.
4. Open https://localhost:7155/central-login.html for the ERP, or https://localhost:7115/login.html for POS.

Keep `Migrations__AutoApply=false` unless you are applying migrations to an isolated Legend Systems development database.

## Secrets

Do not commit `appsettings.json`, passwords, API keys, SMTP credentials, database credentials, or JWT signing keys.

Use a separate MySQL instance or separate schemas from IQora. The central authentication schema name remains `backoffice_auth` so the copied migrations keep their original identifiers and checksums. Point `ConnectionStrings:DefaultConnection` at the Legend Systems database only.

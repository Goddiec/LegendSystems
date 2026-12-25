# Legend Systems

Legend Systems is an independent application copied from approved IQora `main` commit `9e2e5df008eeb52f6468a2c769cc65b32c30a156` and then separated into its own solution, configuration, and runtime identity.

The original static prototype is preserved on branch `backup/legend-prototype`.

## Local ports

These ports are different from IQora so both applications can run at the same time.

| Application | HTTPS | HTTP |
| --- | --- | --- |
| LegendSystems.API | https://localhost:7361 | http://localhost:5311 |
| LegendSystems.Web | https://localhost:7155 | http://localhost:5309 |
| LegendSystems.POS | https://localhost:7115 | http://localhost:5408 |
| LegendSystems.PrintAgent | | http://127.0.0.1:18865 |

## Visual Studio

1. Open `LegendSystems.sln`.
2. If Visual Studio 2022 17.11 or later is installed, enable **Tools > Options > Preview Features > Enable Multi-Project Launch Profiles**.
3. Select **Legend Systems API + Web** or **Legend Systems API + POS**.
4. Press F5. The API uses port 7361, Web uses 7155, and POS uses 7115.
5. Open https://localhost:7155/central-login.html for the ERP, or https://localhost:7115/login.html for POS.

Solution filters `LegendSystems.API-Web.slnf` and `LegendSystems.API-POS.slnf` open the matching projects only.

## Secrets and database

Do not commit `appsettings.json`, passwords, API keys, SMTP credentials, database credentials, or JWT signing keys.

Use a separate MySQL instance or separate schemas from IQora. The central authentication schema name remains `backoffice_auth` so the copied migrations keep their original identifiers and checksums. Point `ConnectionStrings:DefaultConnection` at the Legend Systems database only.

From the repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\tools\Setup-LegendSystemsDevelopment.ps1 -GenerateSecrets
```

The script stores independent values in the Legend Systems User Secrets store. It does not write secrets into Git.

Keep `Migrations__AutoApply=false` unless you are applying migrations to an isolated Legend Systems development database.

## CORS

Central login uses the `CentralWeb` policy. In Development, loopback origins for the Legend Systems Web and POS ports are accepted. Production accepts only the configured HTTPS origins. A successful preflight from https://localhost:7155 must include `Access-Control-Allow-Origin`, `Access-Control-Allow-Methods`, `Access-Control-Allow-Headers`, and `Access-Control-Allow-Credentials`.

## Porting later IQora changes

See `docs/iqora-legend-systems-porting.md`.

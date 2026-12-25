#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ArchivePath,
    [switch]$Audit
)

$ErrorActionPreference = 'Stop'
$spec = Get-Content (Join-Path $PSScriptRoot 'legacy-report-import.json') -Raw | ConvertFrom-Json -AsHashtable
$repo = Resolve-Path (Join-Path $PSScriptRoot '../..')
$layouts = Join-Path $repo 'LegendSystems.API/ReportsFiles/Layouts'
$archive = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $ArchivePath))

function Read-ArchiveEntry([string]$path) {
    $entry = $archive.GetEntry($path)
    if (!$entry) { $entry = $archive.Entries | Where-Object FullName -ieq $path | Select-Object -First 1 }
    if (!$entry) { throw "Missing archive entry: $path" }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $reader.ReadToEnd() } finally { $reader.Dispose() }
}

function Convert-Designer([string]$source, [string]$resourcePath) {
    # Remove only the single generated SQL adapter and its metadata. The report's
    # data provider will bind company-scoped data when the workflow is wired.
    $sqlBlocks = [regex]::Matches($source, '(?ms)^\s*// sqlDataSource\d+\r?\n\s*//\s*\r?\n\s*this\.sqlDataSource\d+\.ConnectionName.*?(?=^[ \t]*// \w)')
    if ($sqlBlocks.Count -gt 1 -or ($sqlBlocks.Count -eq 0 -and $source -match 'DevExpress\.DataAccess\.Sql')) {
        throw 'Unrecognized designer SQL source block.'
    }
    $childSources = [regex]::Matches($source, '(?m)^[ \t]*this\.(\w+)\.DataSource = this\.sqlDataSource\d+;[ \t]*\r?\n')
    $result = $source
    if ($sqlBlocks.Count -eq 1) {
        $result = $source.Remove($sqlBlocks[0].Index, $sqlBlocks[0].Length).Insert($sqlBlocks[0].Index, [Environment]::NewLine)
    }
    $result = $result -replace '(?m)^[ \t]*DevExpress\.DataAccess\.Sql\.\w+ .*?;[ \t]*\r?\n', ''
    $result = $result -replace '(?m)^[ \t]*System\.ComponentModel\.ComponentResourceManager resources =[\s\r\n]*new[\s\r\n]+System\.ComponentModel\.ComponentResourceManager\(typeof\(\w+\)\);[ \t]*\r?\n', ''
    $result = $result -replace '(?ms)^[ \t]*this\.ComponentStorage\.AddRange\(new System\.ComponentModel\.IComponent\[\]\s*\{\s*this\.sqlDataSource\d+\s*\}\);[ \t]*\r?\n', ''
    $result = $result -replace '(?m)^[ \t]*(?:this\.DataSource = this\.sqlDataSource\d+|this\.sqlDataSource\d+ = new DevExpress\.DataAccess\.Sql\.SqlDataSource\(this\.components\)|private DevExpress\.DataAccess\.Sql\.SqlDataSource sqlDataSource\d+);[ \t]*\r?\n', ''
    if ($sqlBlocks.Count -eq 1 -and $childSources.Count -eq 0) {
        $result = $result -replace '(?m)^[ \t]*this\.DataMember = "[^"]+";[ \t]*\r?\n', ''
    } else {
        # The workflow must supply the original named tables in a DataSet.
        # Retain child DataMember and qualified chart fields from the designer.
        foreach ($binding in $childSources) {
            $control = $binding.Groups[1].Value
            $result = $result.Replace($binding.Value,
                "`t`t`tthis.DataSourceDemanded += (_, _) => this.$control.DataSource = this.DataSource;`n")
        }
    }
    $result = $result -replace '(?s)new\s+DevExpress\.XtraPrinting\.Drawing\.ImageSource\(global::ERP_Lite\.Properties\.Resources\.LegendSystems,\s*true\)', 'global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadDefaultLogo()'
    $result = $result -replace '(?s)new\s+DevExpress\.XtraPrinting\.Drawing\.ImageSource\(global::ERP_Lite\.Properties\.Resources\.taxinvoice,\s*true\)', 'global::LegendSystems.API.ReportsFiles.Layouts.LegacyReportImages.LoadTaxInvoiceHeading()'
    $expressionResources = [regex]::Matches($result, 'resources\.GetString\("([A-Za-z0-9_]+\.(?:ExpressionBindings|GlyphOptions\.CustomGlyphs\.(?:Checked|Unchecked))|\$this\.LocalizationItems\d*)"\)')
    if ($expressionResources.Count) {
        [xml]$resources = Read-ArchiveEntry $resourcePath
        foreach ($reference in $expressionResources) {
            $entry = $resources.root.data | Where-Object name -ceq $reference.Groups[1].Value
            if (!$entry -or $entry.type -or $entry.mimetype) { throw 'Missing or unsupported expression resource.' }
            $literal = ConvertTo-Json -InputObject ([string]$entry.value) -Compress
            $result = $result.Replace($reference.Value, $literal)
        }
    }
    $dependency = [regex]::Match($result.Replace('namespace ERP_Lite.Reports', ''),
        'sqlDataSource\d+|DevExpress\.DataAccess|resources\.|ERP_Lite\.|System\.Windows\.Forms|XRSubreport|ScriptsSource')
    if ($dependency.Success) {
        throw "Residual dependency needs explicit adaptation: $($dependency.Value)"
    }
    return $result
}

try {
    if ($Audit) {
        foreach ($entry in $archive.Entries | Where-Object FullName -match '(?i)\.Designer\.cs$') {
            if ($entry.FullName -match '/(bin|obj|packages|\.git|\.vs)/') { continue }
            $designer = Read-ArchiveEntry $entry.FullName
            if ($designer -notmatch 'DevExpress\.XtraReports\.UI\.(DetailBand|ReportHeaderBand|XRSubreport)') { continue }
            [pscustomobject]@{
                Source = $entry.FullName
                SqlDataSource = $designer -match '\bSqlDataSource\b'
                Grouped = $designer -match '\bGroupHeaderBand\b'
                Subreports = $designer -match '\bXRSubreport\b'
                CalculatedFields = $designer -match '\bCalculatedField\b'
                EventsOrScripts = $designer -match '\+=|ScriptsSource'
                Barcode = $designer -match '\bXRBarCode\b'
                Resources = $designer -match 'resources\.Get|Properties\.Resources'
                DesignerTables = @([regex]::Matches($designer, '\btable\d+\.Name\s*=\s*"([A-Za-z0-9_]+)"') |
                    ForEach-Object {$_.Groups[1].Value} | Sort-Object -Unique)
                DesignerColumns = @([regex]::Matches($designer, '\.ColumnName\s*=\s*"([A-Za-z0-9_]+)"') |
                    ForEach-Object {$_.Groups[1].Value} | Sort-Object -Unique)
            }
        }
        return
    }
    $blocked = 0
    foreach ($batch in $spec.batches.GetEnumerator()) {
        if ($batch.Key -notmatch '\A[A-Za-z]+\z') { throw 'Invalid batch directory.' }
        foreach ($name in $batch.Value) {
            if ($name -notmatch '\A[A-Za-z_][A-Za-z0-9_]*\z') { throw 'Invalid report name.' }
            try {
                $class = Read-ArchiveEntry "$($spec.sourceDirectory)/$name.cs"
                $designer = Read-ArchiveEntry "$($spec.sourceDirectory)/$name.Designer.cs"
                if ($name -ceq 'rptBankRecon') {
                    $class = $class -replace '(?m)^using DevExpress\.XtraEditors\.Filtering\.Templates;\r?\n', ''
                }
                if ($class.Replace('namespace ERP_Lite.Reports', '') -match 'ERP_Lite\.|System\.Windows\.Forms') {
                    throw 'Code-behind still depends on Windows Forms or legacy application types.'
                }
                $designer = Convert-Designer $designer "$($spec.sourceDirectory)/$name.resx"
                $folder = Join-Path $layouts "Legacy/$($batch.Key)"
                $namespace = "$($spec.destinationNamespace).$($batch.Key)"
                $outputs = @{
                    "$name.cs" = $class
                    "$name.Designer.cs" = $designer
                }
                foreach ($file in @($outputs.Keys)) {
                    $content = $outputs[$file].Replace('namespace ERP_Lite.Reports', "namespace $namespace")
                    if (!$content.Contains("namespace $namespace")) { throw 'Unmapped legacy namespace.' }
                    $outputs[$file] = [regex]::Replace($content, '(?m)[ \t]+(?=\r?$)', '')
                }
                foreach ($file in $outputs.Keys) {
                    $destination = Join-Path $folder $file
                    if ((Test-Path -LiteralPath $destination) -and
                        (([IO.File]::ReadAllText($destination) -replace '\r\n', "`n") -cne ($outputs[$file] -replace '\r\n', "`n"))) {
                        throw "Existing layout differs from the generated import: $file"
                    }
                }
                New-Item -ItemType Directory -Path $folder -Force | Out-Null
                foreach ($file in $outputs.Keys) {
                    $destination = Join-Path $folder $file
                    if (!(Test-Path -LiteralPath $destination)) {
                        [IO.File]::WriteAllText($destination, $outputs[$file])
                    }
                }
                "Imported $($batch.Key)/$name"
            } catch {
                $blocked++
                Write-Warning "$name — $($_.Exception.Message)"
            }
        }
    }
    if ($blocked) { throw "$blocked report imports need review. Independent imports were processed." }
} finally { $archive.Dispose() }

using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

[ApiController]
[Authorize]
[Route("api/reports/supplier-listing")]
public sealed class SupplierListingReportsController : ControllerBase
{
    [HttpGet("lookup")]
    [CompanyOperation("GET", "ERPReports", "storeFrom", "storeTo", "search", "page")]
    public async Task<IActionResult> Lookup([FromQuery] string storeFrom, [FromQuery] string storeTo,
        [FromQuery] string? search, [FromQuery] int page = 1)
    {
        try
        {
            var scope = LegacySupplierListing.RequireScope(HttpContext);
            var f = LegacySupplierListing.Validate(new(storeFrom, storeTo, "", ""), scope);
            if ((search?.Length ?? 0) > 100 || page is < 1 or > 100000)
                return BadRequest(new { message = "Invalid lookup filters." });
            await using var db = await LegacySupplierListing.Connect(HttpContext);
            using var cmd = LegacySupplierListing.FilteredCommand(db, scope, f,
                "SELECT DISTINCT c.Code,c.Description,c.Store",
                " AND (@Search='' OR c.Code LIKE @Pattern OR c.Description LIKE @Pattern) ORDER BY c.Code,c.Store,c.Description LIMIT 51 OFFSET @Offset");
            cmd.Parameters.AddWithValue("@Search", search?.Trim() ?? "");
            cmd.Parameters.AddWithValue("@Pattern", "%" + (search?.Trim() ?? "") + "%");
            cmd.Parameters.AddWithValue("@Offset", (page - 1L) * 50);
            using var reader = await cmd.ExecuteReaderAsync(HttpContext.RequestAborted);
            var rows = new List<object>();
            var hasMore = false;
            while (await reader.ReadAsync(HttpContext.RequestAborted))
            {
                if (rows.Count == 50) { hasMore = true; break; }
                rows.Add(new { code = Convert.ToString(reader["Code"]), description = Convert.ToString(reader["Description"]), store = Convert.ToString(reader["Store"]) });
            }
            Response.Headers["Cache-Control"] = "no-store";
            return Ok(new { data = rows, hasMore });
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    [HttpGet("excel")]
    [CompanyOperation("GET", "ERPReports", "storeFrom", "storeTo", "supplierFrom", "supplierTo")]
    public async Task<IActionResult> Excel([FromQuery] string storeFrom, [FromQuery] string storeTo,
        [FromQuery] string? supplierFrom, [FromQuery] string? supplierTo)
    {
        try
        {
            var scope = LegacySupplierListing.RequireScope(HttpContext);
            var f = LegacySupplierListing.Validate(new(storeFrom, storeTo, supplierFrom, supplierTo), scope);
            await using var db = await LegacySupplierListing.Connect(HttpContext);
            var data = await LegacySupplierListing.ReadDataAsync(db, scope, f, HttpContext.RequestAborted);
            if (data.Rows.Count == 0) return NotFound(new { message = "No suppliers found for the selected filters." });
            if (data.Rows.Count > 1_048_571) return BadRequest(new { message = "Too many suppliers for a single Excel sheet. Narrow the range." });
            var bytes = MakeWorkbook(data, scope.Company.Name, scope.Username);
            Response.Headers["Cache-Control"] = "no-store";
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Supplier Listings {DateTime.Today:yyyy-MM-dd}.xlsx");
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    // Produce a real, editable XLSX without desktop Excel/COM or additional packages.
    // Codes, phone numbers and user-supplied text are inline strings, never formulas.
    internal static byte[] MakeWorkbook(DataTable data, string company, string user)
    {
        const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var fields = new (string Field, string Header)[]
        {
            ("Code","Code"),("Description","Name"),("Contact","Contact"),("Email","Email"),
            ("Telephone","Telephone"),("Cellphone","Cellphone"),("TaxNumber","Tax Number"),
            ("Address1","Address 1"),("Address2","Address 2"),("Address3","Address 3"),
            ("Address4","Address 4"),("Address5","Address 5"),("Postal1","Postal 1"),
            ("Postal2","Postal 2"),("Postal3","Postal 3"),("Postal4","Postal 4"),("Postal5","Postal 5"),
            ("CreditLimit","Credit Limit"),("payment_terms","Payment Terms"),("open_item","Open Item"),
            ("Blocked","Blocked"),("Store","Store"),("store_name","Store Name")
        };
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Part(string name, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
            Part("[Content_Types].xml", @"<?xml version=""1.0"" encoding=""UTF-8""?>
<Types xmlns=""http://schemas.openxmlformats.org/package/2006/content-types""><Default Extension=""rels"" ContentType=""application/vnd.openxmlformats-package.relationships+xml""/><Default Extension=""xml"" ContentType=""application/xml""/><Override PartName=""/xl/workbook.xml"" ContentType=""application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml""/><Override PartName=""/xl/worksheets/sheet1.xml"" ContentType=""application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml""/><Override PartName=""/xl/styles.xml"" ContentType=""application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml""/></Types>");
            Part("_rels/.rels", @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships""><Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"" Target=""xl/workbook.xml""/></Relationships>");
            Part("xl/workbook.xml", @"<workbook xmlns=""http://schemas.openxmlformats.org/spreadsheetml/2006/main"" xmlns:r=""http://schemas.openxmlformats.org/officeDocument/2006/relationships""><sheets><sheet name=""Supplier Listings"" sheetId=""1"" r:id=""rId1""/></sheets></workbook>");
            Part("xl/_rels/workbook.xml.rels", @"<Relationships xmlns=""http://schemas.openxmlformats.org/package/2006/relationships""><Relationship Id=""rId1"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"" Target=""worksheets/sheet1.xml""/><Relationship Id=""rId2"" Type=""http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"" Target=""styles.xml""/></Relationships>");
            Part("xl/styles.xml", @"<styleSheet xmlns=""http://schemas.openxmlformats.org/spreadsheetml/2006/main""><fonts count=""2""><font><sz val=""11""/><name val=""Calibri""/></font><font><b/><sz val=""11""/><name val=""Calibri""/></font></fonts><fills count=""2""><fill><patternFill patternType=""none""/></fill><fill><patternFill patternType=""gray125""/></fill></fills><borders count=""1""><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=""1""><xf numFmtId=""0"" fontId=""0"" fillId=""0"" borderId=""0""/></cellStyleXfs><cellXfs count=""3""><xf numFmtId=""0"" fontId=""0"" fillId=""0"" borderId=""0"" xfId=""0""/><xf numFmtId=""0"" fontId=""1"" fillId=""0"" borderId=""0"" xfId=""0"" applyFont=""1""/><xf numFmtId=""4"" fontId=""0"" fillId=""0"" borderId=""0"" xfId=""0"" applyNumberFormat=""1""/></cellXfs><cellStyles count=""1""><cellStyle name=""Normal"" xfId=""0"" builtinId=""0""/></cellStyles></styleSheet>");
            using var xml = XmlWriter.Create(zip.CreateEntry("xl/worksheets/sheet1.xml").Open(),
                new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = true });
            void Start(string name) => xml.WriteStartElement(name, ns);
            void Attr(string name, string value) => xml.WriteAttributeString(name, value);
            string Clean(string value)
            {
                var safe = new StringBuilder(value.Length);
                foreach (var r in value.EnumerateRunes())
                    if (r.Value is 9 or 10 or 13 || r.Value is >= 32 and <= 0xD7FF ||
                        r.Value is >= 0xE000 and <= 0xFFFD || r.Value >= 0x10000)
                        safe.Append(r.ToString());
                return safe.ToString();
            }
            string Column(int i) => ((char)('A' + i)).ToString(); // 23 columns, all within A:W
            void Cell(int i, int row, object? value, bool bold = false, bool number = false)
            {
                Start("c"); Attr("r", Column(i) + row);
                if (bold) Attr("s", "1");
                if (number && value != null && value != DBNull.Value &&
                    decimal.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Number, CultureInfo.InvariantCulture, out var d))
                {
                    Attr("s", "2"); xml.WriteElementString("v", ns, d.ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    Attr("t", "inlineStr"); Start("is"); Start("t");
                    xml.WriteAttributeString("xml", "space", "http://www.w3.org/XML/1998/namespace", "preserve");
                    xml.WriteString(Clean(Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""));
                    xml.WriteEndElement(); xml.WriteEndElement();
                }
                xml.WriteEndElement();
            }
            void Row(int r, Action cells) { Start("row"); Attr("r", r.ToString(CultureInfo.InvariantCulture)); cells(); xml.WriteEndElement(); }
            xml.WriteStartDocument(); Start("worksheet");
            Start("sheetViews"); Start("sheetView"); Attr("workbookViewId", "0");
            Start("pane"); Attr("ySplit","5"); Attr("topLeftCell","A6"); Attr("activePane","bottomLeft"); Attr("state","frozen"); xml.WriteEndElement();
            xml.WriteEndElement(); xml.WriteEndElement();
            Start("cols");
            for (int i = 0; i < fields.Length; i++)
            {
                Start("col"); Attr("min",(i+1).ToString()); Attr("max",(i+1).ToString());
                Attr("width", i == 1 || i == 3 || i == 22 ? "30" : "18"); Attr("customWidth","1"); xml.WriteEndElement();
            }
            xml.WriteEndElement();
            Start("sheetData");
            Row(1, () => Cell(0,1,"Supplier Accounts Listing Report",true));
            Row(2, () => Cell(0,2,"Company: " + company));
            Row(3, () => Cell(0,3,"Prepared by: " + user));
            Row(5, () => { for (int i=0;i<fields.Length;i++) Cell(i,5,fields[i].Header,true); });
            int row = 6;
            foreach (DataRow source in data.Rows)
            {
                Row(row, () => { for (int i=0;i<fields.Length;i++) Cell(i,row,source[fields[i].Field],number:i==17); });
                row++;
            }
            xml.WriteEndElement();
            Start("autoFilter"); Attr("ref", "A5:W" + (row-1)); xml.WriteEndElement();
            xml.WriteEndElement(); xml.WriteEndDocument();
        }
        return stream.ToArray();
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Microsoft.JSInterop;
using TNM.Management.Models;

namespace TNM.Management.Services;

/// <summary>
/// Generates standard OpenXML (.xlsx) Excel workbooks with styled headers, borders, auto-fit column widths,
/// and numeric formatting so exported lists across the entire system open cleanly in Excel.
/// </summary>
public static class ExcelExporter
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PkgRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypesNs = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly XNamespace XdrNs = "http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing";
    private static readonly XNamespace DrawMainNs = "http://schemas.openxmlformats.org/drawingml/2006/main";

    public sealed record PartnerExpiryNoticeItem(
        string PartnerName,
        string DeviceName,
        string PlateNo,
        string Imei,
        string OwnerName,
        string ActivatedAt,
        string ExpiresAt);

    public sealed record ExcelSheetSpec(
        string SheetName,
        IReadOnlyList<string> Headers,
        IEnumerable<object?[]> Rows,
        string? ReportTitle = null,
        string? ReportSubtitle = null);

    public static string FormatFriendlyDeviceName(string? rawLabel, string? fallbackSku = null)
    {
        var key = (rawLabel ?? "").Trim();
        if (string.IsNullOrWhiteSpace(key)) key = (fallbackSku ?? "").Trim();
        return key.ToUpperInvariant() switch
        {
            "XANHGPS" or "SP000001" => "Xanh GPS",
            "NASAGPS" or "SP000019" or "DX00002" => "Nasa GPS",
            "TDCGPS" or "SP000005" => "TDC GPS",
            "MGPS" or "SP000006" => "mGPS",
            "AICAM" or "SP000012" => "Camera AI",
            "CAM4CH" => "Camera 4CH",
            _ => key
        };
    }

    public static string FormatDateDdMmYyyy(string? rawDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate)) return "";
        var trimmed = rawDate.Trim();
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss"];
        if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var dtVi))
            return dtVi.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        return trimmed;
    }

    public static bool TryParseDeviceDate(string? rawDate, out DateTime parsedDate)
    {
        parsedDate = default;
        if (string.IsNullOrWhiteSpace(rawDate)) return false;
        var trimmed = rawDate.Trim();
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd", "dd-MM-yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss"];
        if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            parsedDate = dt.Date;
            return true;
        }
        if (DateTime.TryParse(trimmed, CultureInfo.GetCultureInfo("vi-VN"), DateTimeStyles.None, out var dtVi))
        {
            parsedDate = dtVi.Date;
            return true;
        }
        return false;
    }

    public static async Task DownloadPartnerExpiryNoticeAsync(
        IJSRuntime js,
        string fileNamePrefix,
        string sheetName,
        DateTime? fromDate,
        DateTime? toDate,
        string? recipientPartnerName,
        IReadOnlyList<PartnerExpiryNoticeItem> items,
        byte[]? logoPngBytes = null)
    {
        logoPngBytes ??= TryLoadDefaultReportLogo();
        var bytes = BuildPartnerExpiryNoticeWorkbook(sheetName, fromDate, toDate, recipientPartnerName, items, logoPngBytes);
        var cleanPrefix = SanitizeFileName(fileNamePrefix);
        var fileName = $"{cleanPrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx";
        var base64 = Convert.ToBase64String(bytes);
        await js.InvokeVoidAsync("tnmDownloadExcel", fileName, base64);
    }

    private static byte[]? TryLoadDefaultReportLogo()
    {
        try
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "wwwroot", "imgs", "tnm-report-logo.png"),
                Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "imgs", "tnm-report-logo.png"),
                Path.Combine(AppContext.BaseDirectory, "wwwroot", "imgs", "logo.png"),
                Path.Combine(Directory.GetCurrentDirectory(), "wwwroot", "imgs", "logo.png")
            };
            foreach (var p in candidates)
            {
                if (File.Exists(p))
                    return File.ReadAllBytes(p);
            }
        }
        catch
        {
            // Ignore optional logo read error
        }
        return null;
    }

    public static byte[] BuildPartnerExpiryNoticeWorkbook(
        string sheetName,
        DateTime? fromDate,
        DateTime? toDate,
        string? recipientPartnerName,
        IReadOnlyList<PartnerExpiryNoticeItem> items,
        byte[]? logoPngBytes = null)
    {
        var safeSheetName = SanitizeSheetName(string.IsNullOrWhiteSpace(sheetName) ? "Thông báo gia hạn" : sheetName);
        var hasLogo = logoPngBytes is { Length: > 0 };

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(archive, "[Content_Types].xml", BuildPartnerContentTypesXml(hasLogo));
            WriteXmlEntry(archive, "_rels/.rels", BuildRootRelsXml());
            WriteXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(safeSheetName));
            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml());
            WriteXmlEntry(archive, "xl/styles.xml", BuildPartnerStylesXml());
            WriteXmlEntry(archive, "xl/worksheets/sheet1.xml", BuildPartnerWorksheetXml(fromDate, toDate, recipientPartnerName, items, hasLogo));

            if (hasLogo)
            {
                WriteXmlEntry(archive, "xl/worksheets/_rels/sheet1.xml.rels", BuildPartnerSheetRelsXml());
                WriteXmlEntry(archive, "xl/drawings/drawing1.xml", BuildPartnerDrawingXml());
                WriteXmlEntry(archive, "xl/drawings/_rels/drawing1.xml.rels", BuildPartnerDrawingRelsXml());
                var imgEntry = archive.CreateEntry("xl/media/image1.png", CompressionLevel.Fastest);
                using var imgStream = imgEntry.Open();
                imgStream.Write(logoPngBytes!, 0, logoPngBytes!.Length);
            }
        }
        return ms.ToArray();
    }

    public static async Task DownloadAsync(
        IJSRuntime js,
        string fileNamePrefix,
        string sheetName,
        IReadOnlyList<string> headers,
        IEnumerable<object?[]> rows)
    {
        var (finalHeaders, finalRows) = EnsureNoteColumn(headers, rows);
        var bytes = BuildWorkbook(sheetName, finalHeaders, finalRows);
        var cleanPrefix = SanitizeFileName(fileNamePrefix);
        var fileName = $"{cleanPrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx";
        var base64 = Convert.ToBase64String(bytes);
        await js.InvokeVoidAsync("tnmDownloadExcel", fileName, base64);
    }

    internal static (IReadOnlyList<string> Headers, IReadOnlyList<object?[]> Rows) EnsureNoteColumn(
        IReadOnlyList<string> headers,
        IEnumerable<object?[]> rows)
    {
        var rowList = rows as IReadOnlyList<object?[]> ?? rows.ToList();
        var hasNoteCol = headers.Any(h => !string.IsNullOrWhiteSpace(h) && h.Contains("Ghi chú", StringComparison.OrdinalIgnoreCase));
        if (hasNoteCol)
            return (headers, rowList);

        var nextHeaders = new List<string>(headers.Count + 1);
        nextHeaders.AddRange(headers);
        nextHeaders.Add("Ghi chú");

        var nextRows = new List<object?[]>(rowList.Count);
        foreach (var r in rowList)
        {
            var expanded = new object?[headers.Count + 1];
            var copyLen = Math.Min(r.Length, headers.Count);
            Array.Copy(r, 0, expanded, 0, copyLen);
            expanded[headers.Count] = r.Length > headers.Count ? r[headers.Count] : "";
            nextRows.Add(expanded);
        }
        return (nextHeaders, nextRows);
    }

    public static byte[] BuildWorkbook(
        string sheetName,
        IReadOnlyList<string> headers,
        IEnumerable<object?[]> rows)
    {
        var rowList = rows as IReadOnlyList<object?[]> ?? rows.ToList();
        var safeSheetName = SanitizeSheetName(sheetName);

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(archive, "[Content_Types].xml", BuildContentTypesXml(1));
            WriteXmlEntry(archive, "_rels/.rels", BuildRootRelsXml());
            WriteXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml([safeSheetName]));
            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(1));
            WriteXmlEntry(archive, "xl/styles.xml", BuildStylesXml());
            WriteXmlEntry(archive, "xl/worksheets/sheet1.xml", BuildWorksheetXml(headers, rowList, isSelectedTab: true));
        }
        return ms.ToArray();
    }

    public static byte[] BuildMultiSheetWorkbook(IReadOnlyList<ExcelSheetSpec> sheets)
    {
        if (sheets is null || sheets.Count == 0)
            return BuildWorkbook("Tổng", ["STT", "Ghi chú"], Array.Empty<object?[]>());

        var safeNames = new List<string>(sheets.Count);
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < sheets.Count; i++)
        {
            var baseName = SanitizeSheetName(sheets[i].SheetName);
            var candidate = baseName;
            var suffix = 2;
            while (!usedNames.Add(candidate))
            {
                var suffixStr = $" ({suffix++})";
                candidate = baseName.Length + suffixStr.Length > 31
                    ? baseName[..(31 - suffixStr.Length)] + suffixStr
                    : baseName + suffixStr;
            }
            safeNames.Add(candidate);
        }

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(archive, "[Content_Types].xml", BuildContentTypesXml(sheets.Count));
            WriteXmlEntry(archive, "_rels/.rels", BuildRootRelsXml());
            WriteXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(safeNames));
            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sheets.Count));
            WriteXmlEntry(archive, "xl/styles.xml", BuildStylesXml());

            for (var i = 0; i < sheets.Count; i++)
            {
                var spec = sheets[i];
                var (finalHeaders, finalRows) = EnsureNoteColumn(spec.Headers, spec.Rows);
                WriteXmlEntry(
                    archive,
                    $"xl/worksheets/sheet{i + 1}.xml",
                    BuildWorksheetXml(finalHeaders, finalRows, isSelectedTab: i == 0, spec.ReportTitle, spec.ReportSubtitle));
            }
        }
        return ms.ToArray();
    }

    public static byte[] BuildTwoSheetWorkbook(
        string reportTitle,
        string? reportSubtitle,
        IReadOnlyList<string> summaryHeaders,
        IEnumerable<object?[]> summaryRows,
        IReadOnlyList<string> detailHeaders,
        IEnumerable<object?[]> detailRows)
    {
        var exportedAt = VnDateTimeHelper.FormatDisplay(VnDateTimeHelper.NowVn);
        var cleanSubtitle = string.IsNullOrWhiteSpace(reportSubtitle)
            ? $"Đơn vị: Công ty TNHH TM DV Trường Nhật Minh · Xuất lúc: {exportedAt}"
            : $"{reportSubtitle.Trim()} · Xuất lúc: {exportedAt}";

        return BuildMultiSheetWorkbook(
        [
            new ExcelSheetSpec("Tổng", summaryHeaders, summaryRows, $"{reportTitle} — BẢNG TỔNG HỢP", cleanSubtitle),
            new ExcelSheetSpec("Chi tiết", detailHeaders, detailRows, $"{reportTitle} — BẢNG CHI TIẾT", cleanSubtitle)
        ]);
    }

    public static async Task DownloadTwoSheetAsync(
        IJSRuntime js,
        string fileNamePrefix,
        string reportTitle,
        string? reportSubtitle,
        IReadOnlyList<string> summaryHeaders,
        IEnumerable<object?[]> summaryRows,
        IReadOnlyList<string> detailHeaders,
        IEnumerable<object?[]> detailRows)
    {
        var bytes = BuildTwoSheetWorkbook(reportTitle, reportSubtitle, summaryHeaders, summaryRows, detailHeaders, detailRows);
        await DownloadBytesAsync(js, fileNamePrefix, bytes);
    }

    private static void WriteXmlEntry(ZipArchive archive, string entryPath, XDocument doc)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);
        using var stream = entry.Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            Indent = false,
            OmitXmlDeclaration = false
        });
        doc.Save(writer);
    }

    private static XDocument BuildContentTypesXml(int sheetCount = 1)
    {
        var typesEl = new XElement(ContentTypesNs + "Types",
            new XElement(ContentTypesNs + "Default",
                new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypesNs + "Default",
                new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")),
            new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")));

        for (var i = 1; i <= Math.Max(1, sheetCount); i++)
        {
            typesEl.Add(new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", $"/xl/worksheets/sheet{i}.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        typesEl.Add(new XElement(ContentTypesNs + "Override",
            new XAttribute("PartName", "/xl/styles.xml"),
            new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")));

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), typesEl);
    }

    private static XDocument BuildRootRelsXml() =>
        new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PkgRelNs + "Relationships",
                new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"),
                    new XAttribute("Target", "xl/workbook.xml"))
            ));

    private static XDocument BuildWorkbookXml(string sheetName) => BuildWorkbookXml([sheetName]);

    private static XDocument BuildWorkbookXml(IReadOnlyList<string> sheetNames)
    {
        var sheetsEl = new XElement(MainNs + "sheets");
        for (var i = 0; i < sheetNames.Count; i++)
        {
            sheetsEl.Add(new XElement(MainNs + "sheet",
                new XAttribute("name", sheetNames[i]),
                new XAttribute("sheetId", (i + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute(RelNs + "id", $"rId{i + 1}")));
        }

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "workbook",
                new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
                sheetsEl));
    }

    private static XDocument BuildWorkbookRelsXml(int sheetCount = 1)
    {
        var count = Math.Max(1, sheetCount);
        var relsEl = new XElement(PkgRelNs + "Relationships");
        for (var i = 1; i <= count; i++)
        {
            relsEl.Add(new XElement(PkgRelNs + "Relationship",
                new XAttribute("Id", $"rId{i}"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", $"worksheets/sheet{i}.xml")));
        }
        relsEl.Add(new XElement(PkgRelNs + "Relationship",
            new XAttribute("Id", $"rId{count + 1}"),
            new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles"),
            new XAttribute("Target", "styles.xml")));

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), relsEl);
    }

    private static XDocument BuildStylesXml() =>
        new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "styleSheet",
                new XElement(MainNs + "numFmts",
                    new XAttribute("count", "1"),
                    new XElement(MainNs + "numFmt",
                        new XAttribute("numFmtId", "164"),
                        new XAttribute("formatCode", "#,##0"))
                ),
                new XElement(MainNs + "fonts",
                    new XAttribute("count", "5"),
                    // 0: regular 11pt slate
                    new XElement(MainNs + "font",
                        new XElement(MainNs + "sz", new XAttribute("val", "11")),
                        new XElement(MainNs + "color", new XAttribute("rgb", "FF0F172A")),
                        new XElement(MainNs + "name", new XAttribute("val", "Segoe UI"))
                    ),
                    // 1: bold 11pt white (table header)
                    new XElement(MainNs + "font",
                        new XElement(MainNs + "b"),
                        new XElement(MainNs + "sz", new XAttribute("val", "11")),
                        new XElement(MainNs + "color", new XAttribute("rgb", "FFFFFFFF")),
                        new XElement(MainNs + "name", new XAttribute("val", "Segoe UI"))
                    ),
                    // 2: bold 13pt dark teal (report title)
                    new XElement(MainNs + "font",
                        new XElement(MainNs + "b"),
                        new XElement(MainNs + "sz", new XAttribute("val", "13")),
                        new XElement(MainNs + "color", new XAttribute("rgb", "FF0F766E")),
                        new XElement(MainNs + "name", new XAttribute("val", "Segoe UI"))
                    ),
                    // 3: italic 10pt muted slate (report subtitle)
                    new XElement(MainNs + "font",
                        new XElement(MainNs + "i"),
                        new XElement(MainNs + "sz", new XAttribute("val", "10")),
                        new XElement(MainNs + "color", new XAttribute("rgb", "FF475569")),
                        new XElement(MainNs + "name", new XAttribute("val", "Segoe UI"))
                    ),
                    // 4: bold 11pt dark slate (total / summary row)
                    new XElement(MainNs + "font",
                        new XElement(MainNs + "b"),
                        new XElement(MainNs + "sz", new XAttribute("val", "11")),
                        new XElement(MainNs + "color", new XAttribute("rgb", "FF064E3B")),
                        new XElement(MainNs + "name", new XAttribute("val", "Segoe UI"))
                    )
                ),
                new XElement(MainNs + "fills",
                    new XAttribute("count", "4"),
                    new XElement(MainNs + "fill",
                        new XElement(MainNs + "patternFill", new XAttribute("patternType", "none"))
                    ),
                    new XElement(MainNs + "fill",
                        new XElement(MainNs + "patternFill", new XAttribute("patternType", "gray125"))
                    ),
                    // 2: teal header fill
                    new XElement(MainNs + "fill",
                        new XElement(MainNs + "patternFill",
                            new XAttribute("patternType", "solid"),
                            new XElement(MainNs + "fgColor", new XAttribute("rgb", "FF0F766E")),
                            new XElement(MainNs + "bgColor", new XAttribute("indexed", "64"))
                        )
                    ),
                    // 3: soft emerald summary/total row fill
                    new XElement(MainNs + "fill",
                        new XElement(MainNs + "patternFill",
                            new XAttribute("patternType", "solid"),
                            new XElement(MainNs + "fgColor", new XAttribute("rgb", "FFECFDF5")),
                            new XElement(MainNs + "bgColor", new XAttribute("indexed", "64"))
                        )
                    )
                ),
                new XElement(MainNs + "borders",
                    new XAttribute("count", "2"),
                    new XElement(MainNs + "border",
                        new XElement(MainNs + "left"),
                        new XElement(MainNs + "right"),
                        new XElement(MainNs + "top"),
                        new XElement(MainNs + "bottom"),
                        new XElement(MainNs + "diagonal")
                    ),
                    new XElement(MainNs + "border",
                        new XElement(MainNs + "left", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FFCBD5E1"))),
                        new XElement(MainNs + "right", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FFCBD5E1"))),
                        new XElement(MainNs + "top", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FFCBD5E1"))),
                        new XElement(MainNs + "bottom", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FFCBD5E1"))),
                        new XElement(MainNs + "diagonal")
                    )
                ),
                new XElement(MainNs + "cellStyleXfs",
                    new XAttribute("count", "1"),
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "0"))
                ),
                new XElement(MainNs + "cellXfs",
                    new XAttribute("count", "10"),
                    // 0: default
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "0"),
                        new XAttribute("xfId", "0")),
                    // 1: header cell (bold white text, teal background, border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "1"),
                        new XAttribute("fillId", "2"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyFill", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "center"),
                            new XAttribute("vertical", "center"),
                            new XAttribute("wrapText", "1"))),
                    // 2: text cell (left aligned, border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("vertical", "center"),
                            new XAttribute("wrapText", "1"))),
                    // 3: numeric / currency cell (#,##0, right aligned, border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "164"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyNumberFormat", "1"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "right"),
                            new XAttribute("vertical", "center"))),
                    // 4: center cell (STT, border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "center"),
                            new XAttribute("vertical", "center"))),
                    // 5: report title cell (bold 13pt teal)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "2"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "0"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "left"),
                            new XAttribute("vertical", "center"))),
                    // 6: report subtitle cell (italic 10pt slate)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "3"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "0"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "left"),
                            new XAttribute("vertical", "center"))),
                    // 7: total/summary text cell (bold + emerald fill + border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "4"),
                        new XAttribute("fillId", "3"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyFill", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("vertical", "center"),
                            new XAttribute("wrapText", "1"))),
                    // 8: total/summary numeric cell (#,##0 + bold + emerald fill + border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "164"),
                        new XAttribute("fontId", "4"),
                        new XAttribute("fillId", "3"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyNumberFormat", "1"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyFill", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "right"),
                            new XAttribute("vertical", "center"))),
                    // 9: total/summary center cell (bold + emerald fill + border)
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "4"),
                        new XAttribute("fillId", "3"),
                        new XAttribute("borderId", "1"),
                        new XAttribute("xfId", "0"),
                        new XAttribute("applyFont", "1"),
                        new XAttribute("applyFill", "1"),
                        new XAttribute("applyBorder", "1"),
                        new XAttribute("applyAlignment", "1"),
                        new XElement(MainNs + "alignment",
                            new XAttribute("horizontal", "center"),
                            new XAttribute("vertical", "center")))
                )
            ));

    private static bool IsTotalSummaryRow(object?[] rowValues)
    {
        if (rowValues.Length == 0) return false;
        var c0 = (rowValues[0]?.ToString() ?? "").Trim();
        var c1 = rowValues.Length > 1 ? (rowValues[1]?.ToString() ?? "").Trim() : "";
        return c0 == "—" ||
               c0.StartsWith("TỔNG", StringComparison.OrdinalIgnoreCase) ||
               c1.StartsWith("TỔNG", StringComparison.OrdinalIgnoreCase);
    }

    private static XDocument BuildWorksheetXml(
        IReadOnlyList<string> headers,
        IReadOnlyList<object?[]> rows,
        bool isSelectedTab = true,
        string? reportTitle = null,
        string? reportSubtitle = null)
    {
        var colCount = Math.Max(1, headers.Count);
        var maxLengths = new int[colCount];
        for (var c = 0; c < headers.Count; c++)
        {
            maxLengths[c] = Math.Max(6, (headers[c] ?? "").Length + 4);
        }

        foreach (var row in rows)
        {
            var limit = Math.Min(colCount, row.Length);
            for (var c = 0; c < limit; c++)
            {
                var s = FormatCellPreview(row[c]);
                var firstLineLen = s.Split('\n').Max(l => l.Length);
                if (firstLineLen > maxLengths[c])
                    maxLengths[c] = firstLineLen;
            }
        }

        var colsElement = new XElement(MainNs + "cols");
        for (var c = 0; c < colCount; c++)
        {
            var width = Math.Clamp(maxLengths[c] + 4, 8, 52);
            if (c == 0 && headers[0].Equals("STT", StringComparison.OrdinalIgnoreCase))
                width = 8;
            colsElement.Add(new XElement(MainNs + "col",
                new XAttribute("min", (c + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("max", (c + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("width", width.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("customWidth", "1")));
        }

        var sheetData = new XElement(MainNs + "sheetData");
        var merges = new List<string>();
        var lastColName = GetColumnName(colCount - 1);
        var hasBanner = !string.IsNullOrWhiteSpace(reportTitle);
        var headerRowNum = hasBanner ? 4 : 1;

        if (hasBanner)
        {
            var titleRow = new XElement(MainNs + "row",
                new XAttribute("r", "1"),
                new XAttribute("ht", "25"),
                new XAttribute("customHeight", "1"));
            for (var c = 0; c < colCount; c++)
            {
                titleRow.Add(CreateInlineStringCell(GetColumnName(c) + "1", c == 0 ? reportTitle!.Trim() : "", styleIndex: 5));
            }
            sheetData.Add(titleRow);
            if (colCount > 1) merges.Add($"A1:{lastColName}1");

            var subRow = new XElement(MainNs + "row",
                new XAttribute("r", "2"),
                new XAttribute("ht", "19"),
                new XAttribute("customHeight", "1"));
            for (var c = 0; c < colCount; c++)
            {
                subRow.Add(CreateInlineStringCell(GetColumnName(c) + "2", c == 0 ? (reportSubtitle ?? "").Trim() : "", styleIndex: 6));
            }
            sheetData.Add(subRow);
            if (colCount > 1) merges.Add($"A2:{lastColName}2");

            sheetData.Add(new XElement(MainNs + "row",
                new XAttribute("r", "3"),
                new XAttribute("ht", "8"),
                new XAttribute("customHeight", "1")));
        }

        // Table Header Row
        var headerRow = new XElement(MainNs + "row",
            new XAttribute("r", headerRowNum.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("ht", "26"),
            new XAttribute("customHeight", "1"));
        for (var c = 0; c < headers.Count; c++)
        {
            var cellRef = GetColumnName(c) + headerRowNum.ToString(CultureInfo.InvariantCulture);
            headerRow.Add(CreateInlineStringCell(cellRef, headers[c] ?? "", styleIndex: 1));
        }
        sheetData.Add(headerRow);

        // Data rows
        for (var rIdx = 0; rIdx < rows.Count; rIdx++)
        {
            var excelRowNum = headerRowNum + 1 + rIdx;
            var rowValues = rows[rIdx];
            var isSummary = IsTotalSummaryRow(rowValues);
            var rowEl = new XElement(MainNs + "row",
                new XAttribute("r", excelRowNum.ToString(CultureInfo.InvariantCulture)));
            if (isSummary)
            {
                rowEl.SetAttributeValue("ht", "23");
                rowEl.SetAttributeValue("customHeight", "1");
            }

            var maxLinesInRow = 1;
            var limit = Math.Min(colCount, rowValues.Length);
            for (var c = 0; c < limit; c++)
            {
                var cellRef = GetColumnName(c) + excelRowNum.ToString(CultureInfo.InvariantCulture);
                var val = rowValues[c];
                if (c == 0 && IsNumeric(val, out var sttNum))
                {
                    rowEl.Add(CreateNumericCell(cellRef, sttNum, styleIndex: isSummary ? 9 : 4));
                }
                else if (IsNumeric(val, out var numStr))
                {
                    rowEl.Add(CreateNumericCell(cellRef, numStr, styleIndex: isSummary ? 8 : 3));
                }
                else
                {
                    var text = SanitizeXmlString(val?.ToString() ?? "");
                    if (text.Contains('\n'))
                    {
                        var lineCnt = text.Count(ch => ch == '\n') + 1;
                        if (lineCnt > maxLinesInRow) maxLinesInRow = lineCnt;
                    }
                    var styleIdx = isSummary ? (c == 0 ? 9 : 7) : 2;
                    rowEl.Add(CreateInlineStringCell(cellRef, text, styleIndex: styleIdx));
                }
            }
            if (maxLinesInRow > 1)
            {
                var rowHeight = Math.Min(260, maxLinesInRow * 16 + 6);
                rowEl.SetAttributeValue("ht", rowHeight.ToString(CultureInfo.InvariantCulture));
                rowEl.SetAttributeValue("customHeight", "1");
            }
            sheetData.Add(rowEl);
        }

        var lastRowNum = Math.Max(headerRowNum, headerRowNum + rows.Count);
        var sheetViewEl = new XElement(MainNs + "sheetView",
            new XAttribute("workbookViewId", "0"),
            new XElement(MainNs + "pane",
                new XAttribute("ySplit", headerRowNum.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("topLeftCell", $"A{headerRowNum + 1}"),
                new XAttribute("activePane", "bottomLeft"),
                new XAttribute("state", "frozen")));
        if (isSelectedTab)
        {
            sheetViewEl.SetAttributeValue("tabSelected", "1");
        }

        var worksheetEl = new XElement(MainNs + "worksheet",
            new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
            new XElement(MainNs + "sheetViews", sheetViewEl),
            new XElement(MainNs + "sheetFormatPr",
                new XAttribute("defaultRowHeight", "20")),
            colsElement,
            sheetData,
            new XElement(MainNs + "autoFilter",
                new XAttribute("ref", $"A{headerRowNum}:{lastColName}{lastRowNum}")));

        if (merges.Count > 0)
        {
            var mergeCellsEl = new XElement(MainNs + "mergeCells",
                new XAttribute("count", merges.Count.ToString(CultureInfo.InvariantCulture)));
            foreach (var mRef in merges)
                mergeCellsEl.Add(new XElement(MainNs + "mergeCell", new XAttribute("ref", mRef)));
            worksheetEl.Add(mergeCellsEl);
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), worksheetEl);
    }

    private static XElement CreateInlineStringCell(string cellRef, string text, int styleIndex)
    {
        var tEl = new XElement(MainNs + "t", SanitizeXmlString(text));
        if (text.StartsWith(' ') || text.EndsWith(' ') || text.Contains('\n') || text.Contains('\r'))
        {
            tEl.SetAttributeValue(XNamespace.Xml + "space", "preserve");
        }
        return new XElement(MainNs + "c",
            new XAttribute("r", cellRef),
            new XAttribute("s", styleIndex.ToString(CultureInfo.InvariantCulture)),
            new XAttribute("t", "inlineStr"),
            new XElement(MainNs + "is", tEl));
    }

    private static XElement CreateNumericCell(string cellRef, string invariantNum, int styleIndex) =>
        new(MainNs + "c",
            new XAttribute("r", cellRef),
            new XAttribute("s", styleIndex.ToString(CultureInfo.InvariantCulture)),
            new XElement(MainNs + "v", invariantNum));

    private static bool IsNumeric(object? value, out string invariantNumber)
    {
        switch (value)
        {
            case byte b:
                invariantNumber = b.ToString(CultureInfo.InvariantCulture);
                return true;
            case short s:
                invariantNumber = s.ToString(CultureInfo.InvariantCulture);
                return true;
            case int i:
                invariantNumber = i.ToString(CultureInfo.InvariantCulture);
                return true;
            case long l:
                invariantNumber = l.ToString(CultureInfo.InvariantCulture);
                return true;
            case float f when !float.IsNaN(f) && !float.IsInfinity(f):
                invariantNumber = f.ToString(CultureInfo.InvariantCulture);
                return true;
            case double d when !double.IsNaN(d) && !double.IsInfinity(d):
                invariantNumber = d.ToString(CultureInfo.InvariantCulture);
                return true;
            case decimal m:
                invariantNumber = m.ToString(CultureInfo.InvariantCulture);
                return true;
            default:
                invariantNumber = "";
                return false;
        }
    }

    private static string FormatCellPreview(object? val)
    {
        if (val is null) return "";
        if (val is long l) return l.ToString("N0", CultureInfo.InvariantCulture);
        if (val is int i) return i.ToString("N0", CultureInfo.InvariantCulture);
        if (val is decimal m) return m.ToString("N0", CultureInfo.InvariantCulture);
        return val.ToString() ?? "";
    }

    private static string GetColumnName(int zeroBasedIndex)
    {
        var dividend = zeroBasedIndex + 1;
        var columnName = string.Empty;
        while (dividend > 0)
        {
            var modulo = (dividend - 1) % 26;
            columnName = Convert.ToChar('A' + modulo) + columnName;
            dividend = (dividend - modulo) / 26;
        }
        return columnName;
    }

    private static string SanitizeXmlString(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (XmlConvert.IsXmlChar(ch))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string SanitizeSheetName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "DuLieu";
        var invalid = new[] { '\\', '/', '?', '*', ':', '[', ']' };
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleaned)) cleaned = "DuLieu";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "tnm-export";
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
                sb.Append(ch);
            else if (char.IsWhiteSpace(ch))
                sb.Append('-');
        }
        var res = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(res) ? "tnm-export" : res;
    }

    private static XDocument BuildPartnerContentTypesXml(bool hasLogo)
    {
        var typesEl = new XElement(ContentTypesNs + "Types",
            new XElement(ContentTypesNs + "Default",
                new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypesNs + "Default",
                new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")));

        if (hasLogo)
        {
            typesEl.Add(new XElement(ContentTypesNs + "Default",
                new XAttribute("Extension", "png"),
                new XAttribute("ContentType", "image/png")));
        }

        typesEl.Add(
            new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", "/xl/workbook.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", "/xl/worksheets/sheet1.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")),
            new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", "/xl/styles.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml")));

        if (hasLogo)
        {
            typesEl.Add(new XElement(ContentTypesNs + "Override",
                new XAttribute("PartName", "/xl/drawings/drawing1.xml"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.drawing+xml")));
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), typesEl);
    }

    private static XDocument BuildPartnerSheetRelsXml() =>
        new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PkgRelNs + "Relationships",
                new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing"),
                    new XAttribute("Target", "../drawings/drawing1.xml"))
            ));

    private static XDocument BuildPartnerDrawingRelsXml() =>
        new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(PkgRelNs + "Relationships",
                new XElement(PkgRelNs + "Relationship",
                    new XAttribute("Id", "rId1"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image"),
                    new XAttribute("Target", "../media/image1.png"))
            ));

    private static XDocument BuildPartnerDrawingXml() =>
        new(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(XdrNs + "wsDr",
                new XAttribute(XNamespace.Xmlns + "xdr", XdrNs.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "a", DrawMainNs.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
                new XElement(XdrNs + "oneCellAnchor",
                    new XElement(XdrNs + "from",
                        new XElement(XdrNs + "col", "1"),
                        new XElement(XdrNs + "colOff", "350000"),
                        new XElement(XdrNs + "row", "0"),
                        new XElement(XdrNs + "rowOff", "76200")
                    ),
                    new XElement(XdrNs + "ext",
                        new XAttribute("cx", "1781175"),
                        new XAttribute("cy", "971550")
                    ),
                    new XElement(XdrNs + "pic",
                        new XElement(XdrNs + "nvPicPr",
                            new XElement(XdrNs + "cNvPr",
                                new XAttribute("id", "2"),
                                new XAttribute("name", "Logo Truong Nhat Minh")),
                            new XElement(XdrNs + "cNvPicPr",
                                new XElement(DrawMainNs + "picLocks", new XAttribute("noChangeAspect", "1")))
                        ),
                        new XElement(XdrNs + "blipFill",
                            new XElement(DrawMainNs + "blip", new XAttribute(RelNs + "embed", "rId1")),
                            new XElement(DrawMainNs + "stretch", new XElement(DrawMainNs + "fillRect"))
                        ),
                        new XElement(XdrNs + "spPr",
                            new XElement(DrawMainNs + "xfrm",
                                new XElement(DrawMainNs + "off", new XAttribute("x", "0"), new XAttribute("y", "0")),
                                new XElement(DrawMainNs + "ext", new XAttribute("cx", "1781175"), new XAttribute("cy", "971550"))
                            ),
                            new XElement(DrawMainNs + "prstGeom",
                                new XAttribute("prst", "rect"),
                                new XElement(DrawMainNs + "avLst"))
                        )
                    ),
                    new XElement(XdrNs + "clientData")
                )
            ));

    private static XDocument BuildPartnerStylesXml()
    {
        static XElement FontEl(string sz, bool bold, bool italic, string rgb)
        {
            var f = new XElement(MainNs + "font");
            if (bold) f.Add(new XElement(MainNs + "b"));
            if (italic) f.Add(new XElement(MainNs + "i"));
            f.Add(new XElement(MainNs + "sz", new XAttribute("val", sz)));
            f.Add(new XElement(MainNs + "color", new XAttribute("rgb", rgb)));
            f.Add(new XElement(MainNs + "name", new XAttribute("val", "Times New Roman")));
            return f;
        }

        static XElement XfEl(int fontId, int fillId, int borderId, string? hAlign, string? vAlign = "center", bool wrap = false, int indent = 0)
        {
            var xf = new XElement(MainNs + "xf",
                new XAttribute("numFmtId", "0"),
                new XAttribute("fontId", fontId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("fillId", fillId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("borderId", borderId.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("xfId", "0"),
                new XAttribute("applyFont", "1"),
                new XAttribute("applyFill", fillId > 0 ? "1" : "0"),
                new XAttribute("applyBorder", borderId > 0 ? "1" : "0"),
                new XAttribute("applyAlignment", "1"));

            var align = new XElement(MainNs + "alignment");
            if (!string.IsNullOrEmpty(hAlign)) align.SetAttributeValue("horizontal", hAlign);
            if (!string.IsNullOrEmpty(vAlign)) align.SetAttributeValue("vertical", vAlign);
            if (wrap) align.SetAttributeValue("wrapText", "1");
            if (indent > 0) align.SetAttributeValue("indent", indent.ToString(CultureInfo.InvariantCulture));
            xf.Add(align);
            return xf;
        }

        return new XDocument(
            new XDeclaration("1.0", "UTF-8", "yes"),
            new XElement(MainNs + "styleSheet",
                new XElement(MainNs + "fonts",
                    new XAttribute("count", "5"),
                    FontEl("12", bold: false, italic: false, "FF000000"), // 0: regular 12pt
                    FontEl("12", bold: true, italic: false, "FF000000"),  // 1: bold 12pt
                    FontEl("12", bold: true, italic: true, "FF000000"),   // 2: bold italic 12pt
                    FontEl("15", bold: true, italic: false, "FFFF0000"),  // 3: bold 15pt red
                    FontEl("14", bold: true, italic: false, "FF000000")   // 4: bold 14pt
                ),
                new XElement(MainNs + "fills",
                    new XAttribute("count", "3"),
                    new XElement(MainNs + "fill", new XElement(MainNs + "patternFill", new XAttribute("patternType", "none"))),
                    new XElement(MainNs + "fill", new XElement(MainNs + "patternFill", new XAttribute("patternType", "gray125"))),
                    new XElement(MainNs + "fill",
                        new XElement(MainNs + "patternFill",
                            new XAttribute("patternType", "solid"),
                            new XElement(MainNs + "fgColor", new XAttribute("rgb", "FFFFFFFF")),
                            new XElement(MainNs + "bgColor", new XAttribute("indexed", "64"))))
                ),
                new XElement(MainNs + "borders",
                    new XAttribute("count", "3"),
                    new XElement(MainNs + "border",
                        new XElement(MainNs + "left"),
                        new XElement(MainNs + "right"),
                        new XElement(MainNs + "top"),
                        new XElement(MainNs + "bottom"),
                        new XElement(MainNs + "diagonal")),
                    new XElement(MainNs + "border",
                        new XElement(MainNs + "left", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FF000000"))),
                        new XElement(MainNs + "right", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FF000000"))),
                        new XElement(MainNs + "top", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FF000000"))),
                        new XElement(MainNs + "bottom", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FF000000"))),
                        new XElement(MainNs + "diagonal")),
                    new XElement(MainNs + "border",
                        new XElement(MainNs + "left"),
                        new XElement(MainNs + "right"),
                        new XElement(MainNs + "top"),
                        new XElement(MainNs + "bottom", new XAttribute("style", "thin"), new XElement(MainNs + "color", new XAttribute("rgb", "FF000000"))),
                        new XElement(MainNs + "diagonal"))
                ),
                new XElement(MainNs + "cellStyleXfs",
                    new XAttribute("count", "1"),
                    new XElement(MainNs + "xf",
                        new XAttribute("numFmtId", "0"),
                        new XAttribute("fontId", "0"),
                        new XAttribute("fillId", "0"),
                        new XAttribute("borderId", "0"))
                ),
                new XElement(MainNs + "cellXfs",
                    new XAttribute("count", "15"),
                    XfEl(0, 0, 0, "left"),                        // 0: default regular
                    XfEl(1, 0, 0, "center", wrap: true),          // 1: company info header D1:H5
                    XfEl(3, 0, 0, "center"),                      // 2: red title A7:H7
                    XfEl(4, 0, 0, "center"),                      // 3: date range subtitle A8:H8
                    XfEl(2, 0, 0, "left"),                        // 4: Kinh gui label B10
                    XfEl(1, 0, 0, "left", wrap: true),            // 5: recipient value C10:H10
                    XfEl(0, 0, 2, "left", wrap: true),            // 6: intro line A11:H11 (thin bottom border)
                    XfEl(1, 2, 1, "center", wrap: true),          // 7: table header A12:H12
                    XfEl(0, 2, 1, "center"),                      // 8: table data STT center
                    XfEl(0, 2, 1, "left", wrap: true),            // 9: table data text left
                    XfEl(0, 2, 1, "right"),                       // 10: table data date right
                    XfEl(0, 0, 0, "left", indent: 1),             // 11: footer indented item 1..3
                    XfEl(2, 0, 0, "left", wrap: true),            // 12: footer bold italic note
                    XfEl(1, 0, 0, "center"),                      // 13: signature bold center
                    XfEl(0, 0, 0, "center")                       // 14: signature regular center
                )
            ));
    }

    private static XDocument BuildPartnerWorksheetXml(
        DateTime? fromDate,
        DateTime? toDate,
        string? recipientPartnerName,
        IReadOnlyList<PartnerExpiryNoticeItem> items,
        bool hasLogo)
    {
        double[] colWidths = [7.5, 44.9, 18.0, 16.5, 21.5, 24.0, 19.5, 19.5];
        var colsEl = new XElement(MainNs + "cols");
        for (var i = 0; i < colWidths.Length; i++)
        {
            colsEl.Add(new XElement(MainNs + "col",
                new XAttribute("min", (i + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("max", (i + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("width", colWidths[i].ToString(CultureInfo.InvariantCulture)),
                new XAttribute("customWidth", "1")));
        }

        var sheetData = new XElement(MainNs + "sheetData");
        var merges = new List<string>();

        static XElement MakeRow(int r, double? ht = null)
        {
            var el = new XElement(MainNs + "row", new XAttribute("r", r.ToString(CultureInfo.InvariantCulture)));
            if (ht.HasValue)
            {
                el.SetAttributeValue("ht", ht.Value.ToString(CultureInfo.InvariantCulture));
                el.SetAttributeValue("customHeight", "1");
            }
            return el;
        }

        static void FillMergedSpan(XElement rowEl, int rowNum, int startColZero, int endColZero, string firstText, int styleIndex)
        {
            for (var c = startColZero; c <= endColZero; c++)
            {
                var cellRef = GetColumnName(c) + rowNum.ToString(CultureInfo.InvariantCulture);
                rowEl.Add(CreateInlineStringCell(cellRef, c == startColZero ? firstText : "", styleIndex));
            }
        }

        // Rows 1..5: Logo in A1:C5 + Company Header in D1:H5
        const string companyHeader = "CÔNG TY TNHH TM DV TRƯỜNG NHẬT MINH\nMã số thuế: 0317650173\nĐịa chỉ: 435A Phạm Văn Đồng, Phường Bình Lợi Trung, TP Hồ Chí Minh, Việt Nam";
        for (var r = 1; r <= 5; r++)
        {
            var rowEl = MakeRow(r, 18.0);
            FillMergedSpan(rowEl, r, 0, 2, r == 1 && !hasLogo ? "TRƯỜNG NHẬT MINH" : "", styleIndex: 1);
            FillMergedSpan(rowEl, r, 3, 7, r == 1 ? companyHeader : "", styleIndex: 1);
            sheetData.Add(rowEl);
        }
        merges.Add("A1:C5");
        merges.Add("D1:H5");

        // Row 6: Spacer
        sheetData.Add(MakeRow(6, 10.0));

        // Row 7: Red Title
        var row7 = MakeRow(7, 22.0);
        FillMergedSpan(row7, 7, 0, 7, "THÔNG BÁO CÁC THIẾT BỊ ĐẾN HẠN GIA HẠN", styleIndex: 2);
        sheetData.Add(row7);
        merges.Add("A7:H7");

        // Row 8: Date Range Subtitle
        var fromTxt = fromDate.HasValue ? fromDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "….....";
        var toTxt = toDate.HasValue ? toDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "….........";
        var subtitle = fromDate.HasValue && toDate.HasValue
            ? $"TỪ NGÀY {fromTxt} ĐẾN HẾT NGÀY {toTxt}"
            : (!fromDate.HasValue && toDate.HasValue
                ? $"TÍNH ĐẾN HẾT NGÀY {toTxt}"
                : $"TỪ NGÀY {fromTxt} ĐẾN HẾT NGÀY {toTxt}");
        var row8 = MakeRow(8, 20.0);
        FillMergedSpan(row8, 8, 0, 7, subtitle, styleIndex: 3);
        sheetData.Add(row8);
        merges.Add("A8:H8");

        // Row 9: Spacer
        sheetData.Add(MakeRow(9, 10.0));

        // Row 10: Kính gửi
        var row10 = MakeRow(10, 19.0);
        row10.Add(CreateInlineStringCell("B10", "Kính gửi:", styleIndex: 4));
        FillMergedSpan(row10, 10, 2, 7, (recipientPartnerName ?? "").Trim(), styleIndex: 5);
        sheetData.Add(row10);
        merges.Add("C10:H10");

        // Row 11: Intro sentence
        var row11 = MakeRow(11, 30.0);
        FillMergedSpan(row11, 11, 0, 7, "Công ty Trường Nhật Minh trân trọng gửi đến Quý Đối tác Danh sách các thiết bị sắp đến hạn gia hạn dịch vụ.", styleIndex: 6);
        sheetData.Add(row11);
        merges.Add("A11:H11");

        // Row 12: Table Header
        string[] tableHeaders =
        [
            "STT",
            "Tên Khách hàng",
            "Tên Thiết bị",
            "Biển số xe",
            "Số EMEI thiết bị",
            "Tên Khách hàng",
            "Ngày kích hoạt",
            "Ngày hết hạn"
        ];
        var row12 = MakeRow(12, 22.0);
        for (var c = 0; c < tableHeaders.Length; c++)
        {
            row12.Add(CreateInlineStringCell(GetColumnName(c) + "12", tableHeaders[c], styleIndex: 7));
        }
        sheetData.Add(row12);

        // Rows 13 .. 12 + items.Count: Device rows
        for (var idx = 0; idx < items.Count; idx++)
        {
            var rNum = 13 + idx;
            var it = items[idx];
            var rEl = MakeRow(rNum, 19.0);
            rEl.Add(CreateNumericCell($"A{rNum}", (idx + 1).ToString(CultureInfo.InvariantCulture), styleIndex: 8));
            rEl.Add(CreateInlineStringCell($"B{rNum}", it.PartnerName ?? "", styleIndex: 9));
            rEl.Add(CreateInlineStringCell($"C{rNum}", it.DeviceName ?? "", styleIndex: 9));
            rEl.Add(CreateInlineStringCell($"D{rNum}", it.PlateNo ?? "", styleIndex: 9));
            rEl.Add(CreateInlineStringCell($"E{rNum}", it.Imei ?? "", styleIndex: 9));
            rEl.Add(CreateInlineStringCell($"F{rNum}", it.OwnerName ?? "", styleIndex: 9));
            rEl.Add(CreateInlineStringCell($"G{rNum}", FormatDateDdMmYyyy(it.ActivatedAt), styleIndex: 10));
            rEl.Add(CreateInlineStringCell($"H{rNum}", FormatDateDdMmYyyy(it.ExpiresAt), styleIndex: 10));
            sheetData.Add(rEl);
        }

        // Spacer row after table
        var afterTableSpacer = 13 + items.Count;
        sheetData.Add(MakeRow(afterTableSpacer, 12.0));

        // Footer section (exact wording & layout of partner template)
        var fStart = afterTableSpacer + 1;
        void AddFullWidthFooterLine(int rNum, string text, int styleIdx, double ht = 19.0)
        {
            var rEl = MakeRow(rNum, ht);
            FillMergedSpan(rEl, rNum, 0, 7, text, styleIdx);
            sheetData.Add(rEl);
            merges.Add($"A{rNum}:H{rNum}");
        }

        AddFullWidthFooterLine(fStart, "Để đảm bảo thiết bị hoạt động ổn định, duy trì kết nối và không bị gián đoạn dịch vụ, kính đề nghị Quý Đối tác:", styleIdx: 0, ht: 19.0);
        AddFullWidthFooterLine(fStart + 1, "1. Kiểm tra, đối chiếu thông tin thiết bị và thời hạn sử dụng theo danh sách.", styleIdx: 11, ht: 18.5);
        AddFullWidthFooterLine(fStart + 2, "2. Xác nhận danh sách thiết bị cần gia hạn.", styleIdx: 11, ht: 18.5);
        AddFullWidthFooterLine(fStart + 3, "3. Phối hợp làm việc với Khách hàng hoàn tất thủ tục gia hạn trước ngày hết hạn dịch vụ.", styleIdx: 11, ht: 18.5);
        AddFullWidthFooterLine(fStart + 4, "Lưu ý: Các thiết bị quá hạn có thể bị gián đoạn kết nối, ảnh hưởng đến việc giám sát và quản lý phương tiện.", styleIdx: 12, ht: 20.0);

        sheetData.Add(MakeRow(fStart + 5, 10.0));
        AddFullWidthFooterLine(fStart + 6, "Trường Nhật Minh rất mong nhận được sự phối hợp và phản hồi từ Quý Đối tác để đảm bảo quyền lợi sử dụng dịch vụ.", styleIdx: 0, ht: 19.0);
        AddFullWidthFooterLine(fStart + 7, "Trân trọng cảm ơn Quý Đối tác đã tin tưởng và đồng hành!", styleIdx: 0, ht: 19.0);

        sheetData.Add(MakeRow(fStart + 8, 12.0));

        var sigRow1 = fStart + 9;
        var sigEl1 = MakeRow(sigRow1, 20.0);
        FillMergedSpan(sigEl1, sigRow1, 4, 7, "CÔNG TY TRƯỜNG NHẬT MINH", styleIndex: 13);
        sheetData.Add(sigEl1);
        merges.Add($"E{sigRow1}:H{sigRow1}");

        var sigRow2 = fStart + 10;
        var sigEl2 = MakeRow(sigRow2, 19.0);
        FillMergedSpan(sigEl2, sigRow2, 4, 7, "Bộ phận Chăm sóc Khách hàng", styleIndex: 14);
        sheetData.Add(sigEl2);
        merges.Add($"E{sigRow2}:H{sigRow2}");

        var mergeCellsEl = new XElement(MainNs + "mergeCells",
            new XAttribute("count", merges.Count.ToString(CultureInfo.InvariantCulture)));
        foreach (var mRef in merges)
            mergeCellsEl.Add(new XElement(MainNs + "mergeCell", new XAttribute("ref", mRef)));

        var worksheetEl = new XElement(MainNs + "worksheet",
            new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
            new XElement(MainNs + "sheetViews",
                new XElement(MainNs + "sheetView",
                    new XAttribute("tabSelected", "1"),
                    new XAttribute("workbookViewId", "0"))
            ),
            new XElement(MainNs + "sheetFormatPr",
                new XAttribute("defaultRowHeight", "18.6")),
            colsEl,
            sheetData,
            mergeCellsEl,
            new XElement(MainNs + "pageMargins",
                new XAttribute("left", "0.45"),
                new XAttribute("right", "0.45"),
                new XAttribute("top", "0.55"),
                new XAttribute("bottom", "0.55"),
                new XAttribute("header", "0.3"),
                new XAttribute("footer", "0.3")));

        if (hasLogo)
        {
            worksheetEl.Add(new XElement(MainNs + "drawing", new XAttribute(RelNs + "id", "rId1")));
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), worksheetEl);
    }

    public static async Task DownloadBytesAsync(IJSRuntime js, string fileNamePrefix, byte[] workbookBytes)
    {
        var cleanPrefix = SanitizeFileName(fileNamePrefix);
        var fileName = $"{cleanPrefix}-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx";
        var base64 = Convert.ToBase64String(workbookBytes);
        await js.InvokeVoidAsync("tnmDownloadExcel", fileName, base64);
    }

    public static byte[] BuildInventoryWorkbook(DemoDb db)
    {
        var stock = db.Stock();
        var sumHeaders = new[]
        {
            "STT", "Mã sản phẩm", "Tên thiết bị", "Tồn trong kho", "Đang ký gửi / KT giữ",
            "Đã lắp đặt", "Bảo hành / Khác", "Tổng số IMEI", "Ghi chú"
        };
        var grouped = stock
            .GroupBy(x => new { x.Sku, x.Product })
            .OrderBy(g => g.Key.Sku)
            .ToList();

        var sumRows = new List<object?[]>(grouped.Count + 1);
        for (var i = 0; i < grouped.Count; i++)
        {
            var g = grouped[i];
            var inStock = g.Count(x => x.Status == "IN_STOCK");
            var held = g.Count(x => x.Status is "CONSIGNED" or "TECHNICIAN");
            var installed = g.Count(x => x.Status == "INSTALLED");
            var other = g.Count() - inStock - held - installed;
            sumRows.Add([i + 1, g.Key.Sku, g.Key.Product, inStock, held, installed, other, g.Count(), ""]);
        }
        sumRows.Add([
            "—", "TỔNG CỘNG", $"{grouped.Count:N0} dòng thiết bị",
            stock.Count(x => x.Status == "IN_STOCK"),
            stock.Count(x => x.Status is "CONSIGNED" or "TECHNICIAN"),
            stock.Count(x => x.Status == "INSTALLED"),
            stock.Count(x => x.Status is not ("IN_STOCK" or "CONSIGNED" or "TECHNICIAN" or "INSTALLED")),
            stock.Count,
            "Tổng hợp toàn bộ IMEI hệ thống"
        ]);

        var detailHeaders = new[] { "STT", "Số IMEI", "Mã sản phẩm", "Tên thiết bị", "Trạng thái", "Nơi giữ", "Cập nhật", "Ghi chú" };
        var detailRows = stock.Select((x, idx) => new object?[]
        {
            idx + 1, x.Imei, x.Sku, x.Product, VnLabels.StockStatus(x.Status), x.Holder, VnDateTimeHelper.FormatDisplay(x.UpdatedAt), x.Notes
        });

        return BuildTwoSheetWorkbook("BÁO CÁO TỒN KHO THIẾT BỊ IMEI", $"Tổng số: {stock.Count:N0} thiết bị", sumHeaders, sumRows, detailHeaders, detailRows);
    }

    public static byte[] BuildProductCatalogWorkbook(ProductMaster master)
    {
        var products = master.Products(includeInactive: true);
        var sumHeaders = new[]
        {
            "STT", "Nhóm sản phẩm", "Tổng số mã SP", "Quản lý theo IMEI", "Quản lý theo Số lượng",
            "Dịch vụ / Khác", "Đang kinh doanh", "Ngừng kinh doanh", "Tổng tồn khả dụng", "Ghi chú"
        };
        var grouped = products
            .GroupBy(x => string.IsNullOrWhiteSpace(x.GroupName) ? "Chưa phân nhóm" : x.GroupName)
            .OrderBy(g => g.Key)
            .ToList();

        var sumRows = new List<object?[]>(grouped.Count + 1);
        for (var i = 0; i < grouped.Count; i++)
        {
            var g = grouped[i];
            sumRows.Add([
                i + 1,
                g.Key,
                g.Count(),
                g.Count(x => x.Kind == "GOODS" && x.UsesImei),
                g.Count(x => x.Kind == "GOODS" && !x.UsesImei),
                g.Count(x => x.Kind != "GOODS"),
                g.Count(x => x.IsActive),
                g.Count(x => !x.IsActive),
                g.Sum(x => x.StockInHand),
                ""
            ]);
        }
        sumRows.Add([
            "—", "TỔNG CỘNG", products.Count,
            products.Count(x => x.Kind == "GOODS" && x.UsesImei),
            products.Count(x => x.Kind == "GOODS" && !x.UsesImei),
            products.Count(x => x.Kind != "GOODS"),
            products.Count(x => x.IsActive),
            products.Count(x => !x.IsActive),
            products.Sum(x => x.StockInHand),
            "Tổng hợp danh mục sản phẩm"
        ]);

        var detailHeaders = new[]
        {
            "STT", "Mã sản phẩm", "Tên sản phẩm", "Nhóm sản phẩm", "Phân loại", "Đơn vị tính",
            "Quản lý IMEI", "Giá bán chuẩn (VND)", "Giá gia hạn 12T (VND)", "Tồn khả dụng", "Bảo hành (tháng)", "Trạng thái", "Ghi chú"
        };
        var detailRows = products.Select((x, idx) => new object?[]
        {
            idx + 1, x.Sku, x.Name, x.GroupName, VnLabels.ProductKind(x.Kind), x.Unit,
            x.UsesImei ? "Có" : "Không", x.StandardPriceVnd, x.RenewalPriceVnd, x.StockInHand,
            x.WarrantyMonths, x.IsActive ? "Đang kinh doanh" : "Ngừng kinh doanh", x.Notes
        });

        return BuildTwoSheetWorkbook("BÁO CÁO DANH MỤC SẢN PHẨM & TỒN KHO", $"Tổng số: {products.Count:N0} mã sản phẩm", sumHeaders, sumRows, detailHeaders, detailRows);
    }

    public static byte[] BuildQuantityLedgerWorkbook(V6Ops ops, long userId)
    {
        var balances = ops.Balances(userId);
        var movements = ops.Movements(userId, 200000);

        var sumHeaders = new[] { "STT", "Kho hàng", "Vị trí lưu trữ", "Mã sản phẩm", "Tên sản phẩm", "Số lượng tồn hiện tại", "Ghi chú" };
        var sumRows = new List<object?[]>(balances.Count + 1);
        for (var i = 0; i < balances.Count; i++)
        {
            var b = balances[i];
            sumRows.Add([i + 1, b.Warehouse, b.Location, b.Sku, b.Product, b.Quantity, ""]);
        }
        sumRows.Add(["—", "TỔNG CỘNG", $"{balances.Select(x => x.WarehouseId).Distinct().Count()} kho", "", $"{balances.Count} dòng vị trí", balances.Sum(x => x.Quantity), "Tổng tồn kho theo vị trí"]);

        var detailHeaders = new[] { "STT", "Thời gian", "Số phiếu", "Mã sản phẩm", "Kho", "Vị trí", "Số lượng +/-", "Nghiệp vụ kho", "Ghi chú" };
        var detailRows = movements.Select((x, idx) => new object?[]
        {
            idx + 1, VnDateTimeHelper.FormatDisplay(x.When), x.Document, x.Sku, x.Warehouse, x.Location, x.Delta, VnLabels.QuantityMovementType(x.Type), x.Note
        });

        return BuildTwoSheetWorkbook("BÁO CÁO TỒN & SỔ KHO SỐ LƯỢNG", $"Số dư vị trí: {balances.Count:N0} · Giao dịch kho: {movements.Count:N0}", sumHeaders, sumRows, detailHeaders, detailRows);
    }

    public static byte[] BuildInvoicesWorkbook(DemoDb db, IEnumerable<string>? visibleTypes = null, string? categoryFilter = null)
    {
        var query = db.Invoices().Where(x => visibleTypes is null || visibleTypes.Contains(x.Type));
        if (!string.IsNullOrWhiteSpace(categoryFilter) && categoryFilter != "ALL")
        {
            query = categoryFilter.ToUpperInvariant() switch
            {
                "PURCHASE" => query.Where(x => x.Type is "PURCHASE" or "SUPPLIER"),
                "SALE" => query.Where(x => x.Type == "SALE"),
                "RENEWAL" => query.Where(x => x.Type == "RENEWAL"),
                "OTHER" => query.Where(x => x.Type is "SERVICE" or "COMMISSION" || x.Type is not ("SALE" or "RENEWAL" or "PURCHASE" or "SUPPLIER")),
                _ => query.Where(x => string.Equals(x.Type, categoryFilter, StringComparison.OrdinalIgnoreCase))
            };
        }

        var list = query.ToList();
        var sumHeaders = new[]
        {
            "STT", "Nhóm công nợ", "Tính chất", "Số chứng từ", "Tổng phát sinh (VND)", "Đã thanh toán (VND)", "Còn nợ (VND)", "Ghi chú"
        };
        var grouped = list
            .GroupBy(x => new { TypeLabel = VnLabels.InvoiceType(x.Type), Nature = x.IsReceivable ? "Khoản phải thu (+)" : "Khoản phải trả (−)" })
            .OrderBy(g => g.Key.Nature)
            .ThenBy(g => g.Key.TypeLabel)
            .ToList();

        var sumRows = new List<object?[]>(grouped.Count + 1);
        for (var i = 0; i < grouped.Count; i++)
        {
            var g = grouped[i];
            sumRows.Add([i + 1, g.Key.TypeLabel, g.Key.Nature, g.Count(), g.Sum(x => x.Total), g.Sum(x => x.Paid), g.Sum(x => x.Balance), ""]);
        }
        sumRows.Add([
            "—", "TỔNG CỘNG", "Toàn bộ chứng từ lọc", list.Count,
            list.Sum(x => x.Total), list.Sum(x => x.Paid), list.Sum(x => x.Balance),
            $"Phải thu còn lại: {list.Where(x => x.IsReceivable).Sum(x => x.Balance):N0} ₫ · Phải trả còn lại: {list.Where(x => !x.IsReceivable).Sum(x => x.Balance):N0} ₫"
        ]);

        var detailHeaders = new[]
        {
            "STT", "Kỳ Tháng/Năm", "Số chứng từ", "Loại công nợ", "Tính chất", "Đối tác / Thụ hưởng", "Tham chiếu",
            "Chi tiết mặt hàng / Nội dung", "Số EMEI & Biển số", "Phát sinh (VND)", "Đã thanh toán (VND)", "Còn nợ (VND)",
            "Trạng thái", "Ngày lập", "Đến hạn", "Ghi chú"
        };

        var detailRows = list.Select((x, idx) =>
        {
            var lineSummary = x.Lines is { Count: > 0 }
                ? string.Join(" | ", x.Lines.Select(l => $"{(string.IsNullOrWhiteSpace(l.ProductSku) ? "" : $"[{l.ProductSku}] ")}{l.Description} (SL: {l.Quantity} × {l.UnitPrice:N0})"))
                : x.Notes;
            var nature = x.IsReceivable ? "Khoản phải thu" : "Khoản phải trả";
            return new object?[]
            {
                idx + 1, x.PeriodLabel, x.Code, VnLabels.InvoiceType(x.Type), nature, x.Customer, x.RefCode, lineSummary, x.CombinedImeiAndPlate,
                x.Total, x.Paid, x.Balance,
                VnLabels.InvoiceStatus(x.Status), VnDateTimeHelper.FormatDisplay(x.CreatedAt), VnDateTimeHelper.FormatDisplay(x.DueAt, false), x.Notes
            };
        });

        return BuildTwoSheetWorkbook("BÁO CÁO CÔNG NỢ PHẢI THU & PHẢI TRẢ", $"Tổng số: {list.Count:N0} chứng từ công nợ", sumHeaders, sumRows, detailHeaders, detailRows);
    }

    public static byte[] BuildCashBookWorkbook(DemoDb db)
    {
        var summary = db.CashBookSummary();
        var payments = db.Payments();

        var sumHeaders = new[]
        {
            "STT", "Quỹ / Khoản mục Thu Chi", "Phân loại", "Số phiếu GD", "Tổng Thu (+) (VND)", "Tổng Chi (-) (VND)", "Chênh lệch / Tồn quỹ (VND)", "Ghi chú"
        };
        var sumRows = new List<object?[]>
        {
            new object?[] { 1, "1. Quỹ Tiền mặt", "Cân đối nguồn quỹ", payments.Count(p => p.Method == "CASH"), summary.CashInVnd, summary.CashOutVnd, summary.CashBalanceVnd, "Tồn quỹ Tiền mặt hiện tại" },
            new object?[] { 2, "2. Quỹ Ngân hàng", "Cân đối nguồn quỹ", payments.Count(p => p.Method != "CASH"), summary.BankInVnd, summary.BankOutVnd, summary.BankBalanceVnd, "Tồn quỹ Ngân hàng hiện tại" }
        };

        var catGroups = payments
            .GroupBy(p => !string.IsNullOrWhiteSpace(p.CategoryName)
                ? p.CategoryName
                : (p.Direction == "IN" ? "Khoản thu: Thu khách / Công nợ" : "Khoản chi: Thanh toán NCC / Vận hành"))
            .OrderByDescending(g => g.Sum(x => x.Direction == "IN" ? x.Amount : 0L))
            .ThenByDescending(g => g.Sum(x => x.Direction == "OUT" ? x.Amount : 0L))
            .ToList();

        var nextIdx = 3;
        foreach (var cg in catGroups)
        {
            var inAmt = cg.Where(x => x.Direction == "IN").Sum(x => x.Amount);
            var outAmt = cg.Where(x => x.Direction == "OUT").Sum(x => x.Amount);
            sumRows.Add([nextIdx++, cg.Key, inAmt >= outAmt ? "Hạng mục Thu (+)" : "Hạng mục Chi (−)", cg.Count(), inAmt, outAmt, inAmt - outAmt, ""]);
        }

        sumRows.Add([
            "—", "TỔNG CỘNG TOÀN SỔ QUỸ", "Tổng Thu − Tổng Chi", payments.Count,
            summary.TotalInVnd, summary.TotalOutVnd, summary.TotalBalanceVnd,
            "Tổng tồn quỹ toàn công ty (Tiền mặt + Ngân hàng)"
        ]);

        var detailHeaders = new[]
        {
            "STT", "Số phiếu", "Loại giao dịch", "Hạng mục Thu/Chi", "Nguồn quỹ", "Chứng từ công nợ",
            "Đối tác / Khách hàng / NCC / NV bán hàng", "Số tiền Thu (+)", "Số tiền Chi (-)", "Tồn quỹ sau GD", "Ngày giao dịch", "Ghi chú"
        };

        var detailRows = new List<object?[]>(payments.Count);
        var stt = 1;
        foreach (var p in payments)
        {
            var itemCat = !string.IsNullOrWhiteSpace(p.CategoryName)
                ? p.CategoryName
                : (p.Direction == "IN"
                    ? "Khoản thu: Thu khách / Công nợ"
                    : p.InvoiceType is "PURCHASE" or "SUPPLIER"
                        ? "Khoản chi: Nhập hàng NCC"
                        : "Khoản chi: Hoa hồng NV bán hàng / Kỹ thuật");
            detailRows.Add([
                stt++,
                p.PaymentNo,
                VnLabels.PaymentDirection(p.Direction),
                itemCat,
                VnLabels.PaymentMethod(p.Method),
                p.InvoiceNo,
                p.Partner,
                p.Direction == "IN" ? p.Amount : 0L,
                p.Direction == "OUT" ? p.Amount : 0L,
                p.BalanceAfterTotalVnd,
                VnDateTimeHelper.FormatDisplay(p.PaidAt),
                p.Notes
            ]);
        }

        return BuildTwoSheetWorkbook("BÁO CÁO SỔ QUỸ THU CHI & TỒN QUỸ", $"Tổng số: {payments.Count:N0} phiếu giao dịch", sumHeaders, sumRows, detailHeaders, detailRows);
    }

    public static async Task DownloadFinancialIncomeStatementAsync(
        IJSRuntime js,
        string fileNamePrefix,
        FinancialIncomeStatementVm report,
        bool hideZeroSubRows = false)
    {
        var bytes = BuildFinancialIncomeStatementWorkbook(report, hideZeroSubRows);
        await DownloadBytesAsync(js, fileNamePrefix, bytes);
    }

    public static byte[] BuildFinancialIncomeStatementWorkbook(
        FinancialIncomeStatementVm report,
        bool hideZeroSubRows = false)
    {
        var detailHeaders = new[]
        {
            "STT", "Kỳ báo cáo", "Ngày chứng từ", "Nhóm chỉ tiêu KQKD", "Khoản mục chi tiết",
            "Mã chứng từ / Số phiếu", "Đối tác / Đơn vị / Người nhận", "Số tiền (VND)", "Ghi chú"
        };
        var detailRows = new List<object?[]>(report.DetailEntries.Count);
        for (var i = 0; i < report.DetailEntries.Count; i++)
        {
            var d = report.DetailEntries[i];
            detailRows.Add([
                i + 1,
                d.PeriodLabel,
                d.OccurredAt,
                d.SectionLabel,
                d.LineLabel,
                d.DocCode,
                d.PartnerName,
                d.AmountVnd,
                d.Note
            ]);
        }

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteXmlEntry(archive, "[Content_Types].xml", BuildContentTypesXml(2));
            WriteXmlEntry(archive, "_rels/.rels", BuildRootRelsXml());
            WriteXmlEntry(archive, "xl/workbook.xml", BuildWorkbookXml(["Tổng", "Chi tiết"]));
            WriteXmlEntry(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(2));
            WriteXmlEntry(archive, "xl/styles.xml", BuildStylesXml());
            WriteXmlEntry(archive, "xl/worksheets/sheet1.xml", BuildFinancialStatementWorksheetXml(report, hideZeroSubRows));
            WriteXmlEntry(
                archive,
                "xl/worksheets/sheet2.xml",
                BuildWorksheetXml(
                    detailHeaders,
                    detailRows,
                    isSelectedTab: false,
                    "BÁO CÁO KẾT QUẢ HOẠT ĐỘNG KINH DOANH — SỔ CHI TIẾT CHỨNG TỪ",
                    $"{report.BranchName} · Năm {report.SelectedYear} · Ngày lập: {report.GeneratedAtDisplay}"));
        }
        return ms.ToArray();
    }

    private static XDocument BuildFinancialStatementWorksheetXml(
        FinancialIncomeStatementVm report,
        bool hideZeroSubRows)
    {
        var colCount = 1 + report.Columns.Count + 1; // Chỉ tiêu + Các cột Tháng + Tổng
        var lastColName = GetColumnName(colCount - 1);

        var colsEl = new XElement(MainNs + "cols");
        colsEl.Add(new XElement(MainNs + "col",
            new XAttribute("min", "1"),
            new XAttribute("max", "1"),
            new XAttribute("width", "44"),
            new XAttribute("customWidth", "1")));
        for (var c = 1; c < colCount; c++)
        {
            colsEl.Add(new XElement(MainNs + "col",
                new XAttribute("min", (c + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("max", (c + 1).ToString(CultureInfo.InvariantCulture)),
                new XAttribute("width", "19"),
                new XAttribute("customWidth", "1")));
        }

        var sheetData = new XElement(MainNs + "sheetData");
        var merges = new List<string>();

        // Dòng 1: Báo cáo kết quả hoạt động kinh doanh
        var row1 = new XElement(MainNs + "row", new XAttribute("r", "1"), new XAttribute("ht", "28"), new XAttribute("customHeight", "1"));
        row1.Add(CreateInlineStringCell("A1", "Báo cáo kết quả hoạt động kinh doanh", styleIndex: 5));
        sheetData.Add(row1);
        if (colCount > 1) merges.Add($"A1:{lastColName}1");

        // Dòng 2: Ngày lập
        var row2 = new XElement(MainNs + "row", new XAttribute("r", "2"), new XAttribute("ht", "19"), new XAttribute("customHeight", "1"));
        row2.Add(CreateInlineStringCell("A2", $"Ngày lập: {report.GeneratedAtDisplay}", styleIndex: 6));
        sheetData.Add(row2);
        if (colCount > 1) merges.Add($"A2:{lastColName}2");

        // Dòng 3: Chi nhánh / Đơn vị
        var row3 = new XElement(MainNs + "row", new XAttribute("r", "3"), new XAttribute("ht", "19"), new XAttribute("customHeight", "1"));
        row3.Add(CreateInlineStringCell("A3", report.BranchName, styleIndex: 6));
        sheetData.Add(row3);
        if (colCount > 1) merges.Add($"A3:{lastColName}3");

        // Dòng 4: Dòng trống ngăn cách đúng chuẩn mẫu báo cáo tài chính
        sheetData.Add(new XElement(MainNs + "row", new XAttribute("r", "4"), new XAttribute("ht", "10"), new XAttribute("customHeight", "1")));

        // Dòng 5: Tiêu đề cột (Chỉ tiêu | T12.2026 | T11.2026 | ... | Tổng)
        const int headerRowNum = 5;
        var headerRow = new XElement(MainNs + "row",
            new XAttribute("r", "5"),
            new XAttribute("ht", "26"),
            new XAttribute("customHeight", "1"));
        headerRow.Add(CreateInlineStringCell("A5", "Chỉ tiêu", styleIndex: 1));
        for (var i = 0; i < report.Columns.Count; i++)
        {
            var colRef = GetColumnName(i + 1) + "5";
            headerRow.Add(CreateInlineStringCell(colRef, report.Columns[i].Label, styleIndex: 1));
        }
        headerRow.Add(CreateInlineStringCell(GetColumnName(colCount - 1) + "5", "Tổng", styleIndex: 1));
        sheetData.Add(headerRow);

        var visibleLines = hideZeroSubRows
            ? report.Lines.Where(l => l.IsMajor || l.TotalValue != 0 || l.MonthValues.Any(v => v != 0)).ToList()
            : report.Lines;

        for (var rIdx = 0; rIdx < visibleLines.Count; rIdx++)
        {
            var ln = visibleLines[rIdx];
            var excelRowNum = headerRowNum + 1 + rIdx;
            var rowStr = excelRowNum.ToString(CultureInfo.InvariantCulture);
            var rowEl = new XElement(MainNs + "row",
                new XAttribute("r", rowStr),
                new XAttribute("ht", ln.IsMajor ? "23" : "20"),
                new XAttribute("customHeight", "1"));

            var displayLabel = ln.IsMajor ? ln.Label : $"    {ln.Label}";
            rowEl.Add(CreateInlineStringCell("A" + rowStr, displayLabel, styleIndex: ln.IsMajor ? 7 : 2));

            for (var mIdx = 0; mIdx < report.Columns.Count; mIdx++)
            {
                var cRef = GetColumnName(mIdx + 1) + rowStr;
                var val = mIdx < ln.MonthValues.Length ? ln.MonthValues[mIdx] : 0L;
                rowEl.Add(CreateNumericCell(cRef, val.ToString(CultureInfo.InvariantCulture), styleIndex: ln.IsMajor ? 8 : 3));
            }

            var totalRef = GetColumnName(colCount - 1) + rowStr;
            rowEl.Add(CreateNumericCell(totalRef, ln.TotalValue.ToString(CultureInfo.InvariantCulture), styleIndex: ln.IsMajor ? 8 : 3));
            sheetData.Add(rowEl);
        }

        var sheetViewEl = new XElement(MainNs + "sheetView",
            new XAttribute("tabSelected", "1"),
            new XAttribute("workbookViewId", "0"),
            new XElement(MainNs + "pane",
                new XAttribute("ySplit", headerRowNum.ToString(CultureInfo.InvariantCulture)),
                new XAttribute("topLeftCell", "A6"),
                new XAttribute("activePane", "bottomLeft"),
                new XAttribute("state", "frozen")));

        var worksheetEl = new XElement(MainNs + "worksheet",
            new XAttribute(XNamespace.Xmlns + "r", RelNs.NamespaceName),
            new XElement(MainNs + "sheetViews", sheetViewEl),
            new XElement(MainNs + "sheetFormatPr", new XAttribute("defaultRowHeight", "20")),
            colsEl,
            sheetData);

        if (merges.Count > 0)
        {
            var mergeCellsEl = new XElement(MainNs + "mergeCells",
                new XAttribute("count", merges.Count.ToString(CultureInfo.InvariantCulture)));
            foreach (var mRef in merges)
                mergeCellsEl.Add(new XElement(MainNs + "mergeCell", new XAttribute("ref", mRef)));
            worksheetEl.Add(mergeCellsEl);
        }

        return new XDocument(new XDeclaration("1.0", "UTF-8", "yes"), worksheetEl);
    }
}

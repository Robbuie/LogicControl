using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace LogicControl.Core.Reports;

/// <summary>
/// Tables written as an Excel workbook (.xlsx), one sheet per table: a bold, frozen header row
/// with a filter on it, columns sized to what is in them, long text wrapped.
///
/// <para>No package: an .xlsx is a zip of a handful of XML parts, written here with
/// System.IO.Compression and XmlWriter. Text goes in as inline strings, which Excel never reads as
/// a formula, so the apostrophe <see cref="CsvTable"/> needs is not needed here. A cell that is a
/// plain whole number is written as a number, so a column of alarm numbers sorts as numbers.</para>
/// </summary>
public sealed class XlsxWorkbook
{
    private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    /// <summary>Wider than this and a column wraps instead of growing.</summary>
    private const int MaxWidth = 60;

    private readonly List<(string Name, CsvTable Table)> _sheets = [];

    public IReadOnlyList<string> SheetNames => _sheets.Select(s => s.Name).ToList();

    /// <summary>Adds <paramref name="table"/> as a sheet. The name is made legal for Excel and unique.</summary>
    public XlsxWorkbook Add(string name, CsvTable table)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(table);
        _sheets.Add((UniqueName(SheetName(name)), table));
        return this;
    }

    public void Save(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        using FileStream file = File.Create(path);
        Save(file);
    }

    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (_sheets.Count == 0)
        {
            throw new InvalidOperationException("A workbook needs at least one sheet.");
        }

        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        Part(zip, "[Content_Types].xml", ContentTypes);
        Part(zip, "_rels/.rels", w =>
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            Relationship(w, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "xl/workbook.xml");
            w.WriteEndElement();
        });
        Part(zip, "xl/workbook.xml", Workbook);
        Part(zip, "xl/_rels/workbook.xml.rels", w =>
        {
            w.WriteStartElement("Relationships", PackageRelNs);
            for (int i = 0; i < _sheets.Count; i++)
            {
                Relationship(w, $"rId{N(i + 1)}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet", $"worksheets/sheet{N(i + 1)}.xml");
            }

            Relationship(w, $"rId{N(_sheets.Count + 1)}", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles", "styles.xml");
            w.WriteEndElement();
        });
        Part(zip, "xl/styles.xml", Styles);
        for (int i = 0; i < _sheets.Count; i++)
        {
            CsvTable table = _sheets[i].Table;
            Part(zip, $"xl/worksheets/sheet{N(i + 1)}.xml", w => Sheet(w, table));
        }
    }

    // ------------------------------------------------------------------ parts

    private void ContentTypes(XmlWriter w)
    {
        const string ns = "http://schemas.openxmlformats.org/package/2006/content-types";
        w.WriteStartElement("Types", ns);
        Default(w, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        Default(w, "xml", "application/xml");
        Override(w, "/xl/workbook.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
        Override(w, "/xl/styles.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
        for (int i = 0; i < _sheets.Count; i++)
        {
            Override(w, $"/xl/worksheets/sheet{N(i + 1)}.xml", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
        }

        w.WriteEndElement();

        static void Default(XmlWriter w, string extension, string type)
        {
            w.WriteStartElement("Default", ns);
            w.WriteAttributeString("Extension", extension);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }

        static void Override(XmlWriter w, string part, string type)
        {
            w.WriteStartElement("Override", ns);
            w.WriteAttributeString("PartName", part);
            w.WriteAttributeString("ContentType", type);
            w.WriteEndElement();
        }
    }

    private void Workbook(XmlWriter w)
    {
        w.WriteStartElement("workbook", MainNs);
        w.WriteAttributeString("xmlns", "r", null, RelNs);
        w.WriteStartElement("sheets", MainNs);
        for (int i = 0; i < _sheets.Count; i++)
        {
            w.WriteStartElement("sheet", MainNs);
            w.WriteAttributeString("name", _sheets[i].Name);
            w.WriteAttributeString("sheetId", N(i + 1));
            w.WriteAttributeString("id", RelNs, $"rId{N(i + 1)}");
            w.WriteEndElement();
        }

        w.WriteEndElement();

        // A filter needs its range named _xlnm._FilterDatabase, hidden, for Excel to keep it.
        w.WriteStartElement("definedNames", MainNs);
        for (int i = 0; i < _sheets.Count; i++)
        {
            w.WriteStartElement("definedName", MainNs);
            w.WriteAttributeString("name", "_xlnm._FilterDatabase");
            w.WriteAttributeString("localSheetId", N(i));
            w.WriteAttributeString("hidden", "1");
            w.WriteString($"'{_sheets[i].Name.Replace("'", "''", StringComparison.Ordinal)}'!{AbsoluteRange(_sheets[i].Table)}");
            w.WriteEndElement();
        }

        w.WriteEndElement();
        w.WriteEndElement();
    }

    /// <summary>Style 0 plain, 1 header (bold, shaded, ruled), 2 wrapped and top-aligned, 3 top-aligned.</summary>
    private static void Styles(XmlWriter w)
    {
        w.WriteStartElement("styleSheet", MainNs);

        w.WriteStartElement("fonts", MainNs);
        w.WriteAttributeString("count", "2");
        Font(w, bold: false);
        Font(w, bold: true);
        w.WriteEndElement();

        w.WriteStartElement("fills", MainNs);
        w.WriteAttributeString("count", "3");
        Fill(w, "none", null);
        Fill(w, "gray125", null);
        Fill(w, "solid", "FFE7E6EF");
        w.WriteEndElement();

        w.WriteStartElement("borders", MainNs);
        w.WriteAttributeString("count", "2");
        w.WriteStartElement("border", MainNs);
        w.WriteEndElement();
        w.WriteStartElement("border", MainNs);
        w.WriteStartElement("bottom", MainNs);
        w.WriteAttributeString("style", "thin");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("cellStyleXfs", MainNs);
        w.WriteAttributeString("count", "1");
        Xf(w, font: 0, fill: 0, border: 0, wrap: false, top: false, inCellXfs: false);
        w.WriteEndElement();

        w.WriteStartElement("cellXfs", MainNs);
        w.WriteAttributeString("count", "4");
        Xf(w, font: 0, fill: 0, border: 0, wrap: false, top: false, inCellXfs: true);
        Xf(w, font: 1, fill: 2, border: 1, wrap: false, top: false, inCellXfs: true);
        Xf(w, font: 0, fill: 0, border: 0, wrap: true, top: true, inCellXfs: true);
        Xf(w, font: 0, fill: 0, border: 0, wrap: false, top: true, inCellXfs: true);
        w.WriteEndElement();

        w.WriteStartElement("cellStyles", MainNs);
        w.WriteAttributeString("count", "1");
        w.WriteStartElement("cellStyle", MainNs);
        w.WriteAttributeString("name", "Normal");
        w.WriteAttributeString("xfId", "0");
        w.WriteAttributeString("builtinId", "0");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteEndElement();

        static void Font(XmlWriter w, bool bold)
        {
            w.WriteStartElement("font", MainNs);
            if (bold)
            {
                w.WriteElementString("b", MainNs, null);
            }

            w.WriteStartElement("sz", MainNs);
            w.WriteAttributeString("val", "11");
            w.WriteEndElement();
            w.WriteStartElement("name", MainNs);
            w.WriteAttributeString("val", "Calibri");
            w.WriteEndElement();
            w.WriteEndElement();
        }

        static void Fill(XmlWriter w, string pattern, string? rgb)
        {
            w.WriteStartElement("fill", MainNs);
            w.WriteStartElement("patternFill", MainNs);
            w.WriteAttributeString("patternType", pattern);
            if (rgb is not null)
            {
                w.WriteStartElement("fgColor", MainNs);
                w.WriteAttributeString("rgb", rgb);
                w.WriteEndElement();
            }

            w.WriteEndElement();
            w.WriteEndElement();
        }

        static void Xf(XmlWriter w, int font, int fill, int border, bool wrap, bool top, bool inCellXfs)
        {
            w.WriteStartElement("xf", MainNs);
            w.WriteAttributeString("numFmtId", "0");
            w.WriteAttributeString("fontId", N(font));
            w.WriteAttributeString("fillId", N(fill));
            w.WriteAttributeString("borderId", N(border));
            if (inCellXfs)
            {
                w.WriteAttributeString("xfId", "0");
            }

            if (wrap || top)
            {
                w.WriteAttributeString("applyAlignment", "1");
                w.WriteStartElement("alignment", MainNs);
                if (top)
                {
                    w.WriteAttributeString("vertical", "top");
                }

                if (wrap)
                {
                    w.WriteAttributeString("wrapText", "1");
                }

                w.WriteEndElement();
            }

            w.WriteEndElement();
        }
    }

    private static void Sheet(XmlWriter w, CsvTable table)
    {
        int columns = table.Headers.Count;
        var widths = new double[columns];
        for (int c = 0; c < columns; c++)
        {
            int longest = Math.Max(table.Headers[c].Length + 2, table.Rows.Select(r => LongestLine(r[c])).DefaultIfEmpty(0).Max());
            widths[c] = Math.Clamp(longest + 2, 8, MaxWidth);
        }

        w.WriteStartElement("worksheet", MainNs);
        w.WriteAttributeString("xmlns", "r", null, RelNs);

        w.WriteStartElement("sheetViews", MainNs);
        w.WriteStartElement("sheetView", MainNs);
        w.WriteAttributeString("workbookViewId", "0");
        w.WriteStartElement("pane", MainNs);
        w.WriteAttributeString("ySplit", "1");
        w.WriteAttributeString("topLeftCell", "A2");
        w.WriteAttributeString("activePane", "bottomLeft");
        w.WriteAttributeString("state", "frozen");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("cols", MainNs);
        for (int c = 0; c < columns; c++)
        {
            w.WriteStartElement("col", MainNs);
            w.WriteAttributeString("min", N(c + 1));
            w.WriteAttributeString("max", N(c + 1));
            w.WriteAttributeString("width", widths[c].ToString("0.##", CultureInfo.InvariantCulture));
            w.WriteAttributeString("customWidth", "1");
            w.WriteEndElement();
        }

        w.WriteEndElement();

        w.WriteStartElement("sheetData", MainNs);
        Row(w, 1, table.Headers, style: _ => 1);
        for (int r = 0; r < table.Rows.Count; r++)
        {
            Row(w, r + 2, table.Rows[r], style: c => widths[c] >= MaxWidth ? 2 : 3);
        }

        w.WriteEndElement();

        w.WriteStartElement("autoFilter", MainNs);
        w.WriteAttributeString("ref", Range(table));
        w.WriteEndElement();

        w.WriteEndElement();
    }

    private static void Row(XmlWriter w, int row, IReadOnlyList<string> cells, Func<int, int> style)
    {
        w.WriteStartElement("row", MainNs);
        w.WriteAttributeString("r", N(row));
        for (int c = 0; c < cells.Count; c++)
        {
            string value = cells[c];
            int s = style(c);
            if (value.Length == 0 && s == 3)
            {
                continue;
            }

            w.WriteStartElement("c", MainNs);
            w.WriteAttributeString("r", Column(c) + N(row));
            if (s != 0)
            {
                w.WriteAttributeString("s", N(s));
            }

            if (row > 1 && IsWholeNumber(value))
            {
                w.WriteElementString("v", MainNs, value);
            }
            else
            {
                w.WriteAttributeString("t", "inlineStr");
                w.WriteStartElement("is", MainNs);
                w.WriteStartElement("t", MainNs);
                if (value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])))
                {
                    w.WriteAttributeString("xml", "space", null, "preserve");
                }

                w.WriteString(Legal(value));
                w.WriteEndElement();
                w.WriteEndElement();
            }

            w.WriteEndElement();
        }

        w.WriteEndElement();
    }

    // ------------------------------------------------------------------ helpers

    private static void Part(ZipArchive zip, string name, Action<XmlWriter> write)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using Stream s = entry.Open();
        using var w = XmlWriter.Create(s, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        w.WriteStartDocument(standalone: true);
        write(w);
        w.WriteEndDocument();
    }

    private static void Relationship(XmlWriter w, string id, string type, string target)
    {
        w.WriteStartElement("Relationship", PackageRelNs);
        w.WriteAttributeString("Id", id);
        w.WriteAttributeString("Type", type);
        w.WriteAttributeString("Target", target);
        w.WriteEndElement();
    }

    /// <summary>A whole number Excel holds exactly, without a leading zero that means something.</summary>
    internal static bool IsWholeNumber(string value) =>
        value.Length is > 0 and <= 15
        && (value == "0" || (value[0] != '0' && !(value.Length > 1 && value[0] == '-' && value[1] == '0')))
        && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);

    /// <summary>XML 1.0 cannot carry most control characters; a stray one would make Excel refuse the file.</summary>
    private static string Legal(string value) =>
        value.Any(ch => ch < 0x20 && ch is not ('\t' or '\n' or '\r'))
            ? new string(value.Where(ch => ch >= 0x20 || ch is '\t' or '\n' or '\r').ToArray())
            : value;

    private static int LongestLine(string value)
    {
        int longest = 0;
        foreach (string line in value.Split('\n'))
        {
            longest = Math.Max(longest, line.TrimEnd('\r').Length);
        }

        return longest;
    }

    private static string Range(CsvTable table) => $"A1:{Column(table.Headers.Count - 1)}{N(table.Rows.Count + 1)}";

    private static string AbsoluteRange(CsvTable table) => $"$A$1:${Column(table.Headers.Count - 1)}${N(table.Rows.Count + 1)}";

    /// <summary>0 -> A, 25 -> Z, 26 -> AA.</summary>
    internal static string Column(int index)
    {
        var sb = new StringBuilder();
        for (int n = index + 1; n > 0; n = (n - 1) / 26)
        {
            sb.Insert(0, (char)('A' + ((n - 1) % 26)));
        }

        return sb.ToString();
    }

    /// <summary>Excel's sheet name rules: 31 characters, none of <c>[]:*?/\</c>, not blank.</summary>
    internal static string SheetName(string name)
    {
        string clean = new(name.Select(ch => "[]:*?/\\".Contains(ch, StringComparison.Ordinal) ? '-' : ch).ToArray());
        clean = clean.Trim().Trim('\'');
        if (clean.Length == 0)
        {
            clean = "Sheet";
        }

        return clean.Length > 31 ? clean[..31] : clean;
    }

    private string UniqueName(string name)
    {
        string candidate = name;
        for (int i = 2; _sheets.Any(s => s.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)); i++)
        {
            string suffix = $" ({N(i)})";
            candidate = (name.Length + suffix.Length > 31 ? name[..(31 - suffix.Length)] : name) + suffix;
        }

        return candidate;
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);
}

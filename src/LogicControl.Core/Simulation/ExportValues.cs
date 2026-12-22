using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LogicControl.Core.Simulation;

/// <summary>
/// The values an export holds, to start a test from: what every tag had when the project was
/// exported, the defaults of the Add-Ons, and the shape of the modules' data.
///
/// <para>Kept apart from <see cref="Model.PlcProject"/> and read only when a test starts: it is most of the
/// bytes in a big export and nothing else in the app wants it. Read one tag at a time, so the file
/// is never in memory as a whole.</para>
/// </summary>
public sealed class ExportValues
{
    /// <summary>Tag values by qualified name; an Add-On's defaults by "Add-On.Parameter".</summary>
    public Dictionary<string, TagData> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A module's data by module name and tag suffix: ("Rack1", "I").</summary>
    public List<(string Module, string Suffix, TagData Data)> Modules { get; } = [];

    public static ExportValues Read(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Read(stream);
    }

    public static ExportValues Read(Stream stream)
    {
        var values = new ExportValues();
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreWhitespace = true,
        });

        string? owner = null;
        string? module = null;
        string input = "I", output = "O";
        reader.Read();
        while (!reader.EOF)
        {
            if (reader.NodeType == XmlNodeType.EndElement && reader.LocalName is "Program" or "AddOnInstructionDefinition")
            {
                owner = null;
            }

            if (reader.NodeType != XmlNodeType.Element)
            {
                reader.Read();
                continue;
            }

            switch (reader.LocalName)
            {
                case "Program" or "AddOnInstructionDefinition":
                    owner = reader.IsEmptyElement ? null : reader.GetAttribute("Name");
                    break;

                case "Module":
                    module = reader.GetAttribute("Name");
                    break;

                case "Connection":
                    input = reader.GetAttribute("InputTagSuffix") ?? "I";
                    output = reader.GetAttribute("OutputTagSuffix") ?? "O";
                    break;

                // ReadFrom leaves the reader on whatever follows the element.
                case "Tag" or "Parameter" or "LocalTag":
                    if (XNode.ReadFrom(reader) is XElement tag && (string?)tag.Attribute("Name") is { } name && TagData.In(tag) is { } data)
                    {
                        values.Tags[owner is null ? name : $"{owner}.{name}"] = data;
                    }

                    continue;

                case "InputTag" or "OutputTag" or "ConfigTag":
                    string suffix = reader.LocalName switch { "InputTag" => input, "OutputTag" => output, _ => "C" };
                    if (XNode.ReadFrom(reader) is XElement io && module is not null && TagData.In(io) is { } shape)
                    {
                        values.Modules.Add((module, suffix, shape));
                    }

                    continue;

                default:
                    break;
            }

            reader.Read();
        }

        return values;
    }
}

/// <summary>A value as an export writes it ("Decorated"): a single one, a structure's members or an array's elements.</summary>
public sealed class TagData
{
    public string? DataType { get; private init; }

    public string? Value { get; private init; }

    /// <summary>The characters of a string tag.</summary>
    public byte[]? Characters { get; private init; }

    /// <summary>For an array: its dimensions, "10" or "4,8".</summary>
    public string? Dimensions { get; private init; }

    public IReadOnlyList<(string Name, TagData Data)> Parts { get; private init; } = [];

    /// <summary>The data under a tag, or null when the export has none or in a form that says nothing here.</summary>
    internal static TagData? In(XElement tag)
    {
        foreach (XElement data in tag.Elements().Where(e => e.Name.LocalName is "Data" or "DefaultData"))
        {
            string? format = (string?)data.Attribute("Format");
            if (Is(format, "Decorated") && data.Elements().FirstOrDefault() is { } root)
            {
                return Of(root);
            }

            if (Is(format, "String"))
            {
                return new TagData { Characters = Decode(data.Value) };
            }
        }

        return null;

        static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    private static TagData Of(XElement e)
    {
        string? type = (string?)e.Attribute("DataType");
        switch (e.Name.LocalName)
        {
            case "Structure" or "StructureMember":
                return new TagData { DataType = type, Parts = [.. e.Elements().Select(m => ((string?)m.Attribute("Name") ?? string.Empty, Of(m)))] };

            case "Array" or "ArrayMember":
                return new TagData
                {
                    DataType = type,
                    Dimensions = (string?)e.Attribute("Dimensions"),
                    Parts = [.. e.Elements("Element").Select(x => ((string?)x.Attribute("Index") ?? string.Empty,
                        x.Element("Structure") is { } s ? Of(s) : new TagData { DataType = type, Value = (string?)x.Attribute("Value") }))],
                };

            default:
                // A string's DATA is written as its text rather than as elements.
                return e.Attribute("Value") is { } value
                    ? new TagData { DataType = type, Value = value.Value }
                    : new TagData { DataType = type, Characters = Decode(e.Value) };
        }
    }

    /// <summary>'It$'s$0D' as its characters: a dollar starts an escape.</summary>
    internal static byte[] Decode(string text)
    {
        string t = text.Trim('\r', '\n', '\t', ' ');
        if (t.Length >= 2 && t[0] == '\'' && t[^1] == '\'')
        {
            t = t[1..^1];
        }

        var bytes = new List<byte>(t.Length);
        for (int i = 0; i < t.Length; i++)
        {
            if (t[i] != '$' || i + 1 >= t.Length)
            {
                bytes.AddRange(Encoding.Latin1.GetBytes(t, i, 1));
                continue;
            }

            char c = char.ToUpperInvariant(t[++i]);
            if (i + 1 < t.Length && byte.TryParse(t.AsSpan(i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte code))
            {
                bytes.Add(code);
                i++;
            }
            else
            {
                bytes.Add(c switch { 'N' or 'L' => 10, 'R' => 13, 'T' => 9, 'P' => 12, _ => (byte)t[i] });
            }
        }

        return [.. bytes];
    }
}

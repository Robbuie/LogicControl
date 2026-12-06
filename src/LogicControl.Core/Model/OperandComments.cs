using System.Collections;

namespace LogicControl.Core.Model;

/// <summary>
/// The descriptions a tag carries for its parts - one per array element, bit or member, keyed by
/// the operand exactly as Studio 5000 exports it under <c>Comments</c>: <c>[2].1</c>, <c>.Run</c>,
/// <c>[0]</c>. Keys are case-insensitive, like every Logix name.
///
/// <para>Compared by value, so a <see cref="TagInfo"/> that carries them still equals the same tag
/// read again - the comparison and history code rely on tags comparing by value.</para>
/// </summary>
public sealed class OperandComments : IReadOnlyDictionary<string, string>, IEquatable<OperandComments>
{
    private readonly Dictionary<string, string> _items;

    public OperandComments(IEnumerable<KeyValuePair<string, string>> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string> item in items)
        {
            _items[item.Key] = item.Value;
        }
    }

    public static OperandComments Empty { get; } = new([]);

    public int Count => _items.Count;

    public IEnumerable<string> Keys => _items.Keys;

    public IEnumerable<string> Values => _items.Values;

    public string this[string key] => _items[key];

    public bool ContainsKey(string key) => _items.ContainsKey(key);

    public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) =>
        _items.TryGetValue(key, out value);

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public bool Equals(OperandComments? other) =>
        other is not null
        && other._items.Count == _items.Count
        && _items.All(kv => other._items.TryGetValue(kv.Key, out string? v) && string.Equals(v, kv.Value, StringComparison.Ordinal));

    public override bool Equals(object? obj) => Equals(obj as OperandComments);

    public override int GetHashCode() => _items.Count;
}

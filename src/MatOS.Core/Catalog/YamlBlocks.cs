using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Catalog;

/// <summary>
/// A compose file with every shared block written out. YamlDotNet gives an alias (<c>*name</c>) the very node of its anchor, so what is written into one service is in
/// all that share the block; and a merge key (<c>&lt;&lt;: *name</c>) is a key like any other to it, so a block that is added beside it hides the one the service takes
/// over. <see cref="Apps.ComposeRenderer"/> writes into the services, so each gets blocks of its own first. The text of a file without shared blocks stays the same, and
/// how much the aliases of one may repeat has its limit in <see cref="YamlText"/>.
/// </summary>
public static class YamlBlocks
{
    private const string MergeKey = "<<";

    private const string MergeTag = "tag:yaml.org,2002:merge";

    private const string TextTag = "tag:yaml.org,2002:str";

    /// <summary>
    /// Reads a compose file with its shared blocks written out: whoever looks for the image, the ports or the networks of a service finds those it takes over too. Null
    /// when the text is no mapping.
    /// </summary>
    public static YamlMappingNode? Load(string compose)
        => YamlText.Load(compose).Documents is [{ RootNode: YamlMappingNode root }, ..] ? WriteOut(root) : null;

    /// <summary>The same for a text read as plain values (<see cref="YamlText.Deserialize{T}"/>): the merge keys in <paramref name="node"/> resolved.</summary>
    public static object? Merged(object? node)
    {
        switch (node)
        {
            case IDictionary<object, object> map:
                var result = new Dictionary<object, object>();
                var taken = new List<IDictionary<object, object>>();
                foreach (var (key, value) in map)
                {
                    if (key is MergeKey && value is IDictionary<object, object> one)
                    {
                        taken.Add((IDictionary<object, object>)Merged(one)!);
                    }
                    else if (key is MergeKey && value is IList<object> several && several.All(v => v is IDictionary<object, object>))
                    {
                        taken.AddRange(several.Select(v => (IDictionary<object, object>)Merged(v)!));
                    }
                    else
                    {
                        result[key] = Merged(value)!;
                    }
                }

                foreach (var (key, value) in taken.SelectMany(source => source))
                {
                    result.TryAdd(key, value);
                }

                return result;

            case IList<object> list:
                return list.Select(v => Merged(v)!).ToList();

            default:
                return node;
        }
    }

    /// <summary>The file with a node of its own for every alias, without anchors, and with the merge keys of the <c>services</c> resolved as Docker Compose does.</summary>
    public static YamlMappingNode WriteOut(YamlMappingNode root)
    {
        var result = Empty(root);
        foreach (var (key, value) in root.Children)
        {
            Put(result, CopyKey(key, merge: false), Copy(value, merge: key is YamlScalarNode { Value: "services" }));
        }

        return result;
    }

    /// <summary>
    /// The text of a file whose blocks are written out. It has a limit of its own: each line of a repeated text gets the indentation of its place, so a few thousand short
    /// ones deep inside are a hundred megabytes, and what the aliases repeat (<see cref="YamlText"/>) does not count that.
    /// </summary>
    public static string Write(YamlStream stream, int sourceLength)
    {
        using var writer = new LimitedWriter((2 * sourceLength) + YamlText.MaxRepeatedCharacters);
        stream.Save(writer, assignAnchors: false);
        return writer.ToString();
    }

    private sealed class LimitedWriter(int most) : StringWriter(CultureInfo.InvariantCulture)
    {
        public override void Write(char value)
        {
            base.Write(value);
            Check();
        }

        public override void Write(string? value)
        {
            base.Write(value);
            Check();
        }

        public override void Write(char[] buffer, int index, int count)
        {
            base.Write(buffer, index, count);
            Check();
        }

        private void Check()
        {
            if (GetStringBuilder().Length > most)
            {
                throw new YamlException(string.Create(CultureInfo.InvariantCulture, $"With its aliases written out the file has more than {most:N0} characters."));
            }
        }
    }

    /// <summary>A key, as plain text: YamlDotNet takes <c>!!str image</c> for another key than <c>image</c>, Docker Compose for the same.</summary>
    private static YamlNode CopyKey(YamlNode key, bool merge)
        => key is YamlScalarNode { Tag: { IsEmpty: false } tag, Value: { } value } && tag == TextTag ? new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted } : Copy(key, merge);

    private static YamlNode Copy(YamlNode node, bool merge)
    {
        switch (node)
        {
            case YamlMappingNode map:
                return CopyMap(map, merge);

            case YamlSequenceNode sequence:
                var list = new YamlSequenceNode { Style = sequence.Style, Tag = sequence.Tag };
                foreach (var child in sequence.Children)
                {
                    var copy = Copy(child, merge);
                    list.Add(copy);
                    list.Style = Around(list.Style, copy);
                }

                return list;

            default:
                // A value is replaced, never written into: it can stand in several places. Without its anchor it is written out in each.
                node.Anchor = AnchorName.Empty;
                return node;
        }
    }

    private static YamlMappingNode CopyMap(YamlMappingNode map, bool merge)
    {
        var result = Empty(map);
        var taken = new List<YamlMappingNode>();
        foreach (var (key, value) in map.Children)
        {
            if (merge && IsMerge(key) && SourcesOf(value) is { } sources)
            {
                foreach (var source in sources)
                {
                    var copy = CopyMap(source, merge);
                    taken.Add(copy);
                    result.Style = Around(result.Style, copy);
                }
            }
            else
            {
                Put(result, CopyKey(key, merge), Copy(value, merge));
            }
        }

        // The mapping's own keys win over what it takes over, wherever the merge key stands, and the first of several blocks over the next.
        foreach (var (key, value) in taken.SelectMany(source => source.Children))
        {
            if (!result.Children.ContainsKey(key))
            {
                Put(result, key, value);
            }
        }

        return result;
    }

    private static void Put(YamlMappingNode map, YamlNode key, YamlNode value)
    {
        map.Children[key] = value;
        map.Style = Around(map.Style, value);
    }

    /// <summary>
    /// The style of a mapping that has <paramref name="inner"/> in it. YamlDotNet writes a key without a value (<c>data:</c>) as an empty text when it is in a line
    /// (<c>{ data: }</c>): a volume Docker Compose refuses, a variable that is empty instead of taken from outside. So what has one in it is written as a block, and so
    /// is what a shared block gets into (<c>{ environment: *env }</c>).
    /// </summary>
    private static MappingStyle Around(MappingStyle style, YamlNode inner) => NeedsBlock(inner) ? MappingStyle.Block : style;

    private static SequenceStyle Around(SequenceStyle style, YamlNode inner) => NeedsBlock(inner) ? SequenceStyle.Block : style;

    private static bool NeedsBlock(YamlNode node)
        => node is YamlMappingNode { Style: MappingStyle.Block } or YamlSequenceNode { Style: SequenceStyle.Block } or YamlScalarNode { Style: ScalarStyle.Plain, Value: null or "" };

    private static YamlMappingNode Empty(YamlMappingNode like) => new() { Style = like.Style, Tag = like.Tag };

    /// <summary>A plain <c>&lt;&lt;</c>; in quotes it is an ordinary key.</summary>
    private static bool IsMerge(YamlNode key)
        => key is YamlScalarNode { Value: MergeKey } scalar && (scalar.Tag.IsEmpty ? scalar.Style == ScalarStyle.Plain : scalar.Tag == MergeTag);

    /// <summary>The blocks a merge key names: a mapping or a list of mappings. Null for anything else, which stays as it is written: Docker Compose says what is wrong with it.</summary>
    private static IReadOnlyList<YamlMappingNode>? SourcesOf(YamlNode value) => value switch
    {
        YamlMappingNode map => [map],
        YamlSequenceNode list when list.Children.All(c => c is YamlMappingNode) => list.Children.Cast<YamlMappingNode>().ToList(),
        _ => null,
    };
}

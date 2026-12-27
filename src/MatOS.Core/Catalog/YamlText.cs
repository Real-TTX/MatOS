using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Catalog;

/// <summary>
/// Reads YAML that may be anyone's (an entry of an app source, a stack changed in the engine). Every YAML MatOS reads goes through here, so whatever is wrong with
/// a text is a <see cref="YamlException"/>, and no text costs more than its size:
/// <list type="bullet">
/// <item>An alias (<c>*name</c>) is a few characters that stand for a whole block. Aliases of blocks of aliases multiply: 500 bytes say ten million values. What the
/// aliases repeat is counted before anything is read, without repeating it, and has a limit.</item>
/// <item>An anchor that holds itself has no end; neither Docker Compose nor MatOS takes one.</item>
/// <item>A text nested more than 100 deep is refused, as YamlDotNet does it (with an <see cref="InvalidOperationException"/> no caller expects).</item>
/// </list>
/// </summary>
public static class YamlText
{
    /// <summary>How many values (a scalar, a list, a mapping) the aliases of one text may repeat. A large compose file with a shared block for all its services repeats a few thousand.</summary>
    public const int MaxRepeatedValues = 50_000;

    /// <summary>How many characters the aliases of one text may repeat.</summary>
    public const int MaxRepeatedCharacters = 4_000_000;

    /// <summary>YamlDotNet's own limit, for its nodes and its deserializer.</summary>
    private const int MaxDepth = 100;

    private const string TooDeep = "The YAML is nested too deeply.";

    /// <summary>Reads a text as nodes.</summary>
    public static YamlStream Load(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            using var reader = new StringReader(Checked(yaml));
            stream.Load(reader);
        }
        catch (InvalidOperationException ex)
        {
            throw new YamlException(TooDeep, ex);
        }

        return stream;
    }

    /// <summary>
    /// The text itself, when its aliases stay within the limits; else a <see cref="YamlException"/> that says what is wrong with them. For a deserializer:
    /// <c>Deserialize&lt;T&gt;(YamlText.Checked(yaml))</c>. A text that is not valid YAML is left to its reader.
    /// </summary>
    public static string Checked(string yaml)
    {
        // Without a star there is no alias.
        if (yaml.Contains('*') && ProblemOf(yaml) is { } problem)
        {
            throw new YamlException(problem);
        }

        return yaml;
    }

    /// <summary>
    /// Walks the events of the text once. <c>total</c> is the size of all that was read so far with every alias written out, so the size of a block is the total at its
    /// end less the total at its start, and an alias adds the size of its block. The aliases are refused at the first one over a limit, so no number grows beyond it.
    /// </summary>
    private static string? ProblemOf(string yaml)
    {
        var sizes = new Dictionary<string, Size>(StringComparer.Ordinal);
        var open = new Stack<(string? Anchor, Size Start)>();
        var total = default(Size);
        var repeated = default(Size);
        try
        {
            using var reader = new StringReader(yaml);
            var parser = new Parser(reader);
            while (parser.MoveNext())
            {
                switch (parser.Current)
                {
                    case DocumentStart:
                        sizes.Clear();
                        break;

                    case AnchorAlias alias:
                        var name = alias.Value.Value;
                        if (open.Any(block => block.Anchor == name))
                        {
                            return $"The anchor &{name} holds itself (*{name}).";
                        }

                        if (!sizes.TryGetValue(name, out var size))
                        {
                            return $"The alias *{name} has no anchor &{name} before it.";
                        }

                        total += size;
                        repeated += size;
                        if (repeated.Values > MaxRepeatedValues)
                        {
                            return string.Create(CultureInfo.InvariantCulture, $"Its aliases (*{name}) repeat more than {MaxRepeatedValues:N0} values.");
                        }

                        if (repeated.Characters > MaxRepeatedCharacters)
                        {
                            return string.Create(CultureInfo.InvariantCulture, $"Its aliases (*{name}) repeat more than {MaxRepeatedCharacters:N0} characters.");
                        }

                        break;

                    case Scalar scalar:
                        var one = new Size(1, scalar.Value.Length);
                        total += one;
                        Keep(scalar.Anchor, one);
                        break;

                    case MappingStart or SequenceStart:
                        var anchor = ((NodeEvent)parser.Current).Anchor;
                        open.Push((anchor.IsEmpty ? null : anchor.Value, total));
                        total += new Size(1, 0);
                        if (open.Count > MaxDepth)
                        {
                            return TooDeep;
                        }

                        break;

                    case MappingEnd or SequenceEnd:
                        var block = open.Pop();
                        Keep(block.Anchor is null ? AnchorName.Empty : new AnchorName(block.Anchor), total - block.Start);
                        break;
                }
            }
        }
        catch (YamlException)
        {
            // Not valid from here on: the reader says so in its own words, and reads no further either.
        }

        return null;

        // A name given twice counts with the larger block: the readers do not agree on which of the two an alias inside the second one means.
        void Keep(AnchorName anchor, Size size)
        {
            if (!anchor.IsEmpty)
            {
                sizes[anchor.Value] = sizes.TryGetValue(anchor.Value, out var before) ? Size.Larger(before, size) : size;
            }
        }
    }

    private readonly record struct Size(long Values, long Characters)
    {
        public static Size operator +(Size a, Size b) => new(a.Values + b.Values, a.Characters + b.Characters);

        public static Size operator -(Size a, Size b) => new(a.Values - b.Values, a.Characters - b.Characters);

        public static Size Larger(Size a, Size b) => new(Math.Max(a.Values, b.Values), Math.Max(a.Characters, b.Characters));
    }
}

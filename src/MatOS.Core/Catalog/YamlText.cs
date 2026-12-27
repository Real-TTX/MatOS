using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;

namespace MatOS.Core.Catalog;

/// <summary>
/// Reads YAML that may be anyone's (an entry of an app source, a stack changed in the engine). Every YAML MatOS reads goes through here, so whatever is wrong with
/// a text is a <see cref="YamlException"/> (YamlDotNet's parser throws others too), and no text costs more than its size:
/// <list type="bullet">
/// <item>An alias (<c>*name</c>) is a few characters that stand for a whole block. Aliases of blocks of aliases multiply: 500 bytes say ten million values. What the
/// aliases repeat is counted before anything is read, without repeating it, and has a limit.</item>
/// <item>An alias inside the block of its own anchor has no end; neither Docker Compose nor MatOS takes one. Refused too when the name was given again inside the block
/// (<c>&amp;a [&amp;a v, *a]</c>): that one has an end, but YamlDotNet writes it as <c>&amp;a [*a, *a]</c>, so the stack of such an entry would have none.</item>
/// <item>A text nested more than 100 deep is refused, wherever it is: YamlDotNet has that limit for what it reads, but none for a value it skips (an unknown key of an
/// entry), and each level there costs as much as all levels above it. The levels of an alias's block count too: written out they are there (<see cref="YamlBlocks"/>).</item>
/// <item>A key that is a list or a mapping (<c>? [a, b]</c>) is allowed a hundred times: YamlDotNet gives many different ones the same hash and then compares each with
/// each, which is seconds for a text of 400 KB. Docker Compose has no such key at all.</item>
/// </list>
/// </summary>
public static class YamlText
{
    /// <summary>How many values (a scalar, a list, a mapping) the aliases of one text may repeat. A large compose file with a shared block for all its services repeats a few thousand.</summary>
    public const int MaxRepeatedValues = 50_000;

    /// <summary>How many characters the aliases of one text may repeat.</summary>
    public const int MaxRepeatedCharacters = 4_000_000;

    /// <summary>How deep a text may be nested, what its aliases repeat included: YamlDotNet's own limit, for its nodes and its deserializer.</summary>
    public const int MaxDepth = 100;

    /// <summary>How many keys of one text may be a list or a mapping.</summary>
    public const int MaxBlockKeys = 100;

    /// <summary>Reads a text as nodes.</summary>
    public static YamlStream Load(string yaml) => Read(yaml, reader =>
    {
        var stream = new YamlStream();
        stream.Load(reader);
        return stream;
    });

    /// <summary>Reads a text with a deserializer.</summary>
    public static T Deserialize<T>(IDeserializer deserializer, string yaml) => Read(yaml, deserializer.Deserialize<T>);

    private static T Read<T>(string yaml, Func<TextReader, T> read)
    {
        if (ProblemOf(yaml) is { } problem)
        {
            throw new YamlException(problem);
        }

        try
        {
            using var reader = new StringReader(yaml);
            return read(reader);
        }
        catch (Exception ex) when (ex is not (YamlException or OutOfMemoryException))
        {
            // YamlDotNet's parser answers some broken texts with an InvalidOperationException or an ArgumentException (a value in a list that goes on further left than it
            // may, a tag that is no address). Its deserializer wraps most of them, its nodes none.
            throw new YamlException("This is not valid YAML.", ex);
        }
    }

    /// <summary>
    /// What is wrong with the text, or null (also for one that is not valid YAML: its reader says so). Walks its events once. <c>total</c> is the size of all that was read so far with every alias written out, so the size of a block is the total at its
    /// end less the total at its start, and an alias adds the size of its block. The aliases are refused at the first one over a limit, so no number grows beyond it.
    /// </summary>
    private static string? ProblemOf(string yaml)
    {
        var sizes = new Dictionary<string, Size>(StringComparer.Ordinal);
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var blocks = new HashSet<string>(StringComparer.Ordinal);
        var blockKeys = 0;
        var open = new Stack<Block>();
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
                        levels.Clear();
                        blocks.Clear();
                        break;

                    case AnchorAlias alias:
                        var name = alias.Value.Value;
                        if (open.Any(block => block.Anchor == name))
                        {
                            return $"The alias *{name} is inside the block of its own anchor &{name}.";
                        }

                        if (!sizes.TryGetValue(name, out var size))
                        {
                            return $"The alias *{name} has no anchor &{name} before it.";
                        }

                        if (StartsKey() && blocks.Contains(name) && ++blockKeys > MaxBlockKeys)
                        {
                            return TooManyBlockKeys;
                        }

                        Nested(levels.GetValueOrDefault(name));
                        if (open.Count + levels.GetValueOrDefault(name) > MaxDepth)
                        {
                            return TooDeep;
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
                        StartsKey();
                        var one = new Size(1, scalar.Value.Length);
                        total += one;
                        Keep(scalar.Anchor, one);
                        break;

                    case MappingStart or SequenceStart:
                        if (StartsKey() && ++blockKeys > MaxBlockKeys)
                        {
                            return TooManyBlockKeys;
                        }

                        var anchor = ((NodeEvent)parser.Current).Anchor;
                        open.Push(new Block(anchor.IsEmpty ? null : anchor.Value, total, parser.Current is MappingStart));
                        total += new Size(1, 0);
                        if (open.Count > MaxDepth)
                        {
                            return TooDeep;
                        }

                        break;

                    case MappingEnd or SequenceEnd:
                        var block = open.Pop();
                        Nested(block.Levels);
                        if (block.Anchor is not null)
                        {
                            levels[block.Anchor] = Math.Max(block.Levels, levels.GetValueOrDefault(block.Anchor));
                            blocks.Add(block.Anchor);
                            Keep(new AnchorName(block.Anchor), total - block.Start);
                        }

                        break;
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Not valid from here on: the reader says so in its own words, and reads no further either.
        }

        return null;

        // Whether the node that begins here is a key of the mapping it is in: every other node of a mapping is one, the first one first.
        bool StartsKey()
        {
            if (!open.TryPeek(out var around) || !around.IsMapping)
            {
                return false;
            }

            around.KeyIsNext = !around.KeyIsNext;
            return !around.KeyIsNext;
        }

        // The block that is open has one of so many levels in it.
        void Nested(int inner)
        {
            if (open.TryPeek(out var around))
            {
                around.Levels = Math.Max(around.Levels, inner + 1);
            }
        }

        // A name given twice counts with the larger block: the readers do not agree on which of the two an alias after the second one means.
        void Keep(AnchorName anchor, Size size)
        {
            if (!anchor.IsEmpty)
            {
                sizes[anchor.Value] = sizes.TryGetValue(anchor.Value, out var before) ? Size.Larger(before, size) : size;
            }
        }
    }

    private static readonly string TooDeep = $"The YAML is nested too deeply (more than {MaxDepth} levels).";

    private static readonly string TooManyBlockKeys = $"More than {MaxBlockKeys} of its keys are a list or a mapping.";

    /// <summary>A list or a mapping the walk is in: its anchor, what was read before it, how many levels it has so far, and for a mapping whether its next node is a key.</summary>
    private sealed class Block(string? anchor, Size start, bool isMapping)
    {
        public string? Anchor { get; } = anchor;

        public Size Start { get; } = start;

        public bool IsMapping { get; } = isMapping;

        public int Levels { get; set; } = 1;

        public bool KeyIsNext { get; set; } = isMapping;
    }

    private readonly record struct Size(long Values, long Characters)
    {
        public static Size operator +(Size a, Size b) => new(a.Values + b.Values, a.Characters + b.Characters);

        public static Size operator -(Size a, Size b) => new(a.Values - b.Values, a.Characters - b.Characters);

        public static Size Larger(Size a, Size b) => new(Math.Max(a.Values, b.Values), Math.Max(a.Characters, b.Characters));
    }
}

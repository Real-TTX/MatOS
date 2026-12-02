using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatOS.Core.Entities;

namespace MatOS.Core.Builder;

/// <summary>What a message of the conversation is.</summary>
public enum BuilderMessageKind
{
    /// <summary>The person asks something (no version is built).</summary>
    Ask = 0,

    /// <summary>The AI answers a question.</summary>
    Reply = 1,

    /// <summary>The person describes a new app and asks for a plan first.</summary>
    Describe = 2,

    /// <summary>The AI's plan of a new app, with its questions.</summary>
    Plan = 3,
}

/// <summary>Where an answer of the AI is.</summary>
public enum BuilderMessageState
{
    Waiting = 0,
    Writing = 1,
    Done = 2,
    Failed = 3,
}

/// <summary>A question of the AI with the answers it suggests (the person may also answer in their words).</summary>
public sealed record BuilderQuestion(string Text, IReadOnlyList<string> Options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string? ToJson(IReadOnlyList<BuilderQuestion> questions) => questions.Count == 0 ? null : JsonSerializer.Serialize(questions, Json);

    public static IReadOnlyList<BuilderQuestion> FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<BuilderQuestion>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static string? ListToJson(IReadOnlyList<string> list) => list.Count == 0 ? null : JsonSerializer.Serialize(list, Json);

    public static IReadOnlyList<string> ListFromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

/// <summary>An answer of the AI that is talk, not a version, read: its text, its questions and the changes it suggests.</summary>
public sealed record BuilderReply(string Text, IReadOnlyList<BuilderQuestion> Questions, IReadOnlyList<string> Suggestions);

/// <summary>
/// Reads an answer of the AI in the format of <c>Instructions/reply.md</c>:
/// <code>
/// &lt;&lt;&lt;REPLY
/// the answer, in plain text
/// REPLY&gt;&gt;&gt;
/// &lt;&lt;&lt;QUESTION What should a recipe have?
/// - Ingredients and steps
/// - A photo and the cooking time too
/// QUESTION&gt;&gt;&gt;
/// &lt;&lt;&lt;SUGGEST Add a search by tag&gt;&gt;&gt;
/// </code>
/// A model that ignores the format still gets heard: without a REPLY block, the text outside the blocks is the answer.
/// </summary>
public static class BuilderReplies
{
    public const string ReplyStart = "<<<REPLY";
    public const string ReplyEnd = "REPLY>>>";
    public const string QuestionStart = "<<<QUESTION";
    public const string QuestionEnd = "QUESTION>>>";
    public const string SuggestStart = "<<<SUGGEST";
    public const string BlockEnd = ">>>";

    public const int MaxQuestions = 6;
    public const int MaxOptions = 5;
    public const int MaxSuggestions = 4;
    public const int MaxText = 20000;

    public static BuilderReply Parse(string? text)
    {
        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var reply = new StringBuilder();
        var outside = new StringBuilder();
        var questions = new List<BuilderQuestion>();
        var suggestions = new List<string>();
        var hadReply = false;

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed == ReplyStart)
            {
                hadReply = true;
                for (i++; i < lines.Length && lines[i].Trim() != ReplyEnd; i++)
                {
                    reply.Append(lines[i]).Append('\n');
                }

                continue;
            }

            if (trimmed.StartsWith(QuestionStart, StringComparison.Ordinal))
            {
                var question = OneLine(trimmed[QuestionStart.Length..], 300);
                var options = new List<string>();
                for (i++; i < lines.Length && lines[i].Trim() != QuestionEnd; i++)
                {
                    var option = lines[i].Trim();
                    if (option.StartsWith("- ", StringComparison.Ordinal) || option.StartsWith("* ", StringComparison.Ordinal))
                    {
                        option = OneLine(option[2..], 200);
                        if (option.Length > 0 && options.Count < MaxOptions && !options.Contains(option))
                        {
                            options.Add(option);
                        }
                    }
                    else if (question.Length == 0 && option.Length > 0)
                    {
                        question = OneLine(option, 300);
                    }
                }

                if (question.Length > 0 && questions.Count < MaxQuestions)
                {
                    questions.Add(new BuilderQuestion(question, options));
                }

                continue;
            }

            if (trimmed.StartsWith(SuggestStart, StringComparison.Ordinal) && trimmed.EndsWith(BlockEnd, StringComparison.Ordinal))
            {
                var suggestion = OneLine(trimmed[SuggestStart.Length..^BlockEnd.Length], 300);
                if (suggestion.Length >= 3 && suggestions.Count < MaxSuggestions && !suggestions.Contains(suggestion))
                {
                    suggestions.Add(suggestion);
                }

                continue;
            }

            outside.Append(lines[i]).Append('\n');
        }

        var answer = (hadReply ? reply : outside).ToString().Trim();
        if (answer.Length > MaxText)
        {
            answer = answer[..MaxText];
        }

        return new BuilderReply(answer, questions, suggestions);
    }

    /// <summary>The answers of the person to the questions of a plan, as the AI reads them (a question without an answer is left to the AI).</summary>
    public static string Answers(IReadOnlyList<BuilderQuestion> questions, IReadOnlyList<string?> answers)
    {
        var text = new StringBuilder();
        for (var i = 0; i < questions.Count; i++)
        {
            var answer = i < answers.Count ? answers[i]?.Trim() : null;
            text.Append("- ").Append(questions[i].Text).Append(' ')
                .Append(string.IsNullOrEmpty(answer) ? "(no answer: choose what fits best)" : "→ " + OneLine(answer, 1000)).Append('\n');
        }

        return text.ToString();
    }

    private static string OneLine(string value, int max)
    {
        var text = string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length > max ? text[..max].TrimEnd() : text;
    }
}

/// <summary>A block of an answer as the page shows it: a paragraph, a list, or code.</summary>
public sealed record ReplyBlock(string Kind, IReadOnlyList<string> Lines)
{
    public const string Paragraph = "p";
    public const string List = "list";
    public const string Code = "code";
}

/// <summary>
/// The text of an answer cut into what the page shows (without Markdown: the page writes every line encoded): paragraphs by empty lines, lines that start with
/// <c>- </c> as a list, a fence of three backticks as code.
/// </summary>
public static class ReplyText
{
    public static IReadOnlyList<ReplyBlock> Blocks(string? text)
    {
        var blocks = new List<ReplyBlock>();
        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var current = new List<string>();
        var kind = ReplyBlock.Paragraph;

        void Flush()
        {
            if (current.Count > 0)
            {
                blocks.Add(new ReplyBlock(kind, current.ToList()));
            }

            current.Clear();
            kind = ReplyBlock.Paragraph;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                Flush();
                kind = ReplyBlock.Code;
                for (i++; i < lines.Length && !lines[i].Trim().StartsWith("```", StringComparison.Ordinal); i++)
                {
                    current.Add(lines[i]);
                }

                Flush();
                continue;
            }

            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            var item = trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal);
            if (item && kind != ReplyBlock.List)
            {
                Flush();
                kind = ReplyBlock.List;
            }
            else if (!item && kind == ReplyBlock.List)
            {
                Flush();
            }

            current.Add(item ? trimmed[2..].Trim() : trimmed);
        }

        Flush();
        return blocks;
    }

    /// <summary>A line cut where it has <c>`code`</c>: the even parts are text, the odd ones code.</summary>
    public static IReadOnlyList<string> Inline(string line) => line.Split('`');
}

/// <summary>One step of the conversation as the page shows it: a message, or a version (its prompt by the person, its summary by the AI).</summary>
public sealed record ConversationItem(DateTime At, BuiltMessage? Message, BuiltVersion? Version);

/// <summary>The conversation of an app (pure): the messages and the versions in the order of their time, and the part of it the AI is given again.</summary>
public static class BuilderConversation
{
    /// <summary>How much of the conversation goes back to the AI with a new request (the newest first, older ones left out).</summary>
    public const int MaxHistory = 6000;

    public static IReadOnlyList<ConversationItem> Timeline(IEnumerable<BuiltVersion> versions, IEnumerable<BuiltMessage> messages)
        => versions.Select(v => new ConversationItem(v.CreateDate, null, v))
            .Concat(messages.Select(m => new ConversationItem(m.CreateDate, m, null)))
            .OrderBy(i => i.At)
            .ThenBy(i => i.Version?.Number ?? 0)
            .ThenBy(i => i.Message?.Id ?? 0)
            .ToList();

    /// <summary>
    /// The conversation so far as the AI reads it with a new request: what the person asked and what came of it, newest last, at most <see cref="MaxHistory"/>
    /// characters (the oldest are left out). Empty when there is nothing before.
    /// </summary>
    public static string History(IEnumerable<BuiltVersion> versions, IEnumerable<BuiltMessage> messages, int? beforeVersion = null, long? beforeMessage = null)
    {
        var lines = new List<string>();
        foreach (var item in Timeline(versions, messages))
        {
            if ((beforeVersion is { } bv && item.Version?.Number >= bv) || (beforeMessage is { } bm && item.Message?.Id >= bm))
            {
                continue;
            }

            if (item.Version is { } v)
            {
                var outcome = v.State switch
                {
                    BuildState.Built => $"→ version {v.Number} was built" + (string.IsNullOrWhiteSpace(v.Summary) ? "." : ": " + v.Summary.Trim()),
                    BuildState.Failed => $"→ version {v.Number} failed" + (string.IsNullOrWhiteSpace(v.Error) ? "." : ": " + v.Error.Trim()),
                    _ => $"→ version {v.Number} is being written.",
                };
                lines.Add($"The person asked for a change: {Short(v.Prompt, 1200)}\n{Short(outcome, 800)}");
            }
            else if (item.Message is { } m && m.State == BuilderMessageState.Done && m.Text.Length > 0)
            {
                lines.Add(m.Kind switch
                {
                    BuilderMessageKind.Ask => "The person asked: " + Short(m.Text, 1200),
                    BuilderMessageKind.Describe => "The person described the app: " + Short(m.Text, 1600),
                    BuilderMessageKind.Plan => "You answered with a plan: " + Short(m.Text, 1600),
                    _ => "You answered: " + Short(m.Text, 1200),
                });
            }
        }

        var kept = new List<string>();
        var length = 0;
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (length + lines[i].Length > MaxHistory)
            {
                break;
            }

            kept.Insert(0, lines[i]);
            length += lines[i].Length + 2;
        }

        return string.Join("\n\n", kept);
    }

    private static string Short(string text, int max)
    {
        var t = text.Trim();
        return t.Length <= max ? t : t[..max] + " …";
    }
}

/// <summary>A file the AI is writing, as the live view of a version shows it.</summary>
public sealed record LiveFile(string Path, int Lines, bool Done);

/// <summary>What the page shows of an answer the AI is writing now (<see cref="BuilderStream.View"/>): the words of a reply, or the summary and the files of a version.</summary>
public sealed record LiveText(string Reply, string Summary, IReadOnlyList<LiveFile> Files);

/// <summary>Reads an answer while it is written (pure): enough of it for the page to show the AI at work.</summary>
public static partial class BuilderStream
{
    public static LiveText View(string? text)
    {
        var all = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        var files = new List<LiveFile>();
        string? path = null;
        var count = 0;
        var reply = new StringBuilder();
        var inReply = false;
        var sawReply = false;
        var lines = all.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            var last = i == lines.Length - 1;
            if (path is not null)
            {
                if (trimmed == BuilderOutput.FileEnd)
                {
                    files.Add(new LiveFile(path, count, true));
                    path = null;
                }
                else
                {
                    count++;
                }

                continue;
            }

            if (trimmed.StartsWith(BuilderOutput.FileStart, StringComparison.Ordinal) && !last)
            {
                path = trimmed[BuilderOutput.FileStart.Length..].Trim();
                count = 0;
                continue;
            }

            if (trimmed == BuilderReplies.ReplyStart)
            {
                inReply = true;
                sawReply = true;
                continue;
            }

            if (trimmed == BuilderReplies.ReplyEnd)
            {
                inReply = false;
                continue;
            }

            if (inReply && !(last && trimmed.StartsWith('<')))
            {
                reply.Append(lines[i]).Append('\n');
            }
        }

        if (path is not null)
        {
            files.Add(new LiveFile(path, count, false));
        }

        // A model that ignores the format: its words as they come, without what looks like a block.
        if (!sawReply && files.Count == 0 && !all.Contains(BuilderOutput.ManifestStart, StringComparison.Ordinal))
        {
            foreach (var line in lines.Where(l => !l.TrimStart().StartsWith("<<<", StringComparison.Ordinal)))
            {
                reply.Append(line).Append('\n');
            }
        }

        var summary = Summary().Match(all) is { Success: true } m ? Unescape(m.Groups[1].Value) : string.Empty;
        return new LiveText(reply.ToString().Trim(), summary, files);
    }

    private static string Unescape(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string>("\"" + json + "\"") ?? string.Empty;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    [GeneratedRegex("\"summary\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"")]
    private static partial Regex Summary();
}

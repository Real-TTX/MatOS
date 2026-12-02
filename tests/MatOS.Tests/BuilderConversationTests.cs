using System.Text.RegularExpressions;
using MatOS.Core.Builder;
using MatOS.Core.Catalog;
using MatOS.Core.Entities;

namespace MatOS.Tests;

/// <summary>
/// The App Builder reworked (docs/ARCHITECTURE.md "The App Builder"): the conversation (the answers read, the timeline, what goes back to the AI), the live view, what
/// a manifest may ask for (options, volumes, companions, the health path) and the entry that follows, the smoke test's rules, the settings, the templates.
/// </summary>
public class BuilderConversationTests
{
    // ------------------------------------------------------------------ the answers in words

    [Fact]
    public void Reply_ReadsTheAnswerTheQuestionsAndTheSuggestions()
    {
        var reply = BuilderReplies.Parse("""
            Sure.
            <<<REPLY
            The list starts empty because nothing is saved yet.

            - Add a recipe
            - Then it shows
            REPLY>>>
            <<<QUESTION What should a recipe have?
            - Ingredients and steps
            - A photo too
            QUESTION>>>
            <<<SUGGEST Add a search by tag>>>
            <<<SUGGEST Add a search by tag>>>
            """);

        Assert.StartsWith("The list starts empty", reply.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("Sure.", reply.Text, StringComparison.Ordinal);
        var question = Assert.Single(reply.Questions);
        Assert.Equal("What should a recipe have?", question.Text);
        Assert.Equal(["Ingredients and steps", "A photo too"], question.Options);
        Assert.Equal(["Add a search by tag"], reply.Suggestions);
    }

    [Fact]
    public void Reply_AModelThatIgnoresTheFormatIsStillHeard()
    {
        var reply = BuilderReplies.Parse("It is in Pages/Index.cshtml.\n<<<SUGGEST Make it bigger>>>");
        Assert.Equal("It is in Pages/Index.cshtml.", reply.Text);
        Assert.Equal(["Make it bigger"], reply.Suggestions);
        Assert.Empty(reply.Questions);
    }

    [Fact]
    public void Reply_KeepsWithinItsLimits()
    {
        var questions = string.Concat(Enumerable.Range(1, 9).Select(i => $"<<<QUESTION Q{i}?\n- a\n- b\n- c\n- d\n- e\n- f\nQUESTION>>>\n"));
        var reply = BuilderReplies.Parse("<<<REPLY\nok\nREPLY>>>\n" + questions);
        Assert.Equal(BuilderReplies.MaxQuestions, reply.Questions.Count);
        Assert.All(reply.Questions, q => Assert.Equal(BuilderReplies.MaxOptions, q.Options.Count));
    }

    [Fact]
    public void Reply_TheAnswersOfThePersonGoBackWithTheirQuestions()
    {
        var text = BuilderReplies.Answers([new BuilderQuestion("Who uses it?", ["Me", "The family"]), new BuilderQuestion("Photos?", [])], ["The family", null]);
        Assert.Contains("- Who uses it? → The family", text, StringComparison.Ordinal);
        Assert.Contains("- Photos? (no answer: choose what fits best)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ReplyText_CutsParagraphsListsAndCode()
    {
        var blocks = ReplyText.Blocks("One\ntwo\n\n- a\n- b\nafter\n```\ncode()\n```");
        Assert.Equal([ReplyBlock.Paragraph, ReplyBlock.List, ReplyBlock.Paragraph, ReplyBlock.Code], blocks.Select(b => b.Kind));
        Assert.Equal(["One", "two"], blocks[0].Lines);
        Assert.Equal(["a", "b"], blocks[1].Lines);
        Assert.Equal(["code()"], blocks[3].Lines);
        Assert.Equal(["Use ", "x", " here"], ReplyText.Inline("Use `x` here"));
    }

    [Fact]
    public void Questions_AndSuggestions_AreKeptAsJson()
    {
        var questions = new List<BuilderQuestion> { new("Q?", ["a", "b"]) };
        Assert.Equal(questions[0].Options, BuilderQuestion.FromJson(BuilderQuestion.ToJson(questions)).Single().Options);
        Assert.Null(BuilderQuestion.ToJson([]));
        Assert.Empty(BuilderQuestion.FromJson("not json"));
        Assert.Equal(["x"], BuilderQuestion.ListFromJson(BuilderQuestion.ListToJson(["x"])));
    }

    // ------------------------------------------------------------------ the conversation

    private static BuiltVersion Version(int number, BuildState state, int minute, string prompt = "p", string? summary = null)
        => new() { Number = number, State = state, Prompt = prompt, Summary = summary, CreateDate = new DateTime(2026, 12, 1, 10, minute, 0, DateTimeKind.Utc) };

    private static BuiltMessage Message(long id, BuilderMessageKind kind, int minute, string text, BuilderMessageState state = BuilderMessageState.Done)
        => new() { Id = id, Kind = kind, Text = text, State = state, CreateDate = new DateTime(2026, 12, 1, 10, minute, 0, DateTimeKind.Utc) };

    [Fact]
    public void Conversation_PutsMessagesAndVersionsInTheOrderOfTheirTime()
    {
        var timeline = BuilderConversation.Timeline(
            [Version(1, BuildState.Built, 5), Version(2, BuildState.Failed, 20)],
            [Message(1, BuilderMessageKind.Describe, 1, "d"), Message(2, BuilderMessageKind.Plan, 2, "plan"), Message(3, BuilderMessageKind.Ask, 10, "why?"), Message(4, BuilderMessageKind.Reply, 10, "because")]);

        Assert.Equal(["m1", "m2", "v1", "m3", "m4", "v2"], timeline.Select(i => i.Version is { } v ? $"v{v.Number}" : $"m{i.Message!.Id}"));
    }

    [Fact]
    public void Conversation_TheHistoryTellsTheAiWhatCameBefore()
    {
        var versions = new[] { Version(1, BuildState.Built, 5, "a recipe box", "Built a list."), Version(2, BuildState.Failed, 20, "add tags"), Version(3, BuildState.Writing, 30, "add photos") };
        versions[1].Error = "The image could not be built.";
        var messages = new[] { Message(1, BuilderMessageKind.Ask, 10, "why is it empty?"), Message(2, BuilderMessageKind.Reply, 11, "nothing saved yet"), Message(3, BuilderMessageKind.Reply, 12, "x", BuilderMessageState.Failed) };

        var history = BuilderConversation.History(versions, messages, beforeVersion: 3);

        Assert.Contains("The person asked for a change: a recipe box\n→ version 1 was built: Built a list.", history, StringComparison.Ordinal);
        Assert.Contains("The person asked: why is it empty?", history, StringComparison.Ordinal);
        Assert.Contains("You answered: nothing saved yet", history, StringComparison.Ordinal);
        Assert.Contains("→ version 2 failed: The image could not be built.", history, StringComparison.Ordinal);
        Assert.DoesNotContain("add photos", history, StringComparison.Ordinal);
        Assert.DoesNotContain("You answered: x", history, StringComparison.Ordinal);
        Assert.True(history.IndexOf("version 1", StringComparison.Ordinal) < history.IndexOf("why is it empty", StringComparison.Ordinal));
    }

    [Fact]
    public void Conversation_TheHistoryKeepsTheNewestWhenItIsLong()
    {
        var versions = Enumerable.Range(1, 40).Select(n => Version(n, BuildState.Built, n, $"change {n} " + new string('x', 400))).ToList();
        var history = BuilderConversation.History(versions, []);
        Assert.True(history.Length <= BuilderConversation.MaxHistory);
        Assert.Contains("change 40 ", history, StringComparison.Ordinal);
        Assert.DoesNotContain("change 1 ", history, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ live

    [Fact]
    public void Stream_ShowsTheFilesAsTheyAreWrittenAndTheSummary()
    {
        var view = BuilderStream.View("<<<MANIFEST\n{\"name\":\"X\",\"summary\":\"Built \\\"X\\\": a list.\"\nMANIFEST>>>\n<<<FILE Dockerfile\nFROM a\nRUN b\nFILE>>>\n<<<FILE src/Program.cs\nusing System;\nclass");

        Assert.Equal("Built \"X\": a list.", view.Summary);
        Assert.Equal([new LiveFile("Dockerfile", 2, true), new LiveFile("src/Program.cs", 2, false)], view.Files);
        Assert.Equal(string.Empty, view.Reply);
    }

    [Fact]
    public void Stream_ShowsTheWordsOfAReplyWithoutItsBlocks()
    {
        Assert.Equal("Hello there,\nit is", BuilderStream.View("<<<REPLY\nHello there,\nit is\n<<<QUE").Reply);
        Assert.Equal("The words of a model without the format", BuilderStream.View("The words of a model without the format").Reply);
        Assert.Equal(string.Empty, BuilderStream.View("<<<FILE a").Reply);
    }

    [Fact]
    public void Live_StopsWhatRunsAndForgetsWhatEnded()
    {
        var live = new BuilderLive();
        Assert.False(live.Stop(7));
        live.Queued(7, 42);
        var work = live.Start(7, 3, null, CancellationToken.None);
        Assert.Null(live.TakeQueued(7));
        work.Append("abc");
        Assert.Equal(3, work.Length);
        work.NewAttempt(1);
        Assert.Equal(string.Empty, work.Text);
        Assert.True(live.Stop(7));
        Assert.True(work.Token.IsCancellationRequested);
        Assert.True(work.StopRequested);
        live.End(7, work);
        Assert.Null(live.Get(7));
    }

    // ------------------------------------------------------------------ what a manifest may ask for

    private static BuilderManifest Manifest(string extras)
    {
        var answer = BuilderOutput.Parse("<<<MANIFEST\n{\"name\":\"Box\",\"stack\":\"node\",\"port\":8080,\"dataPath\":\"/data\"," + extras + "}\nMANIFEST>>>");
        return answer.Manifest!;
    }

    [Fact]
    public void Manifest_OptionsKeepTheirOwnKeysOnly()
    {
        var m = Manifest("""
            "options":[{"key":"GREETING","label":"Greeting","default":"Hi"},{"key":"TZ"},{"key":"MAT_API_KEY"},{"key":"lower"},{"key":"POSTGRES_HOST"},
            {"key":"TOKEN","type":"password","default":"secret","required":true},{"key":"LIMIT","type":"int","default":"it's"},{"key":"GREETING"}]
            """);

        Assert.Equal(["GREETING", "TOKEN", "LIMIT"], m.OptionList.Select(o => o.Key));
        Assert.Equal("Hi", m.OptionList[0].Default);
        var token = m.OptionList[1];
        Assert.True(token.IsSecret);
        Assert.Null(token.Default);
        Assert.False(token.Required);
        Assert.Equal("number", m.OptionList[2].Type);
        Assert.Null(m.OptionList[2].Default);
    }

    [Fact]
    public void Manifest_ANumberHasAWholeNumberAsItsDefault_AndRequiredIsAskedAtTheInstallOnly()
    {
        var m = Manifest("""
            "options":[{"key":"LIMIT","type":"number","default":"3.5"},{"key":"PAGE","type":"number","default":"25"},{"key":"CITY","required":true}]
            """);
        Assert.Null(m.OptionList[0].Default);
        Assert.Equal("25", m.OptionList[1].Default);
        Assert.True(m.OptionList[2].Required);

        var entry = BuiltEntry.Render(new BuiltEntryInput("box", m, BuilderSwitches.None, BuiltEntry.ImageOf("box", 1), "matos-box-source", 1));
        Assert.DoesNotContain("required:", entry, StringComparison.Ordinal);
        Assert.False(CatalogParser.Parse(entry, "test").Variables.Single(v => v.Key == "CITY").Required);
    }

    [Fact]
    public void Manifest_VolumesStayOutOfTheDataTheSourceAndTheSystem()
    {
        var m = Manifest("""
            "volumes":[{"name":"uploads","path":"/uploads","label":"Uploads"},{"name":"inner","path":"/data/x"},{"name":"src","path":"/source"},
            {"name":"etc","path":"/etc/app"},{"name":"data","path":"/other"},{"name":"postgres","path":"/pg"},{"name":"Bad Name","path":"/b"},{"name":"over","path":"/uploads/y"}]
            """);

        var volume = Assert.Single(m.VolumeList);
        Assert.Equal(("uploads", "/uploads", "Uploads"), (volume.Name, volume.Path, volume.Label));
    }

    [Fact]
    public void Manifest_CompanionsComeFromTheListOnly()
    {
        var m = Manifest("\"companions\":[\"PostgreSQL\",\"redis\",\"mysql\",\"postgres\"],\"healthPath\":\"/health/../x\"");
        Assert.Equal([BuilderCompanions.Postgres, BuilderCompanions.Redis], m.CompanionList);
        Assert.Equal(BuilderManifest.DefaultHealthPath, m.HealthPath);
        Assert.Equal("/api/ok", Manifest("\"healthPath\":\"/api/ok\",\"options\":null,\"volumes\":null,\"companions\":null").HealthPath);
    }

    [Fact]
    public void Manifest_AnOldOneWithoutTheNewFieldsStillReads()
    {
        var m = BuilderManifest.FromJson("""{"name":"Old","port":8080,"dataPath":"/data"}""")!;
        Assert.Empty(m.OptionList);
        Assert.Equal(string.Empty, m.HealthPath);
        Assert.DoesNotContain("optionList", m.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ the entry with them

    private static BuiltEntryInput Rich()
    {
        var m = new BuilderManifest
        {
            Name = "Box", Tagline = "t", Description = "d", Category = "Productivity", Port = 8080, DataPath = "/data", Stack = "node",
            Options = [new BuilderOption { Key = "GREETING", Label = "Greeting", Default = "Hi", Help = "On top." }, new BuilderOption { Key = "TOKEN", Label = "Token", Type = "secret" }],
            Volumes = [new BuilderVolume { Name = "uploads", Path = "/uploads", Label = "Uploads" }],
            Companions = [BuilderCompanions.Postgres, BuilderCompanions.Redis],
        };
        return new BuiltEntryInput("box", m, BuilderSwitches.None, BuiltEntry.ImageOf("box", 2), "matos-box-source", 2);
    }

    [Fact]
    public void Entry_TheOptionsAreVariablesTheCompanionsServicesTheVolumesFolders()
    {
        var app = CatalogParser.Parse(BuiltEntry.Render(Rich()), "test");

        Assert.Equal(["GREETING", "TOKEN", BuilderCompanions.PostgresPasswordKey], app.Variables.Select(v => v.Key));
        Assert.Equal("Hi", app.Variables[0].Default);
        Assert.True(app.Variables[1].IsSecret && app.Variables[1].Generate);
        Assert.True(app.Variables[2].Hidden && app.Variables[2].Generate);
        Assert.Equal(["data", "uploads", "postgres", "redis"], app.Folders.Select(f => f.Volume));

        var compose = app.ComposeYaml;
        Assert.Contains("GREETING: ${GREETING:-}", compose, StringComparison.Ordinal);
        Assert.Contains("POSTGRES_HOST: \"postgres\"", compose, StringComparison.Ordinal);
        Assert.Contains("POSTGRES_PASSWORD: ${MADE_POSTGRES_PASSWORD}", compose, StringComparison.Ordinal);
        Assert.Contains("REDIS_URL: \"redis://redis:6379\"", compose, StringComparison.Ordinal);
        Assert.Contains("condition: service_healthy", compose, StringComparison.Ordinal);
        Assert.Contains("- uploads:/uploads", compose, StringComparison.Ordinal);
        Assert.Contains("- postgres:/var/lib/postgresql/data", compose, StringComparison.Ordinal);
        Assert.Equal(["matos-made/box:2", "postgres:17-alpine", "redis:7.4-alpine"], MatOS.Core.Apps.ImagePreflight.ImagesOf(compose, null).Select(i => i.Reference).Order());
        Assert.DoesNotContain("ports:", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("privileged", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_WithCompanionsEveryVariableItNamesHasADefaultOrIsGiven()
    {
        var app = CatalogParser.Parse(BuiltEntry.Render(Rich()), "test");
        foreach (Match match in Regex.Matches(app.ComposeYaml, @"\$\{([A-Z0-9_]+)(:-[^}]*)?\}"))
        {
            var name = match.Groups[1].Value;
            Assert.True(match.Groups[2].Success || name == "TZ" || app.Variables.Any(v => v.Key == name), $"{name} has no default");
        }
    }

    // ------------------------------------------------------------------ the smoke test

    [Fact]
    public void Smoke_TheAppStartsWithItsDefaultsAndItsCompanionsAtTheirContainers()
    {
        var env = BuilderSmoke.Environment(Rich().Manifest, "matos-try-box-2", "pw");

        Assert.Equal("Hi", env["GREETING"]);
        Assert.Equal(24, env["TOKEN"].Length);
        Assert.Equal("matos-try-box-2-postgres", env["POSTGRES_HOST"]);
        Assert.Equal("postgres://app:pw@matos-try-box-2-postgres:5432/app", env["DATABASE_URL"]);
        Assert.Equal("redis://matos-try-box-2-redis:6379", env["REDIS_URL"]);
        Assert.Equal("UTC", env["TZ"]);
        Assert.Equal("matos-try-box-2", BuilderSmoke.NameOf("box", 2));
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(302, true)]
    [InlineData(401, true)]
    [InlineData(404, true)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    [InlineData(0, false)]
    public void Smoke_TheStartPageWorksBelow500(int status, bool works) => Assert.Equal(works, BuilderSmoke.StartPageWorks(status));

    [Fact]
    public void Checks_AreKeptAsJsonWithTheirWords()
    {
        var checks = BuildCheck.FromJson(BuildCheck.ToJson([new BuildCheck("The image", BuildCheck.Ok, "80 MB"), new BuildCheck("It answers /healthz", BuildCheck.Failed)]));
        Assert.Equal(2, checks.Count);
        Assert.Equal("80 MB", checks[0].Detail);
        Assert.Equal("mat-pill--error", BuildCheck.Pill(checks[1].State));
        Assert.Equal("Skipped", BuildCheck.Word(BuildCheck.Skipped));
        Assert.Empty(BuildCheck.FromJson("{"));
    }

    // ------------------------------------------------------------------ the rules

    [Fact]
    public void Images_TheNewestTheCurrentAndTheAppliedStay()
    {
        Assert.Equal([1, 3], BuilderRules.ImagesToPrune([1, 2, 3, 4, 5, 6], current: 6, applied: 2));
        Assert.Empty(BuilderRules.ImagesToPrune([1, 2], current: 2, applied: 0));
    }

    [Fact]
    public void Switches_AChangeIsAskedOfTheAiInWords()
    {
        var prompt = BuilderRules.SwitchPrompt(BuilderSwitches.None with { MatUi = true }, BuilderSwitches.None with { Mail = true });
        Assert.Equal("Switch on Mail through MatSMTP (follow their sections of the instructions); switch off MatUi look and remove what the app did with it. Keep everything else as it is.", prompt);
        Assert.Null(BuilderRules.SwitchPrompt(BuilderSwitches.None, BuilderSwitches.None));
    }

    [Fact]
    public void Locks_ThePersonsWordsStayOverTheAis()
    {
        var locks = BuilderLocks.FromJson(new BuilderLocks { Name = "Ours", Accent = "#112233" }.ToJson());
        var manifest = new BuilderManifest { Name = "The AI's", Tagline = "kept", Accent = "#ffffff" };
        locks.Apply(manifest);
        Assert.Equal(("Ours", "kept", "#112233"), (manifest.Name, manifest.Tagline, manifest.Accent));
        Assert.Null(new BuilderLocks().ToJson());
        Assert.False(BuilderLocks.FromJson("nonsense").Any);
    }

    [Fact]
    public void Templates_AreValidRequestsWithUniqueIds()
    {
        Assert.Equal(BuilderTemplates.All.Count, BuilderTemplates.All.Select(t => t.Id).Distinct().Count());
        foreach (var template in BuilderTemplates.All)
        {
            Assert.Empty(BuilderRules.CheckNew(new NewAppRequest(template.Name, template.Description, template.Stack, template.Switches, PlanFirst: true)));
        }

        Assert.Null(BuilderTemplates.Find("nope"));
    }

    [Fact]
    public void Models_AreReadFromOpenAisList()
    {
        Assert.Equal(["a", "b"], BuilderAi.ReadModels("""{"data":[{"id":"b"},{"id":"a"},{"id":"a"},{"object":"model"}]}"""));
        Assert.Empty(BuilderAi.ReadModels("not json"));
        Assert.Empty(BuilderAi.ReadModels("""{"data":"x"}"""));
    }

    // ------------------------------------------------------------------ the instructions of the talk

    [Fact]
    public void Instructions_TalkAndTheLogHaveTheirParts()
    {
        var input = new InstructionInput(BuilderTask.Ask, "box", BuilderStacks.DotNet, BuilderSwitches.None, "MatUi 0.2.0", ["book"]);
        Assert.Equal(["role.md", "stacks.md", "container.md", "options.md", "reply.md", "task-ask.md"], BuilderInstructions.Parts(input));
        Assert.Equal("task-plan.md", BuilderInstructions.Parts(input with { Task = BuilderTask.Plan })[^1]);
        Assert.DoesNotContain("format.md", BuilderInstructions.Parts(input with { Task = BuilderTask.Plan }));

        var log = BuilderInstructions.Parts(input with { Task = BuilderTask.Log });
        Assert.Equal(["task-change.md", "task-log.md"], log.TakeLast(2));
        Assert.Contains("options.md", BuilderInstructions.Parts(input with { Task = BuilderTask.New }));
        Assert.True(BuilderInstructions.IsTalk(BuilderTask.Plan) && !BuilderInstructions.IsTalk(BuilderTask.Fix));
    }

    [Fact]
    public void Instructions_NameWhatMatOsGivesTheCompanionsAndChecks()
    {
        var options = BuilderInstructions.Read("options.md");
        Assert.All(new[] { "POSTGRES_HOST", "DATABASE_URL", "REDIS_URL", "healthPath" }, v => Assert.Contains(v, options, StringComparison.Ordinal));
        Assert.Contains(BuilderReplies.QuestionStart, BuilderInstructions.Read("reply.md"), StringComparison.Ordinal);
        Assert.Contains(BuilderReplies.SuggestStart, BuilderInstructions.Read("reply.md"), StringComparison.Ordinal);
        Assert.Contains("site/healthz", BuilderInstructions.Read("static.md"), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the prompts

    [Fact]
    public void Prompts_CarryTheHistoryTheContextAndTheStartLog()
    {
        var change = BuilderPrompts.Change(new BuilderManifest { Name = "Box" }, new Dictionary<string, string> { ["a.txt"] = "A" }, "add tags", BuilderSwitches.None, "The person asked: why?", "LOG");
        Assert.True(change.IndexOf("The conversation so far", StringComparison.Ordinal) < change.IndexOf("add tags", StringComparison.Ordinal));
        Assert.EndsWith("LOG\n", change, StringComparison.Ordinal);

        var fix = BuilderPrompts.Fix(null, new Dictionary<string, string>(), ["It stopped."], null, "add tags", "boom");
        Assert.Contains("What failed:", fix, StringComparison.Ordinal);
        Assert.Contains("The log of the app when MatOS started it", fix, StringComparison.Ordinal);
        Assert.Contains("MatOS refused the source", BuilderPrompts.Fix(null, new Dictionary<string, string>(), ["x"], null, "y"), StringComparison.Ordinal);

        var ask = BuilderPrompts.Ask(null, new Dictionary<string, string>(), "a recipe box", BuilderSwitches.None, null, "Can it print?");
        Assert.Contains("Nothing is built yet", ask, StringComparison.Ordinal);
        Assert.EndsWith("Can it print?\n", ask, StringComparison.Ordinal);
        Assert.Contains("Their answers to your questions", BuilderPrompts.PlanContext("plan", "- Q? → A\n"), StringComparison.Ordinal);
    }
}

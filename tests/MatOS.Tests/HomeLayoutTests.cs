using MatOS.Core.Users;

namespace MatOS.Tests;

/// <summary>The person's arrangement of the home screen: kept as JSON, checked when it comes from the page, applied to what is on the screen now.</summary>
public class HomeLayoutTests
{
    private static readonly string[] Screen = ["w:today", "w:apps", "a:matdo", "a:matdrive", "s:jobs", "f:system"];

    private static HomeLayout Layout(string json) => HomeLayout.Parse(json);

    [Fact]
    public void NoLayout_IsOnePageInTheOrderOfTheScreen()
    {
        var arranged = HomeLayout.Empty.Arrange(Screen);

        Assert.Single(arranged.Pages);
        Assert.Equal(Screen, arranged.Pages[0]);
        Assert.Empty(arranged.Hidden);
    }

    [Fact]
    public void NoLayout_TakesTheHomeScreenAsItComes_ButAPersonsPagesWin()
    {
        IReadOnlyList<IReadOnlyList<string>> asItComes = [["w:today", "w:apps", "a:matdo", "a:matdrive"], ["s:jobs", "f:system"]];

        var fresh = HomeLayout.Empty.OrDefault(asItComes).Arrange(Screen);
        Assert.Equal(asItComes, fresh.Pages);

        // only a size chosen: still the pages as they come, with the size kept
        var sized = Layout("""{"sizes":{"w:today":"wide"}}""").OrDefault(asItComes);
        Assert.Equal(asItComes, sized.Arrange(Screen).Pages);
        Assert.Equal("wide", sized.SizeOf("w:today", HomeLayout.SizeNames.ToList(), "medium"));

        var own = Layout("""{"pages":[["f:system","w:today"]]}""").OrDefault(asItComes).Arrange(Screen);
        Assert.Equal(["f:system", "w:today", "w:apps", "a:matdo", "a:matdrive", "s:jobs"], Assert.Single(own.Pages));
    }

    [Fact]
    public void Arrange_KeepsThePagesAndTheOrderOfThePerson()
    {
        var layout = Layout("""{"pages":[["a:matdrive","w:today"],["a:matdo","s:jobs","f:system"]],"hidden":["w:apps"]}""");

        var arranged = layout.Arrange(Screen);

        Assert.Equal(["a:matdrive", "w:today"], arranged.Pages[0]);
        Assert.Equal(["a:matdo", "s:jobs", "f:system"], arranged.Pages[1]);
        Assert.Equal(["w:apps"], arranged.Hidden);
    }

    [Fact]
    public void Arrange_PutsWhatIsNewAtTheEndOfTheFirstPage()
    {
        var layout = Layout("""{"pages":[["w:today"],["a:matdo"]]}""");

        var arranged = layout.Arrange(["w:today", "a:matdo", "a:matboard", "w:matboard/recent"]);

        Assert.Equal(["w:today", "a:matboard", "w:matboard/recent"], arranged.Pages[0]);
        Assert.Equal(["a:matdo"], arranged.Pages[1]);
    }

    [Fact]
    public void Arrange_DropsWhatIsGoneAndThePagesLeftEmpty()
    {
        var layout = Layout("""{"pages":[["w:today","a:old"],["a:gone"],["a:matdo"]],"hidden":["a:removed"]}""");

        var arranged = layout.Arrange(["w:today", "a:matdo"]);

        Assert.Equal(2, arranged.Pages.Count);
        Assert.Equal(["w:today"], arranged.Pages[0]);
        Assert.Equal(["a:matdo"], arranged.Pages[1]);
        Assert.Empty(arranged.Hidden);
    }

    [Fact]
    public void Arrange_WithEverythingGone_StillHasOnePage()
    {
        var arranged = Layout("""{"pages":[["a:gone"]]}""").Arrange(["w:today"]);

        Assert.Equal(["w:today"], Assert.Single(arranged.Pages));
    }

    [Fact]
    public void From_RefusesWhatIsNoLayout()
    {
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Pages = [["w:today", "<script>"]] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Pages = [null] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Sizes = new() { ["w:today"] = "huge" } }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Pages = Enumerable.Range(0, HomeLayout.MaxPages + 1).Select(i => (List<string>?)[$"a:app{i}"]).ToList() }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Hidden = Enumerable.Range(0, HomeLayout.MaxKeys + 1).Select(i => $"a:app{i}").ToList() }));
        Assert.Null(HomeLayout.From(null));
    }

    [Fact]
    public void From_CountsAKeyWhereItIsFirst_AndAHiddenKeyIsOffThePages()
    {
        var layout = HomeLayout.From(new HomeLayout.Stored { Pages = [["a:matdo", "w:today", "a:matdo"], ["w:today"]], Hidden = ["w:today"] })!;

        Assert.Equal(["a:matdo"], layout.Pages[0]);
        Assert.Empty(layout.Pages[1]);
        Assert.Equal(["w:today"], layout.Hidden);
    }

    [Fact]
    public void ToJson_ReadsBackTheSame()
    {
        var layout = HomeLayout.From(new HomeLayout.Stored
        {
            Pages = [["w:today", "a:matdrive/files"], ["w:matdrive/storage"]],
            Hidden = ["s:jobs"],
            Sizes = new() { ["w:today"] = "wide", ["w:matdrive/storage"] = "medium" },
        })!;

        var again = HomeLayout.Parse(layout.ToJson());

        Assert.Equal(layout.Pages, again.Pages);
        Assert.Equal(layout.Hidden, again.Hidden);
        Assert.Equal(layout.Sizes, again.Sizes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"pages":[["<b>"]]}""")]
    [InlineData("[1,2,3]")]
    public void Parse_OfSomethingUnreadable_IsTheHomeScreenAsItComes(string? json)
        => Assert.True(HomeLayout.Parse(json).IsEmpty);

    [Fact]
    public void SizeOf_TakesTheChoiceOnlyWhenTheWidgetOffersIt()
    {
        var layout = Layout("""{"sizes":{"w:today":"wide","w:apps":"wide"}}""");

        Assert.Equal("wide", layout.SizeOf("w:today", ["medium", "wide"], "medium"));
        Assert.Equal("small", layout.SizeOf("w:apps", ["small", "medium"], "small"));
        Assert.Equal("medium", layout.SizeOf("w:engines", ["medium", "wide"], "medium"));
    }

    [Fact]
    public void ALayoutOfBeforeTheDockAndTheFolders_StillLoads_WithTheDockAsItComes()
    {
        var old = Layout("""{"pages":[["a:matdrive","w:today"]],"hidden":["w:apps"],"sizes":{"w:today":"wide"}}""");

        Assert.Null(old.Dock);
        Assert.Empty(old.Folders);
        Assert.Equal(["a:matdrive", "w:today"], old.Pages[0]);
        Assert.Equal(["s:store", "s:apps"], old.DockOr(["s:store", "s:apps"], ["s:store", "s:apps", "a:matdrive"]));
    }

    [Fact]
    public void Dock_IsThePersonsOrder_WithoutWhatIsGone_AndAnEmptyDockStaysEmpty()
    {
        var mine = Layout("""{"dock":["a:matdrive","s:settings","a:gone","a:matdrive"]}""");
        Assert.Equal(["a:matdrive", "s:settings"], mine.DockOr(["s:store", "s:apps"], ["s:store", "s:apps", "s:settings", "a:matdrive"]));
        Assert.False(mine.IsEmpty);

        var emptied = Layout("""{"dock":[]}""");
        Assert.NotNull(emptied.Dock);
        Assert.Empty(emptied.DockOr(["s:store", "s:apps"], ["s:store", "s:apps"]));
        Assert.False(emptied.IsEmpty);

        // the dock alone changed: the pages are still the home screen as it comes
        IReadOnlyList<IReadOnlyList<string>> asItComes = [["w:today", "a:matdo"]];
        Assert.Equal(asItComes, mine.OrDefault(asItComes).Arrange(["w:today", "a:matdo"]).Pages);
    }

    [Fact]
    public void Folders_HoldTheirApps_WhichAreOnNoPage()
    {
        var layout = Layout("""
            {"pages":[["w:today","f:work","a:matdo"]],
             "folders":[{"key":"f:work","name":"Work","items":["a:matdrive","a:matboard","a:gone"]}]}
            """);

        var arranged = layout.Arrange(["w:today", "a:matdo", "a:matdrive", "a:matboard", "a:matfile"]);

        Assert.Equal(["w:today", "f:work", "a:matdo", "a:matfile"], Assert.Single(arranged.Pages));
        var work = Assert.Single(arranged.Folders);
        Assert.Equal("Work", work.Name);
        Assert.Equal(["a:matdrive", "a:matboard"], work.Items);
    }

    [Fact]
    public void AFolderWhoseAppsAreGone_Stays_AndAFolderOnNoPageJoinsTheFirst()
    {
        var layout = Layout("""
            {"pages":[["w:today"]],
             "folders":[{"key":"f:old","name":"Old","items":["a:gone"]},{"key":"f:lost","name":"Lost","items":["a:matdo"]}]}
            """);

        var arranged = layout.Arrange(["w:today", "a:matdo"]);

        Assert.Equal(["w:today", "f:old", "f:lost"], Assert.Single(arranged.Pages));
        Assert.Empty(arranged.Folders[0].Items);
        Assert.Equal(["a:matdo"], arranged.Folders[1].Items);
    }

    [Fact]
    public void From_KeepsAnAppInAFolderOnlyThere_AndAFolderOnce()
    {
        var layout = HomeLayout.From(new HomeLayout.Stored
        {
            Pages = [["a:matdo", "f:a", "a:matdrive"]],
            Hidden = ["a:matdrive"],
            Folders = [new() { Key = "f:a", Name = "  A  ", Items = ["a:matdrive", "a:matdrive"] }, new() { Key = "f:a", Name = "Again", Items = ["a:matdo"] }],
        })!;

        var folder = Assert.Single(layout.Folders);
        Assert.Equal("A", folder.Name);
        Assert.Equal(["a:matdrive"], folder.Items);
        Assert.Empty(layout.Hidden);
        Assert.Equal(["a:matdo", "f:a"], layout.Pages[0]);
    }

    [Fact]
    public void From_RefusesADockOrAFolderThatIsNone()
    {
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Dock = ["w:today"] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Dock = ["f:work"] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Dock = ["<x>"] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Dock = Enumerable.Range(0, HomeLayout.MaxDock + 1).Select(i => $"a:app{i}").ToList() }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:system", Name = "Mine", Items = [] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "a:matdo", Name = "Mine", Items = [] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:x", Name = "   ", Items = [] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:x", Name = new string('a', HomeLayout.MaxFolderName + 1), Items = [] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:x", Name = "Tab\there", Items = [] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:x", Name = "Nested", Items = ["f:y"] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [new() { Key = "f:x", Name = "Widgets", Items = ["w:today"] }] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = [null] }));
        Assert.Null(HomeLayout.From(new HomeLayout.Stored { Folders = Enumerable.Range(0, HomeLayout.MaxFolders + 1).Select(i => (HomeLayout.StoredFolder?)new HomeLayout.StoredFolder { Key = $"f:x{i}", Name = "F" }).ToList() }));
    }

    [Fact]
    public void ToJson_ReadsBackTheDockAndTheFolders()
    {
        var layout = HomeLayout.From(new HomeLayout.Stored
        {
            Pages = [["w:today", "f:work"]],
            Dock = ["a:matdrive", "s:settings"],
            Folders = [new() { Key = "f:work", Name = "Work · 2026", Items = ["a:matdo"] }],
        })!;

        var again = HomeLayout.Parse(layout.ToJson());

        Assert.Equal(layout.Dock, again.Dock);
        var folder = Assert.Single(again.Folders);
        Assert.Equal(("f:work", "Work · 2026"), (folder.Key, folder.Name));
        Assert.Equal(["a:matdo"], folder.Items);
        Assert.Null(HomeLayout.Parse(HomeLayout.From(new HomeLayout.Stored { Pages = [["w:today"]] })!.ToJson()).Dock);
    }

    [Theory]
    [InlineData("w:matdo/todayTasks", true, "matdo", "todayTasks")]
    [InlineData("w:matdrive/storage", true, "matdrive", "storage")]
    [InlineData("w:today", false, "", "")]
    [InlineData("a:matdo/tasks", false, "", "")]
    [InlineData("w:/storage", false, "", "")]
    [InlineData("w:matdo/", false, "", "")]
    [InlineData("w:a/b/c", false, "", "")]
    [InlineData(null, false, "", "")]
    public void TryAppWidget_TakesTheKeyOfAWidgetOfAnAppApart(string? key, bool ok, string slug, string widget)
    {
        Assert.Equal(ok, HomeLayout.TryAppWidget(key, out var s, out var w));
        Assert.Equal((slug, widget), (s, w));
    }

    [Theory]
    [InlineData("todayTasks", "Today tasks")]
    [InlineData("storage", "Storage")]
    [InlineData("disk-usage", "Disk usage")]
    [InlineData("activeUsers_7d", "Active users 7 d")]
    [InlineData("CPU", "Cpu")]
    [InlineData("--", "--")]
    public void WidgetName_IsTheIdInWords(string id, string name) => Assert.Equal(name, HomeLayout.WidgetName(id));

    [Fact]
    public void AWidgetOfAStoppedApp_KeepsItsPlace_WhenTheHomeScreenHasIt()
    {
        // the page draws it asleep (IndexModel.AsleepWidget), so it is one of the things now and stays where the person put it
        var layout = Layout("""{"pages":[["w:today","w:matdo/todayTasks","a:matdo"]],"sizes":{"w:matdo/todayTasks":"wide"}}""");

        var arranged = layout.Arrange(["w:today", "w:matdo/todayTasks", "a:matdo"]);

        Assert.Equal(["w:today", "w:matdo/todayTasks", "a:matdo"], Assert.Single(arranged.Pages));
        Assert.Equal("wide", layout.SizeOf("w:matdo/todayTasks", HomeLayout.SizeNames, "small"));
    }

    [Theory]
    [InlineData("a:matdo", true, false)]
    [InlineData("a:matdrive/files", true, false)]
    [InlineData("s:settings", true, false)]
    [InlineData("w:today", false, false)]
    [InlineData("f:work", false, true)]
    [InlineData("f:system", false, false)]
    [InlineData("f:", false, false)]
    public void AppAndFolderKeys(string key, bool app, bool folder)
    {
        Assert.Equal(app, HomeLayout.IsAppKey(key));
        Assert.Equal(folder, HomeLayout.IsFolderKey(key));
    }

    [Theory]
    [InlineData("w:today", true)]
    [InlineData("a:matdrive/files", true)]
    [InlineData("w:matdo/todayTasks", true)]
    [InlineData("s:jobs", true)]
    [InlineData("", false)]
    [InlineData(":today", false)]
    [InlineData("a:mat drive", false)]
    [InlineData("a:\"x\"", false)]
    public void IsKey(string key, bool expected) => Assert.Equal(expected, HomeLayout.IsKey(key));

    // What starts off the screen (the parts of MatOS of the dock, the engines): in the drawer All apps until the person puts it somewhere.
    private static readonly string[] OffScreen = ["s:store", "a:matdock"];
    private static readonly string[] WithSpare = ["w:today", "a:matdo", "s:jobs", "s:store", "a:matdock"];

    [Fact]
    public void Arrange_KeepsWhatStartsOffTheScreen_Aside_ForTheHomeScreenAsItComesAndAnOwnOne()
    {
        IReadOnlyList<IReadOnlyList<string>> asItComes = [["w:today", "a:matdo", "s:jobs"]];

        var fresh = HomeLayout.Empty.OrDefault(asItComes).Arrange(WithSpare, OffScreen);
        Assert.Equal(asItComes, fresh.Pages);
        Assert.Equal(["s:store", "a:matdock"], fresh.Spare);
        Assert.Empty(fresh.Hidden);

        // an arrangement of before the drawer never knew them: they wait aside too, and the person's pages are as they were
        var own = Layout("""{"pages":[["a:matdo","w:today"]]}""").Arrange(WithSpare, OffScreen);
        Assert.Equal(["a:matdo", "w:today", "s:jobs"], Assert.Single(own.Pages));
        Assert.Equal(["s:store", "a:matdock"], own.Spare);

        // without the rule everything new joins the first page, as before
        Assert.Empty(HomeLayout.Empty.Arrange(WithSpare).Spare);
    }

    [Fact]
    public void Arrange_WhatStartsOffTheScreen_IsThePersonsOncePlaced_OnAPageOffTheScreenOrInAFolder()
    {
        var layout = Layout("""{"pages":[["s:store","w:today"]],"hidden":["a:matdock"]}""");

        var arranged = layout.Arrange(WithSpare, OffScreen);

        Assert.Equal(["s:store", "w:today", "a:matdo", "s:jobs"], Assert.Single(arranged.Pages));
        Assert.Equal(["a:matdock"], arranged.Hidden);
        Assert.Empty(arranged.Spare);

        var folded = Layout("""{"pages":[["f:k3x9"]],"folders":[{"key":"f:k3x9","name":"Tools","items":["a:matdock"]}]}""").Arrange(WithSpare, OffScreen);
        Assert.Equal(["a:matdock"], Assert.Single(folded.Folders).Items);
        Assert.Equal(["s:store"], folded.Spare);
    }

    [Fact]
    public void Arrange_WhatStartsOffTheScreenAndIsGone_IsNowhere()
    {
        var arranged = Layout("""{"pages":[["a:matdock","w:today"]]}""").Arrange(["w:today", "s:store"], OffScreen);

        Assert.Equal(["w:today"], Assert.Single(arranged.Pages));
        Assert.Equal(["s:store"], arranged.Spare);
    }

    [Fact]
    public void Cells_AreKeptPerNumberOfColumns_AndComeBackTheSame()
    {
        var layout = Layout("""{"pages":[["a:matdo","w:today"]],"cells":{"8":{"a:matdo":[5,3],"w:today":[0,0]},"4":{"a:matdo":[1,0]}}}""");

        Assert.Equal(new GridCell(5, 3), layout.Cells[8]["a:matdo"]);
        Assert.Equal(new GridCell(1, 0), layout.Cells[4]["a:matdo"]);
        Assert.False(layout.Cells.ContainsKey(6));
        var again = HomeLayout.Parse(layout.ToJson());
        Assert.Equal(new GridCell(5, 3), again.Cells[8]["a:matdo"]);
        Assert.Equal(new GridCell(0, 0), again.Cells[8]["w:today"]);
        Assert.Equal(new GridCell(1, 0), again.Cells[4]["a:matdo"]);
    }

    [Fact]
    public void Cells_OfALayoutOfBefore_AreNone_AndItFlowsAsItDid()
    {
        // the migration: a layout of before free positioning has no cells; the pages keep their order and js/home-grid.js lets them flow as before
        var layout = Layout("""{"pages":[["w:today","a:matdo"]]}""");

        Assert.Empty(layout.Cells);
        Assert.Contains("\"cells\":null", layout.ToJson(), StringComparison.Ordinal);
        Assert.Empty(HomeLayout.Parse(layout.ToJson()).Cells);
        Assert.Equal(["w:today", "a:matdo"], Assert.Single(layout.Arrange(["w:today", "a:matdo"]).Pages));
    }

    [Theory]
    [InlineData("""{"pages":[],"cells":{"5":{"a:matdo":[0,0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"wide":{"a:matdo":[0,0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"4":{"a:matdo":[4,0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":{"a:matdo":[-1,0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":{"a:matdo":[0,400]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":{"a:matdo":[0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":{"a:matdo":[0,1,2]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":{"no key!":[0,0]}}}""")]
    [InlineData("""{"pages":[],"cells":{"8":null}}""")]
    public void Cells_ThatAreNoCells_AreRefused(string json)
    {
        Assert.Null(HomeLayout.From(System.Text.Json.JsonSerializer.Deserialize<HomeLayout.Stored>(json, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))));
    }

    [Fact]
    public void Keeping_PutsTheKeyFirstOnlyWhenItIsNeitherInTheDockNorPlaced()
    {
        Assert.Equal(["s:matos", "s:store"], HomeLayout.Keeping(["s:store"], "s:matos", placed: false));
        Assert.Equal(["s:matos"], HomeLayout.Keeping([], "s:matos", placed: false));
        Assert.Equal(["s:store", "s:matos"], HomeLayout.Keeping(["s:store", "s:matos"], "s:matos", placed: false));
        Assert.Equal(["s:store"], HomeLayout.Keeping(["s:store"], "s:matos", placed: true));
    }
}

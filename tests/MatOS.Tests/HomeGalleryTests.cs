using MatOS.Core.Users;

namespace MatOS.Tests;

/// <summary>The widget gallery of the home screen: every widget, MatOS's first, then one group per app.</summary>
public class HomeGalleryTests
{
    private static GalleryWidget W(string key, string group, long? app = null) => new(key, key, "text", group, ["small", "medium"], "small", app);

    [Fact]
    public void MatOSComesFirst_ThenTheAppsByName_EachInTheOrderOfTheHomeScreen()
    {
        var groups = HomeGallery.Groups([
            W("w:matdrive/storage", "MatDrive", 2),
            W("w:today", HomeGallery.System),
            W("w:matdo/tasks", "matdo", 1),
            W("w:apps", HomeGallery.System),
            W("w:matdrive/users", "MatDrive", 2),
        ]);

        Assert.Equal([HomeGallery.System, "matdo", "MatDrive"], groups.Select(g => g.Name));
        Assert.Equal(["w:today", "w:apps"], groups[0].Widgets.Select(w => w.Key));
        Assert.Null(groups[0].AppId);
        Assert.Equal(2, groups[2].AppId);
        Assert.Equal(["w:matdrive/storage", "w:matdrive/users"], groups[2].Widgets.Select(w => w.Key));
    }

    [Fact]
    public void OnlyWidgets_EachOnce()
    {
        var groups = HomeGallery.Groups([W("w:today", HomeGallery.System), W("w:today", HomeGallery.System), W("a:matdo", "matdo", 1), W("<x>", HomeGallery.System)]);

        Assert.Equal(["w:today"], Assert.Single(groups).Widgets.Select(w => w.Key));
    }

    [Fact]
    public void NoWidgets_NoGroups() => Assert.Empty(HomeGallery.Groups([]));
}

/// <summary>An app that did not answer is told apart from one that has nothing to show (the widget says "Not answering", not "Nothing here yet" or a dash).</summary>
public class WidgetAnswerTests
{
    [Fact]
    public void NoAnswer_IsNotAnEmptyAnswer()
    {
        Assert.False(MatOS.Core.Integrations.AppManifests.Answered(MatOS.Core.Integrations.AppManifests.NoValues));
        Assert.False(MatOS.Core.Integrations.AppManifests.Answered(MatOS.Core.Integrations.AppManifests.NoRows));
        Assert.True(MatOS.Core.Integrations.AppManifests.Answered(new Dictionary<string, MatOS.Core.Integrations.PlatformValue>()));
        Assert.True(MatOS.Core.Integrations.AppManifests.Answered(new List<MatOS.Core.Integrations.PlatformWidgetItem>()));
    }
}

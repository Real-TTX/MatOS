using MatOS.Core.Updates;

namespace MatOS.Tests;

/// <summary>
/// An app whose image is only on this machine (the App Builder's, a local build) has no updates to look for (owner, 2026-12-07: such an app showed a warning
/// of its updates): its state says so, it is no warning, nothing waits, and neither Update all, the night nor a notification takes it.
/// </summary>
public class BuiltHereUpdateTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void An_app_built_here_is_no_warning_and_nothing_waits()
    {
        var state = AppUpdateRules.BuiltHere(null, Now);
        Assert.True(state.BuiltHere);
        Assert.False(state.Pending);
        Assert.Empty(state.Problems);
        Assert.StartsWith("Built here", state.Summary, StringComparison.Ordinal);

        var badge = UpdateBadges.ForApp(state, AppUpdatePolicy.Auto, updating: false, queued: false, checking: false);
        Assert.Equal(UpdateBadges.Here, badge.Key);
        Assert.Equal(string.Empty, badge.Tone);
    }

    [Fact]
    public void Update_all_the_night_and_the_notifications_leave_it_alone()
    {
        var settings = new UpdateSettings();
        settings.AppPolicies[AppUpdatePolicy.Key(7)] = AppUpdatePolicy.Auto;
        settings.Apps[AppUpdatePolicy.Key(7)] = AppUpdateRules.BuiltHere(null, Now);

        Assert.False(AppUpdateRules.Unsure(settings, 7));
        Assert.Empty(AppUpdateRules.Waiting(settings, [7]));
        Assert.Empty(AppUpdateRules.NightApps([7], new Dictionary<long, AppUpdateState> { [7] = settings.Apps[AppUpdatePolicy.Key(7)] }, settings));
    }

    [Fact]
    public void A_state_kept_before_the_rule_becomes_built_here_and_keeps_its_last_update()
    {
        // what a built app had before: "Could not check" (its image is in no registry), and its last update
        var kept = new AppUpdateState { CheckedAt = Now.AddDays(-1), Source = "matdock", Problems = ["web: the image is not in a registry"], UpdatedAt = Now.AddDays(-2), UpdateOk = true, UpdateMessage = "Updated." };
        Assert.Equal(UpdateBadges.Unsure, UpdateBadges.ForApp(kept, AppUpdatePolicy.Notify, false, false, false).Key);

        var now = AppUpdateRules.BuiltHere(kept, Now);
        Assert.True(now.BuiltHere);
        Assert.Empty(now.Problems);
        Assert.Equal(kept.UpdatedAt, now.UpdatedAt);
        Assert.True(now.UpdateOk);
        Assert.Equal("Updated.", now.UpdateMessage);
    }

    [Fact]
    public void A_failed_update_still_shows_as_failed()
        => Assert.Equal(UpdateBadges.Failed,
            UpdateBadges.ForApp(AppUpdateRules.BuiltHere(new AppUpdateState { UpdateOk = false }, Now), AppUpdatePolicy.Notify, false, false, false).Key);
}

using MatOS.Core.Configuration;
using MatOS.Core.Setup;

namespace MatOS.Tests;

/// <summary>Where the first start goes on (<see cref="SetupFlow"/>): the screen that follows from what is stored, and the move from localhost to 127.0.0.1.</summary>
public class SetupFlowTests
{
    [Fact]
    public void The_setup_assistant_of_the_menus_goes_where_the_first_start_stands()
    {
        // a finished first start: its progress screen (every line, Try again, then the account and the mail)
        Assert.Equal("/Setup/Progress", SetupFlow.ResumeTarget(new SystemConfig { Setup = new SetupRun { Phase = 2 }, WizardCompleted = true }));
        // in the middle of it: where it stands
        Assert.Equal("/Setup/Choose", SetupFlow.ResumeTarget(new SystemConfig { Setup = new SetupRun { Phase = 1 } }));
        Assert.Equal("/Setup/Engines", SetupFlow.ResumeTarget(new SystemConfig()));
        // set up before the runs (the old wizard): nothing to show there, Getting started instead of the home screen
        Assert.Equal("/Start", SetupFlow.ResumeTarget(new SystemConfig { WizardCompleted = true }));
    }

    [Fact]
    public void A_MatOS_set_up_before_the_runs_goes_home()
        => Assert.Equal("/", SetupFlow.NextPage(new SystemConfig { WizardCompleted = true }));

    [Fact]
    public void Without_a_run_the_engines_come_next()
        => Assert.Equal("/Setup/Engines", SetupFlow.NextPage(new SystemConfig()));

    [Fact]
    public void A_run_in_phase_1_stays_on_the_choices()
        => Assert.Equal("/Setup/Choose", SetupFlow.NextPage(new SystemConfig { Setup = new SetupRun { Phase = 1 } }));

    [Fact]
    public void A_run_in_phase_2_is_on_the_progress_screen()
    {
        Assert.Equal("/Setup/Progress", SetupFlow.NextPage(new SystemConfig { Setup = new SetupRun { Phase = 2 }, WizardCompleted = true }));

        // Its lines could not all be queued (WizardCompleted stays false): still the progress screen, not a second run.
        Assert.Equal("/Setup/Progress", SetupFlow.NextPage(new SystemConfig { Setup = new SetupRun { Phase = 2 } }));
    }

    [Fact]
    public void Localhost_goes_on_at_127_0_0_1_with_its_port()
    {
        Assert.Equal("http://127.0.0.1:8030/Setup", SetupFlow.LoopbackOf("http", "localhost", 8030, "/Setup"));
        Assert.Equal("http://127.0.0.1:8030/Setup/Progress", SetupFlow.LoopbackOf("http", "LocalHost", 8030, "/Setup/Progress"));
        Assert.Equal("https://127.0.0.1/Setup", SetupFlow.LoopbackOf("https", "localhost", null, "/Setup"));
    }

    [Theory]
    [InlineData("nas.local")]
    [InlineData("127.0.0.1")]
    [InlineData("192.168.1.20")]
    [InlineData("matos.anna.my.mattiverse.de")]
    public void Any_other_address_stays(string host)
        => Assert.Null(SetupFlow.LoopbackOf("http", host, 8030, "/Setup"));

    [Fact]
    public void A_new_MatOS_is_at_127_0_0_1_and_a_MatIdentity_that_is_there_keeps_its_name()
    {
        Assert.Equal("127.0.0.1", SetupFlow.LocalNameOf(null, identityIsThere: false));
        // Installed before the first start went on (Settings, Engines; a run of an older MatOS): its issuer is http://localhost:2300, and nothing deploys it again.
        Assert.Null(SetupFlow.LocalNameOf(null, identityIsThere: true));
        // The second phase tried again, after MatIdentity was queued.
        Assert.Equal("127.0.0.1", SetupFlow.LocalNameOf("127.0.0.1", identityIsThere: true));
    }

    [Fact]
    public void The_sign_in_goes_on_at_the_name_MatIdentity_has()
    {
        // Set up today: MatIdentity is at 127.0.0.1, and a shortcut opened MatOS as localhost. The page to come back to is kept.
        Assert.Equal("http://127.0.0.1:8030/Account/Login?ReturnUrl=%2FStore",
            SetupFlow.SignInLoopbackOf("http://127.0.0.1:2300", "http", "localhost", 8030, "/Account/Login?ReturnUrl=%2FStore"));
        // There already: no way back and forth.
        Assert.Null(SetupFlow.SignInLoopbackOf("http://127.0.0.1:2300", "http", "127.0.0.1", 8030, "/Account/Login"));
    }

    [Theory]
    [InlineData("http://localhost:2300")]
    [InlineData("http://nas.local:2300")]
    [InlineData("https://matidentity.example.org")]
    [InlineData("")]
    [InlineData(null)]
    public void The_sign_in_stays_where_it_is_when_MatIdentity_is_elsewhere(string? authority)
        => Assert.Null(SetupFlow.SignInLoopbackOf(authority, "http", "localhost", 8030, "/Account/Login"));
}

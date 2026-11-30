using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using MatDesktop;

namespace MatOS.Installer;

/// <summary>The application of the setup window: MatDesktop's theme in MatOS's accent, the planet logo as the icon of every window.</summary>
internal sealed class SetupApp : Application
{
    /// <summary>MatOS's accent, as matui.apps.css has it (<c>[data-app="matos"]</c>).</summary>
    public const string Accent = "#8558ec";

    /// <summary>What the program does once the application runs.</summary>
    public static Action<SetupApp, IClassicDesktopStyleApplicationLifetime>? Started { get; set; }

    public override void Initialize()
    {
        MatText.Language = Texts.IsGerman ? "de" : "en";
        MatTheme.Install(this, new MatThemeOptions(Accent));
    }

    public override void OnFrameworkInitializationCompleted()
    {
        MatWindow.DefaultIcon = Logo.Icon();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Started?.Invoke(this, desktop);
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Runs the application until it is shut down; returns the exit code it was shut down with.</summary>
    public static int Run(Action<SetupApp, IClassicDesktopStyleApplicationLifetime> start)
    {
        Started = start;
        return Build().StartWithClassicDesktopLifetime([], ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder Build() => AppBuilder.Configure<SetupApp>().UsePlatformDetect().LogToTrace();
}

/// <summary>The planet logo of MatOS (img/logo.svg, drawn at 256 px by scripts/installer-icon.js): kept as it is.</summary>
internal static class Logo
{
    public static Bitmap Picture()
    {
        using var stream = typeof(Logo).Assembly.GetManifestResourceStream("logo-256.png")
            ?? throw new InvalidOperationException("The logo is missing from the program.");
        return new Bitmap(stream);
    }

    public static WindowIcon Icon()
    {
        using var stream = typeof(Logo).Assembly.GetManifestResourceStream("logo-256.png")
            ?? throw new InvalidOperationException("The logo is missing from the program.");
        return new WindowIcon(stream);
    }
}

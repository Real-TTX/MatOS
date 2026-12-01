namespace MatOS.Core.Engines;

/// <summary>The catalog ids of the engines that are part of MatOS (see docs/ENGINES.md).</summary>
public static class EngineIds
{
    public const string MatDock = "matdock";
    public const string Matcad = "matcad";
    public const string Matddns = "matddns";
    public const string MatIdentity = "matidentity";
    public const string MatSmtp = "matsmtp";

    /// <summary>
    /// The AI of the apps (it provides <c>ai.openai</c>, and MatOS's App Builder writes with it). It has no REST client of its own in MatOS: what MatOS asks of
    /// it goes through the platform contract (<c>/api</c>, the bindings), like for any app (docs/ENGINES.md "MatAi").
    /// </summary>
    public const string MatAi = "matai";

    /// <summary>
    /// In the order they are installed: MatDock first, because it deploys the others; Matcad and Matddns next, so the ones that come after them get their
    /// route and their record when they start; MatIdentity before MatSMTP, so MatSMTP is registered there as it is deployed; MatAi last, because it signs in
    /// through MatIdentity and sends its mail through MatSMTP, so both are there when it is deployed.
    /// </summary>
    public static readonly IReadOnlyList<string> All = [MatDock, Matcad, Matddns, MatIdentity, MatSmtp, MatAi];

    public static bool IsEngine(string? catalogId) => All.Contains(catalogId ?? string.Empty);
}

using System.Text.Json;
using MatOS.Core.Catalog;
using MatOS.Core.Integrations;

namespace MatOS.Tests;

/// <summary>MatOS as the consumer of <c>ai.tools</c> (<see cref="ToolsLink"/>): which app offers it, where MatAi reaches MatOS, the key in the answer and its check.</summary>
public sealed class ToolsLinkTests
{
    private static PlatformDefinition Definition(params PlatformCapability[] provides)
        => new(2, new PlatformAppInfo("matai", "MatAi", null, null), [], [], [], [], provides);

    [Fact]
    public void An_app_offers_ai_tools_when_its_definition_provides_it()
    {
        Assert.True(ToolsLink.Offers(Definition(new PlatformCapability(Capabilities.AiOpenAi, 1), new PlatformCapability(Capabilities.AiTools, 1))));
        Assert.False(ToolsLink.Offers(Definition(new PlatformCapability(Capabilities.AiOpenAi, 1))));
        Assert.False(ToolsLink.Offers(Definition()));
        Assert.False(ToolsLink.Offers(null));
    }

    [Fact]
    public void Matai_reaches_matos_on_the_shared_network_and_from_another_node_only_by_its_public_address()
    {
        Assert.Equal("http://matos-web:8030", ToolsLink.EndpointBase("matos-web", 8030, providerOnNode: false, "https://matos.example.com"));
        Assert.Null(ToolsLink.EndpointBase(null, 8030, providerOnNode: false, "https://matos.example.com"));
        Assert.Equal("https://matos.example.com", ToolsLink.EndpointBase("matos-web", 8030, providerOnNode: true, "https://matos.example.com/"));
        Assert.Null(ToolsLink.EndpointBase("matos-web", 8030, providerOnNode: true, null));
    }

    [Fact]
    public void The_key_is_read_only_when_it_was_made_now_and_checked_against_its_hash()
    {
        var made = JsonDocument.Parse("""{"MAT_AI_TOOLS_URL":"https://ai.example.com","MAT_AI_TOOLS_KEY":"mat-tools-abc"}""").RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        var kept = JsonDocument.Parse("""{"MAT_AI_TOOLS_KEY":{"isSet":true}}""").RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        Assert.Equal("mat-tools-abc", ToolsLink.KeyOf(made));
        Assert.Null(ToolsLink.KeyOf(kept));
        Assert.Null(ToolsLink.KeyOf(new Dictionary<string, JsonElement>()));

        var hash = ToolsLink.Hash("mat-tools-abc");
        Assert.Matches("^[0-9a-f]{64}$", hash);
        Assert.True(ToolsLink.Matches(hash, "mat-tools-abc"));
        Assert.True(ToolsLink.Matches(hash, " mat-tools-abc "));
        Assert.False(ToolsLink.Matches(hash, "mat-tools-abd"));
        Assert.False(ToolsLink.Matches(hash, "mos_mat-tools-abc"));
    }
}

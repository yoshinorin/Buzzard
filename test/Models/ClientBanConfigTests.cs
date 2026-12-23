using System.Text;
using Buzzard.Models;
using Microsoft.Extensions.Configuration;

namespace Buzzard.Tests;

public class ClientBanConfigTests
{
    [Fact]
    public void Rule_Extensions_IsNullWhenOmitted()
    {
        var config = Bind("{}");

        Assert.Null(config.Rules[0].Extensions);
    }

    [Theory]
    [InlineData("[]", new string[0])]
    [InlineData("[\"\"]", new[] { "" })]
    [InlineData("[\"\", \".html\"]", new[] { "", ".html" })]
    public void Rule_Extensions_BindsFromJson(string json, string[] expected)
    {
        var config = Bind($"{{\"Extensions\": {json}}}");

        Assert.Equal(expected, config.Rules[0].Extensions);
    }

    private static ClientBanConfig Bind(string ruleJson)
    {
        var json = $"{{\"Rules\": [{ruleJson}]}}";
        var configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes(json)))
            .Build();
        return configuration.Get<ClientBanConfig>()!;
    }
}

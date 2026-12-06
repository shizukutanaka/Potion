using System.Linq;
using System.Text.Json;
using Xunit;

namespace Potion.Service.Tests;

public sealed class WebhookFieldTypeGuardTests
{
    [Theory]
    [InlineData("1")]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void GetStringOrFallback_NonStringJsonValue_ReturnsFallback(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Equal("unknown", Startup.GetStringOrFallback(document.RootElement, "unknown"));
    }

    [Fact]
    public void GetStringOrFallback_UndefinedJsonValue_ReturnsFallback()
    {
        var element = new JsonElement();

        Assert.Equal("unknown", Startup.GetStringOrFallback(element, "unknown"));
    }

    [Fact]
    public void GetStringOrFallback_NonStringSummary_ReturnsNullFallback()
    {
        using var document = JsonDocument.Parse("42");

        Assert.Null(Startup.GetStringOrFallback(document.RootElement, null));
    }

    [Fact]
    public void GetStringOrFallback_StringJsonValue_ReturnsString()
    {
        using var document = JsonDocument.Parse("\"firing\"");

        Assert.Equal("firing", Startup.GetStringOrFallback(document.RootElement, "unknown"));
    }

    [Fact]
    public void GetStringOrFallback_EmptyStringJsonValue_ReturnsEmptyString()
    {
        using var document = JsonDocument.Parse("\"\"");

        Assert.Equal(string.Empty, Startup.GetStringOrFallback(document.RootElement, "unknown"));
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("123")]
    [InlineData("null")]
    [InlineData("true")]
    public void TryGetAlertsArray_NonObjectRoot_ReturnsFalseWithoutThrowing(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.False(Startup.TryGetAlertsArray(document.RootElement, out _));
    }

    [Fact]
    public void TryGetAlertsArray_ObjectWithoutAlerts_ReturnsFalse()
    {
        using var document = JsonDocument.Parse("{}");

        Assert.False(Startup.TryGetAlertsArray(document.RootElement, out _));
    }

    [Fact]
    public void TryGetAlertsArray_AlertsIsNotArray_ReturnsFalse()
    {
        using var document = JsonDocument.Parse("{\"alerts\":{}}");

        Assert.False(Startup.TryGetAlertsArray(document.RootElement, out _));
    }

    [Fact]
    public void TryGetAlertsArray_AlertsArray_ReturnsTrueAndElementsAreReadable()
    {
        using var document = JsonDocument.Parse("{\"alerts\":[{\"status\":\"firing\"}]}");

        Assert.True(Startup.TryGetAlertsArray(document.RootElement, out var alerts));
        var alert = Assert.Single(alerts.EnumerateArray());
        Assert.Equal("firing", alert.GetProperty("status").GetString());
    }

    [Fact]
    public void GetAlertsToProcessCount_ArrayBelowLimit_ReturnsAllAlerts()
    {
        using var document = CreateArrayDocument(999);

        Assert.Equal(999, Startup.GetAlertsToProcessCount(document.RootElement));
    }

    [Fact]
    public void GetAlertsToProcessCount_ArrayAtLimit_ReturnsLimit()
    {
        using var document = CreateArrayDocument(1000);

        Assert.Equal(1000, Startup.GetAlertsToProcessCount(document.RootElement));
    }

    [Fact]
    public void GetAlertsToProcessCount_ArrayAboveLimit_ClampsToLimit()
    {
        using var document = CreateArrayDocument(1001);

        Assert.Equal(1000, Startup.GetAlertsToProcessCount(document.RootElement));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("1")]
    [InlineData("\"x\"")]
    [InlineData("null")]
    public void GetAlertsToProcessCount_NonArray_ReturnsZero(string json)
    {
        using var document = JsonDocument.Parse(json);

        Assert.Equal(0, Startup.GetAlertsToProcessCount(document.RootElement));
    }

    private static JsonDocument CreateArrayDocument(int count)
    {
        var json = "[" + string.Join(",", Enumerable.Repeat("null", count)) + "]";
        return JsonDocument.Parse(json);
    }
}

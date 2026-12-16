using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Potion.Service.Tests;

/// <summary>
/// Static regression contract for the dashboard settings save path. The startup path
/// only applies a persisted refresh interval when it is finite and positive; the save
/// path must apply the same validation before handing the value to setInterval.
/// </summary>
public sealed class DashboardSettingsGuardTests
{
    [Fact]
    public void ApplyAdvancedSettings_GuardsRefreshIntervalAssignment()
    {
        var source = ReadDashboardJavaScript();
        var body = ExtractMethodBody(source, "applyAdvancedSettings");

        Assert.Matches(
            new Regex(
                @"Number\.isFinite\(settings\.refreshInterval\)\s*&&\s*settings\.refreshInterval\s*>\s*0\s*\)\s*\{\s*this\.refreshInterval\s*=\s*settings\.refreshInterval\s*\*\s*1000;",
                RegexOptions.Singleline),
            body);
    }

    private static string ReadDashboardJavaScript()
    {
        var outputCopy = Path.Combine(AppContext.BaseDirectory, "wwwroot", "dashboard.js");
        if (File.Exists(outputCopy))
        {
            return File.ReadAllText(outputCopy);
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var sourceCopy = Path.Combine(directory.FullName, "src", "Potion.Service", "wwwroot", "dashboard.js");
            if (File.Exists(sourceCopy))
            {
                return File.ReadAllText(sourceCopy);
            }
            directory = directory.Parent;
        }

        throw new FileNotFoundException("Could not locate wwwroot/dashboard.js in the test output or source tree.");
    }

    private static string ExtractMethodBody(string source, string methodName)
    {
        var declaration = Regex.Match(source, $"^[ \\t]*{Regex.Escape(methodName)}\\s*\\(", RegexOptions.Multiline);
        Assert.True(declaration.Success, $"{methodName} was not found in dashboard.js");

        var openingBrace = source.IndexOf('{', declaration.Index);
        Assert.True(openingBrace >= 0, $"{methodName} has no opening brace");

        var depth = 0;
        for (var index = openingBrace; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return source.Substring(openingBrace + 1, index - openingBrace - 1);
                }
            }
        }

        throw new InvalidOperationException($"{methodName} has no closing brace in dashboard.js");
    }
}

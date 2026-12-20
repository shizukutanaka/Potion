using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Potion.Service.Tests;

/// <summary>
/// Static regression contract for the dashboard settings save path. The startup path
/// only applies a persisted refresh interval inside the form's declared 5-300 second
/// range; the save path must apply the same validation before handing the value to setInterval.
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
                @"isValidRefreshIntervalSeconds\(settings\.refreshInterval\)\s*\)\s*\{\s*this\.refreshInterval\s*=\s*settings\.refreshInterval\s*\*\s*1000;",
                RegexOptions.Singleline),
            body);
    }

    [Fact]
    public void SaveAdvancedSettings_EnforcesDeclaredInputConstraintsBeforeReadingForm()
    {
        var source = ReadDashboardJavaScript();
        var body = ExtractMethodBody(source, "saveAdvancedSettings");
        var validationIndex = body.IndexOf("if (!form.reportValidity())", StringComparison.Ordinal);
        var formDataIndex = body.IndexOf("new FormData(form)", StringComparison.Ordinal);

        Assert.True(validationIndex >= 0, "saveAdvancedSettings must invoke browser constraint validation");
        Assert.True(formDataIndex >= 0, "saveAdvancedSettings must read the form through FormData");
        Assert.True(validationIndex < formDataIndex, "constraint validation must run before values are parsed and saved");
    }

    [Fact]
    public void RefreshIntervalRestoreAndApply_UseDeclaredFiveToThreeHundredSecondRange()
    {
        var source = ReadDashboardJavaScript();
        var helperBody = ExtractMethodBody(source, "function isValidRefreshIntervalSeconds");
        var compactHelperBody = Regex.Replace(helperBody, @"\s+", " ");

        Assert.Contains("Number.isInteger(value)", compactHelperBody);
        Assert.Contains("value >= 5", compactHelperBody);
        Assert.Contains("value <= 300", compactHelperBody);
        Assert.Contains(
            "isValidRefreshIntervalSeconds(storedSettings.refreshInterval)",
            ExtractMethodBody(source, "async init"));
        Assert.Contains(
            "isValidRefreshIntervalSeconds(settings.refreshInterval)",
            ExtractMethodBody(source, "applyAdvancedSettings"));
    }

    [Fact]
    public void ApplyAdvancedSettings_RestartsAutoRefreshEvenWhenInitiallyDisabled()
    {
        var source = ReadDashboardJavaScript();
        var body = ExtractMethodBody(source, "applyAdvancedSettings");
        var compactBody = Regex.Replace(body, @"\s+", " ");

        Assert.Contains("this.autoRefreshTimer = null;", compactBody);
        Assert.Matches(
            new Regex(@"if \(settings\.autoRefresh\) \{\s*this\.startAutoRefresh\(\);", RegexOptions.Singleline),
            body);
    }

    [Fact]
    public void ItemsPerPageRestoreAndApply_UseDeclaredSelectValues()
    {
        var source = ReadDashboardJavaScript();
        var helperBody = ExtractMethodBody(source, "function isValidItemsPerPage");
        var compactHelperBody = Regex.Replace(helperBody, @"\s+", " ");

        Assert.Contains("[25, 50, 100, 200].includes(value)", compactHelperBody);
        Assert.Contains(
            "isValidItemsPerPage(storedSettings.itemsPerPage)",
            ExtractMethodBody(source, "async init"));

        var applyBody = ExtractMethodBody(source, "applyAdvancedSettings");
        var compactApplyBody = Regex.Replace(applyBody, @"\s+", " ");
        Assert.Contains("this.pageSize = settings.itemsPerPage;", compactApplyBody);
        Assert.Contains("this.currentPage = 1;", compactApplyBody);
        Assert.Contains("this.renderLogsTable();", compactApplyBody);
    }

    [Fact]
    public void RetentionDaysFilter_UsesDeclaredOneToThreeHundredSixtyFiveDayRange()
    {
        var source = ReadDashboardJavaScript();
        var helperBody = ExtractMethodBody(source, "function isValidRetentionDays");
        var compactHelperBody = Regex.Replace(helperBody, @"\s+", " ");

        Assert.Contains("Number.isInteger(value)", compactHelperBody);
        Assert.Contains("value >= 1", compactHelperBody);
        Assert.Contains("value <= 365", compactHelperBody);
        Assert.Contains(
            "isValidRetentionDays(retentionDays)",
            ExtractMethodBody(source, "async loadLogsData"));
    }

    [Fact]
    public void LoadCurrentSettings_MatchesSavedAlertValuesWithoutSelectorInterpolation()
    {
        var source = ReadDashboardJavaScript();
        var body = ExtractMethodBody(source, "loadCurrentSettings");
        var compactBody = Regex.Replace(body, @"\s+", " ");

        Assert.DoesNotContain("querySelector(`", body);
        Assert.Contains(
            "const criticalAlertInput = selectElementByAttribute('input[name=\"criticalAlerts\"]', 'value', settings.criticalAlerts); if (criticalAlertInput) { criticalAlertInput.checked = true; }",
            compactBody);
        Assert.Contains(
            "const warningAlertInput = selectElementByAttribute('input[name=\"warningAlerts\"]', 'value', settings.warningAlerts); if (warningAlertInput) { warningAlertInput.checked = true; }",
            compactBody);

        var helperBody = ExtractMethodBody(source, "function selectElementByAttribute");
        var compactHelperBody = Regex.Replace(helperBody, @"\s+", " ");
        Assert.Contains("document.querySelectorAll(selector)", compactHelperBody);
        Assert.Contains("element.getAttribute(attributeName) === expectedValue", compactHelperBody);
        Assert.DoesNotMatch(
            new Regex(@"querySelector\(\s*`[^`]*\$\{", RegexOptions.Singleline),
            source);
    }

    [Fact]
    public void GetStoredSettings_FallsBackToEmptyObjectForNonObjectOrArrayJson()
    {
        var source = ReadDashboardJavaScript();
        var body = ExtractMethodBody(source, "getStoredSettings");
        var compactBody = Regex.Replace(body, @"\s+", " ");

        Assert.Contains("const parsed = JSON.parse(stored);", compactBody);
        Assert.Contains(
            "if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) { return {}; }",
            compactBody);
        Assert.Contains("return parsed;", compactBody);
        Assert.DoesNotContain("return stored ? JSON.parse(stored) : {};", compactBody);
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

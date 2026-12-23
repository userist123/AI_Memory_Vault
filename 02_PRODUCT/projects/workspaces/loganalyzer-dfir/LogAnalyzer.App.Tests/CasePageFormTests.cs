using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 15, T4-8 and T4-24: every field of the case page has its name beside it on the screen.</summary>
public sealed class CasePageFormTests
{
    private static readonly string[] Fields = ["TextBox", "ComboBox", "DatePicker"];

    private static bool IsName(XElement? e) => e?.Name.LocalName == "TextBlock" && CaseTableLayoutTests.Of(e, "Text") is { Length: > 1 };

    [Fact]
    public void A_row_that_does_not_fit_never_parts_a_field_from_its_name()
    {
        var page = CaseTableLayoutTests.Page();
        var alone = page.Descendants().Where(e => e.Name.LocalName == "WrapPanel").Elements().Where(e => Fields.Contains(e.Name.LocalName)).Select(e => CaseTableLayoutTests.Of(e, "AutomationProperties.Name")).ToList();
        Assert.True(alone.Count == 0, "outside a pair: " + string.Join(", ", alone));

        var pairs = page.Descendants().Where(e => e.Name.LocalName == "StackPanel" && CaseTableLayoutTests.Of(e, "Style") == "{StaticResource FieldPairStyle}").ToList();
        Assert.True(pairs.Count >= 40, pairs.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach (var pair in pairs)
        {
            var parts = pair.Elements().ToList();
            Assert.Equal(2, parts.Count);
            Assert.True(IsName(parts[0]), parts[1].ToString());
            Assert.Contains(parts[1].Name.LocalName, Fields);
        }
        // both forms of the case ask for the level by its name
        Assert.Equal(2, pairs.Count(p => CaseTableLayoutTests.Of(p.Elements().First(), "Text") == "Nivel de clasificare:"));
    }

    [Fact]
    public void Every_box_and_list_has_a_name_on_the_screen()
    {
        var unnamed = new List<string>();
        foreach (var field in CaseTableLayoutTests.Page().Descendants().Where(e => Fields.Append("ListBox").Contains(e.Name.LocalName) && CaseTableLayoutTests.Of(e, "IsReadOnly") != "True"))
        {
            // a sentence or a name directly before it, or the title of the fold it is in
            bool named = IsName(field.ElementsBeforeSelf().LastOrDefault()) || field.Parent!.Name.LocalName == "Expander";
            if (!named) unnamed.Add(CaseTableLayoutTests.Of(field, "AutomationProperties.Name") ?? field.ToString()[..80]);
        }
        Assert.True(unnamed.Count == 0, string.Join("; ", unnamed));
    }
}

using System.Globalization;
using EasyStart.Search;

namespace EasyApp.Tests;

/// <summary>Date maths in the search box, with "today" fixed at Friday 4 December 2026.</summary>
public class DateMathsTests
{
    private static readonly DateTime Today = new(2026, 12, 4);
    private static readonly CultureInfo Uk = CultureInfo.GetCultureInfo("en-GB"), Us = CultureInfo.GetCultureInfo("en-US");

    private static (string Answer, string Copy) Eval(string text, CultureInfo? c = null)
    {
        Assert.True(DateMaths.TryEvaluate(text, Today, c ?? Uk, out var answer, out var copy), text);
        return (answer, copy);
    }

    [Theory]
    [InlineData("today + 45 days", "Monday 18 January 2027", "18/01/2027")]
    [InlineData("today+45d", "Monday 18 January 2027", "18/01/2027")]
    [InlineData("Today - 1 week", "Friday 27 November 2026", "27/11/2026")]
    [InlineData("tomorrow + 2 weeks + 1 day", "Sunday 20 December 2026", "20/12/2026")]
    [InlineData("31 Jan 2027 + 1 month", "Sunday 28 February 2027", "28/02/2027")]   // month end is clamped
    [InlineData("29 Feb 2028 + 1 year", "Wednesday 28 February 2029", "28/02/2029")]
    [InlineData("2027-01-01 + 4 days", "Tuesday 5 January 2027", "05/01/2027")]
    [InlineData("1st March 2027 - 3 months", "Tuesday 1 December 2026", "01/12/2026")]
    [InlineData("3 weeks from tomorrow", "Saturday 26 December 2026", "26/12/2026")]
    [InlineData("10 days before 1 Jan 2027", "Tuesday 22 December 2026", "22/12/2026")]
    [InlineData("10 days ago", "Tuesday 24 November 2026", "24/11/2026")]
    public void Offsets_GiveADate(string input, string answer, string copy)
    {
        Assert.Equal((answer, copy), Eval(input));
    }

    [Theory]
    [InlineData("days until 31 March", "117 days until Wednesday 31 March 2027", "117")]   // no year → next one
    [InlineData("days until 25 December", "21 days until Friday 25 December 2026", "21")]
    [InlineData("how many days till Christmas 2026", null, null)]
    [InlineData("days until tomorrow", "1 day until Saturday 5 December 2026", "1")]
    [InlineData("days until 1 Dec 2026", "Tuesday 1 December 2026 was 3 days ago", "3")]
    [InlineData("days since 1 May", "217 days since Friday 1 May 2026", "217")]           // no year → last one
    [InlineData("days since 2024-05-01", "947 days since Wednesday 1 May 2024", "947")]
    public void UntilAndSince(string input, string? answer, string? copy)
    {
        if (answer == null) { Assert.False(DateMaths.TryEvaluate(input, Today, Uk, out _, out _)); return; }
        Assert.Equal((answer, copy), Eval(input));
    }

    [Theory]
    [InlineData("1 Jan 2027 - today", "28 days (4 weeks)", "28")]
    [InlineData("today - 1 Jan 2027", "-28 days (4 weeks)", "-28")]
    [InlineData("2027-01-01 - 2026-12-30", "2 days", "2")]
    [InlineData("1 Jan 2028 - 1 Jan 2027", "365 days (52 weeks 1 day)", "365")]
    [InlineData("days between 1 May 2026 and 1 June 2026", "31 days (4 weeks 3 days)", "31")]
    public void Differences(string input, string answer, string copy)
    {
        Assert.Equal((answer, copy), Eval(input));
    }

    [Fact]
    public void NumericDates_FollowTheCulture()
    {
        Assert.Equal("Wednesday 3 February 2027", Eval("03/02/2027 + 0 days", Uk).Answer);
        Assert.Equal("Saturday 3 April 2027", Eval("03/02/2027 + 1 month + 1 day", Us).Answer); // US: 2 March
        Assert.Equal("Monday 1 March 2027", Eval("March 1, 2027 + 0 d", Us).Answer);
    }

    [Theory]
    [InlineData("today")]
    [InlineData("2+2")]
    [InlineData("10 km to mi")]
    [InlineData("holiday photos 2024")]
    [InlineData("report - final")]
    [InlineData("today + 45 parsecs")]
    [InlineData("31 Febtember + 1 day")]
    [InlineData("days until whenever")]
    [InlineData("1 Jan 9999 + 1 year")]     // past the last date
    [InlineData("#ff0000")]
    public void NonDateSums_AreIgnored(string input)
    {
        Assert.False(DateMaths.TryEvaluate(input, Today, Uk, out _, out _), input);
    }

    [Fact]
    public void FilesSearch_SkipsDateSums()
    {
        Assert.True(IndexSearchPlugin.IsCalculation("today + 3 days"));
    }
}

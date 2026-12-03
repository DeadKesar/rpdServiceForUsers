using RpdFos.Web.Forms;
using Xunit;

namespace RpdFos.Api.Tests.Client;

public sealed class ScalarInputTests
{
    [Theory]
    [InlineData("2,5")]
    [InlineData("2.5")]
    public void Score_accepts_decimal_separator(string input)
    {
        var parsed = ScalarInput.ParseNumber("number", input);
        Assert.Equal(2.5m, parsed!.GetValue<decimal>());
    }

    [Theory]
    [InlineData("integer", "2,5")]
    [InlineData("integer", "2.5")]
    [InlineData("number", "1,234.5")]
    [InlineData("number", "1 234,5")]
    public void Invalid_number_is_rejected(string kind, string input) =>
        Assert.Null(ScalarInput.ParseNumber(kind, input));
}

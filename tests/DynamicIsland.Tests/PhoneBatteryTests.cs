using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class PhoneBatteryTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0);

    [Fact]
    public void AcceptsAReadingWithTheRightToken()
    {
        var (status, _) = PhoneBattery.Handle("GET /battery?token=abc123&name=iPhone%2015&level=82&charging=Yes HTTP/1.1", "abc123", Now, out var r);
        Assert.Equal("200 OK", status);
        Assert.Equal(new PhoneBattery.Reading("iPhone 15", 82, true, Now), r);
    }

    [Theory]
    [InlineData("GET /battery?name=iPhone&level=82 HTTP/1.1")]
    [InlineData("GET /battery?token=wrong&level=82 HTTP/1.1")]
    [InlineData("GET /battery?token=&level=82 HTTP/1.1")]
    public void RefusesWithoutTheToken(string line)
    {
        var (status, _) = PhoneBattery.Handle(line, "abc123", Now, out var r);
        Assert.Equal("403 Forbidden", status);
        Assert.Null(r);
    }

    [Fact]
    public void AnEmptyTokenInSettingsRefusesEverything()
    {
        var (status, _) = PhoneBattery.Handle("GET /battery?token=&level=5 HTTP/1.1", "", Now, out var r);
        Assert.Equal("403 Forbidden", status);
        Assert.Null(r);
    }

    [Theory]
    [InlineData("GET /other?token=abc123&level=5 HTTP/1.1", "404 Not Found")]
    [InlineData("DELETE /battery?token=abc123&level=5 HTTP/1.1", "400 Bad Request")]
    [InlineData("GET /battery?token=abc123 HTTP/1.1", "400 Bad Request")]
    [InlineData("GET /battery?token=abc123&level=150 HTTP/1.1", "400 Bad Request")]
    [InlineData("garbage", "400 Bad Request")]
    public void BadRequestsAreRefused(string line, string expected)
    {
        var (status, _) = PhoneBattery.Handle(line, "abc123", Now, out var r);
        Assert.Equal(expected, status);
        Assert.Null(r);
    }

    [Theory]
    [InlineData("82", 82)]
    [InlineData("82.0", 82)]
    [InlineData("82,4", 82)]
    [InlineData("82%", 82)]
    [InlineData("0.82", 82)]
    [InlineData("1", 1)]
    [InlineData("100", 100)]
    [InlineData("0", 0)]
    public void ReadsTheLevelInEveryForm(string s, int expected) => Assert.Equal(expected, PhoneBattery.ParseLevel(s));

    [Theory]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("half")]
    public void RejectsImpossibleLevels(string s) => Assert.Null(PhoneBattery.ParseLevel(s));

    [Theory]
    [InlineData("Yes", true)]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("Так", true)]
    [InlineData("Да", true)]
    [InlineData("No", false)]
    [InlineData("0", false)]
    [InlineData("", false)]
    public void ReadsCharging(string s, bool expected) => Assert.Equal(expected, PhoneBattery.ParseBool(s));

    [Fact]
    public void NoNameMeansPhoneAndALongNameIsCut()
    {
        PhoneBattery.Handle("GET /battery?token=t&level=10 HTTP/1.1", "t", Now, out var a);
        Assert.Equal("Phone", a!.Name);
        PhoneBattery.Handle($"GET /battery?token=t&level=10&name={new string('x', 50)} HTTP/1.1", "t", Now, out var b);
        Assert.Equal(32, b!.Name.Length);
    }

    [Fact]
    public void TokensAreEightCharsAndDiffer()
    {
        var a = PhoneBattery.NewToken();
        Assert.Equal(8, a.Length);
        Assert.NotEqual(a, PhoneBattery.NewToken());
    }
}

using DynamicIsland.Services;
using Xunit;

namespace DynamicIsland.Tests;

public class SecretTextTests
{
    // None of these is a real key: they only have the shape of one, and each is put together here from two pieces so that no whole
    // key-shaped string stands in the source (a secret scanner would take it for a leaked one).
    public static IEnumerable<object[]> Secrets() =>
    [
        ["gh" + "p_aB3dE5gH7jK9mN1pQ3sT5vW7yZ9bD1fH3jL5"],
        ["github" + "_pat_11ABCDEFG0abcdefghijkl_mnopqrstuvwxyz0123456789"],
        ["sk-" + "ant-api03-aB3dE5gH7jK9mN1pQ3sT5vW7yZ9bD1fH3jL5nP7"],
        ["AK" + "IAIOSFODNN7EXAMPLE"],
        ["AI" + "zaSyA1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q"],
        ["xo" + "xb-123456789012-abcdefghijklmnop"],
        ["123456789" + ":AAFh4kJ9sD2fG7hJ1kL3mN5pQ7rS9tU1vWx"],
        ["ey" + "JhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dBjftJeZ4CVPmB92K27uhbUJU1p1r_wW1gFWFOEjXk"],
        ["-----BEGIN OPEN" + "SSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n-----END OPENSSH PRIVATE KEY-----"],
        ["Authorization: Bear" + "er aB3dE5gH7jK9mN1pQ3sT5vW7yZ"],
        ["postgres:" + "//admin:hunter2pass@db.example.com:5432/app"],
        ["password = Tr0ub" + "4dor&3x"],
        ["{\"api_key\": \"q8Zk2" + "LmN7pR4\"}"],
        ["qZ8xK2mN7pR4" + "vB9cL3tW6yH1jF5gD0sA"],
    ];

    [Theory]
    [MemberData(nameof(Secrets))]
    public void LooksLikeASecret(string text) => Assert.True(SecretText.LooksSecret(text), text);

    [Theory]
    [InlineData("hello")]
    [InlineData("Скопируйте что-нибудь и вставьте это в письмо завтра утром.")]
    [InlineData("https://github.com/thxplss/dynamic-island-windows/pull/1")]
    [InlineData("C:\\Users\\Art\\source\\atoll\\Services\\SecretText.cs")]
    [InlineData("a3f5c1d9e8b7a6f5e4d3c2b1a0f9e8d7c6b5a4f3")]               // a commit hash
    [InlineData("d41d8cd98f00b204e9800998ecf8427e")]                        // an md5
    [InlineData("password = <your password>")]
    [InlineData("password: changeme")]
    [InlineData("var token = GetToken();")]
    [InlineData("passwordFieldVisibility")]
    [InlineData("sk")]
    [InlineData("")]
    [InlineData("the-quick-brown-fox-jumps-over-the-lazy-dog")]
    [InlineData("MainWindow.Clipboard.SecretsHistory.Extension")]
    public void IsNotASecret(string text) => Assert.False(SecretText.LooksSecret(text), text);

    [Fact]
    public void AMaskKeepsTwoCharactersAndTheLengthOnly()
    {
        var m = SecretText.Mask("gh" + "p_aB3dE5gH7jK9mN1pQ3sT5vW7yZ9bD1fH3jL5");
        Assert.StartsWith("gh", m);
        Assert.DoesNotContain("aB3d", m);
        Assert.EndsWith("(40)", m);
    }

    [Fact]
    public void AVeryLongTextIsLeftAlone() => Assert.False(SecretText.LooksSecret(new string('a', 9000) + "password = abcdefgh"));
}

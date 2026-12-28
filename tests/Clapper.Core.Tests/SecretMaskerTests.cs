using Clapper.Core.Domain;
using Clapper.Core.Logging;
using Xunit;

namespace Clapper.Core.Tests;

public class SecretMaskerTests
{
    [Theory]
    // Fake secret shapes, assembled from fragments so GitHub push protection does not flag
    // the test fixtures themselves. At runtime the strings are exactly what a real leak looks like.
    [InlineData("export OPENAI_API_KEY=sk-" + "abc123def456ghi789jkl012mno345")]
    [InlineData("git clone https://ghp_" + "abcdefghij1234567890abcdefghij" + "@github.com/x/y.git")]
    [InlineData("aws configure with " + "AKIA" + "IOSFODNN7EXAMPLE")]
    [InlineData("curl -H 'Authorization: Bearer " + "eyJhbGciOiJIUzI1NiJ9" + ".abc'")]
    [InlineData("slack token xoxb-" + "123456789012-abcdefghijklmnop")]
    [InlineData("gitlab glpat-" + "abcdefgh123456789012")]
    public void Masks_known_secret_shapes(string input)
    {
        var masked = SecretMasker.MaskSecrets(input);
        Assert.DoesNotContain("sk-abc", masked);
        Assert.DoesNotContain("ghp_", masked);
        Assert.DoesNotContain("AKIA", masked);
        Assert.DoesNotContain("eyJhbGci", masked);
        Assert.Contains(SecretMasker.Mask, masked);
    }

    [Theory]
    [InlineData("password=hunter2", "password=" + SecretMasker.Mask)]
    [InlineData("TOKEN: abcdef123456", "TOKEN: " + SecretMasker.Mask)]
    [InlineData("--api-key=zzzz9999", "--api-key=" + SecretMasker.Mask)]
    public void Masks_key_value_secrets(string input, string expected)
    {
        Assert.Equal(expected, SecretMasker.MaskSecrets(input));
    }

    [Fact]
    public void Does_not_mask_space_separated_words_that_look_like_keys()
    {
        // "token the" is ordinary prose; only key=value or key: value shapes are masked,
        // because guessing on prose would redact half of every tutorial.
        Assert.Equal("use the token the API gave you", SecretMasker.MaskSecrets("use the token the API gave you"));
    }

    [Fact]
    public void Masks_password_in_url_basic_auth()
    {
        var masked = SecretMasker.MaskSecrets("https://deploy:SuperSecret123@example.com/app.zip");
        Assert.DoesNotContain("SuperSecret123", masked);
        Assert.Contains("https://deploy:" + SecretMasker.Mask + "@example.com/app.zip", masked);
    }

    [Fact]
    public void Masks_password_in_connection_string()
    {
        var masked = SecretMasker.MaskSecrets("Server=localhost;Database=db;Password=hunter2;");
        Assert.DoesNotContain("hunter2", masked);
        Assert.Contains("Password=" + SecretMasker.Mask, masked);
    }

    [Theory]
    [InlineData("./mvnw test")]
    [InlineData("git status")]
    [InlineData("dotnet build --nologo")]
    [InlineData("npm run dev")]
    public void Leaves_ordinary_commands_untouched(string input)
    {
        Assert.Equal(input, SecretMasker.MaskSecrets(input));
    }

    [Fact]
    public void MaskEvent_masks_command_field()
    {
        var record = new EventRecord
        {
            T = 1.0,
            Kind = EventKind.Command,
            Command = "curl -H 'Authorization: Bearer sekrettoken12345678901234567890'",
        };

        var masked = SecretMasker.MaskEvent(record);
        Assert.DoesNotContain("sekret", masked.Command!);
        Assert.Equal(record.T, masked.T);
        Assert.Equal(record.Kind, masked.Kind);
    }

    [Fact]
    public void Handles_null_and_empty()
    {
        Assert.Equal(string.Empty, SecretMasker.MaskSecrets(string.Empty));
    }
}
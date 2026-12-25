using System.Text;
using ChatCore.Identity.Domain;
using ChatCore.Identity.Infrastructure;

namespace ChatCore.Identity.Tests;

/// <summary>BR-002 and the port PasswordHasher.</summary>
public sealed class PasswordTests
{
    private readonly Argon2PasswordHasher _hasher = new();

    [Theory]
    [InlineData(11, "TooShort")]
    [InlineData(12, null)]
    [InlineData(128, null)]
    [InlineData(129, "TooLong")]
    public void Length_is_counted_in_characters_and_not_in_UTF16_units(int length, string? problem)
    {
        var password = string.Concat(Enumerable.Repeat("🔑", length));

        Assert.Equal(problem, PasswordPolicy.Check(password)?.ToString());
    }

    [Fact]
    public void Same_Vietnamese_password_typed_in_two_ways_is_the_same()
    {
        const string Password = "mật khẩu của tôi";

        Assert.Equal(
            PasswordPolicy.Normalize(Password.Normalize(NormalizationForm.FormC)),
            PasswordPolicy.Normalize(Password.Normalize(NormalizationForm.FormD)));
    }

    [Fact]
    public void Text_that_is_not_made_of_characters_has_no_normal_form() =>
        Assert.Null(PasswordPolicy.Normalize("correct horse battery\ufffe"));

    [Fact]
    public void Hash_verifies_only_the_same_password_and_has_a_salt_of_its_own()
    {
        var first = _hasher.Hash("mật khẩu của tôi");
        var second = _hasher.Hash("mật khẩu của tôi");

        Assert.NotEqual(first, second);
        Assert.True(_hasher.Verify("mật khẩu của tôi", first));
        Assert.False(_hasher.Verify("mật khẩu của tôI", first));
    }

    [Fact]
    public void Hash_of_another_implementation_with_other_parameters_verifies()
    {
        // Computed with Konscious.Security.Cryptography.Argon2 1.3.1.
        const string Reference =
            "$argon2id$v=19$m=1024,t=3,p=1$AAECAwQFBgcICQoLDA0ODw$j5KhrMDAUJ5V1Xsr5wmlJQF0YfjynVEAjGoLJH8NF0g";

        Assert.True(_hasher.Verify("password", Reference));
        Assert.False(_hasher.Verify("Password", Reference));
    }

    [Theory]
    [InlineData("")]
    [InlineData("$2b$12$abcdefghijklmnopqrstuv")]
    [InlineData("$argon2id$v=19$m=256,t=2,p=4$AAECAwQFBgcICQoLDA0ODw$j5KhrMDAUJ5V1Xsr5wmlJQF0YfjynVEAjGoLJH8NF0g")]
    public void Hash_in_another_format_is_an_error_and_not_a_wrong_password(string hash)
    {
        Assert.Throws<FormatException>(() => _hasher.Verify("password", hash));
    }
}

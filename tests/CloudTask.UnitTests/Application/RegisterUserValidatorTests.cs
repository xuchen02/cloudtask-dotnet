using CloudTask.Application.Users;

namespace CloudTask.UnitTests.Application;

public sealed class RegisterUserValidatorTests
{
    private const string ValidPassword = "correct horse battery";

    private static readonly RegisterUserValidator Validator = new();

    [Fact]
    public void ValidRequest_Passes() =>
        Assert.True(Validator.Validate(new RegisterUserRequest("ana@example.com", ValidPassword, "Ana")).IsValid);

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void Password_LengthBetween12And128(int length, bool expectedValid)
    {
        var result = Validator.Validate(new RegisterUserRequest("ana@example.com", new string('x', length), "Ana"));

        Assert.Equal(expectedValid, result.IsValid);
        Assert.Equal(!expectedValid, result.Errors.Any(e => e.PropertyName == nameof(RegisterUserRequest.Password)));
    }

    [Fact]
    public void Password_NeedsNoSymbolsOrDigits()
    {
        // NIST SP 800-63B: no composition rules; a long passphrase is fine.
        Assert.True(Validator.Validate(new RegisterUserRequest("ana@example.com", "onlylowercaseletters", "Ana")).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-email")]
    public void Email_MustLookLikeAnEmail(string email)
    {
        var result = Validator.Validate(new RegisterUserRequest(email, ValidPassword, "Ana"));

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(RegisterUserRequest.Email));
    }

    [Fact]
    public void DisplayName_IsRequired()
    {
        var result = Validator.Validate(new RegisterUserRequest("ana@example.com", ValidPassword, " "));

        Assert.Contains(result.Errors, e => e.PropertyName == nameof(RegisterUserRequest.DisplayName));
    }
}
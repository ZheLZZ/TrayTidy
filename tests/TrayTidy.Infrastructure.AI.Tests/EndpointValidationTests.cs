using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class EndpointValidationTests
{
    private readonly EndpointValidator _validator = new();

    [Theory]
    [InlineData("http://localhost:11434/v1/chat/completions")]
    [InlineData("http://127.0.0.1:8080/v1/chat/completions")]
    [InlineData("http://[::1]:8080/v1/chat/completions")]
    public void Loopback_http_is_allowed(string endpoint) => Assert.True(_validator.Validate(endpoint, false).IsValid);

    [Fact]
    public void Confirmed_remote_https_is_allowed() =>
        Assert.True(_validator.Validate("https://models.example.com/v1/chat/completions", true).IsValid);

    [Theory]
    [InlineData("https://models.example.com")]
    [InlineData("https://models.example.com/v1")]
    public void Base_url_without_chat_completions_path_is_rejected(string endpoint)
    {
        var result = _validator.Validate(endpoint, true);

        Assert.False(result.IsValid);
        Assert.Contains("/chat/completions", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Remote_http_is_rejected() =>
        Assert.False(_validator.Validate("http://models.example.com/v1/chat/completions", true).IsValid);

    [Fact]
    public void Unconfirmed_remote_endpoint_is_rejected() =>
        Assert.False(_validator.Validate("https://models.example.com/v1/chat/completions", false).IsValid);

    [Fact]
    public void User_info_is_rejected() =>
        Assert.False(_validator.Validate("https://user:password@example.com/v1/chat/completions", true).IsValid);

    [Fact]
    public void Query_parameters_are_rejected_so_credentials_cannot_be_put_in_url() =>
        Assert.False(_validator.Validate("https://example.com/v1/chat/completions?key=value", true).IsValid);

    [Theory]
    [InlineData("ftp://localhost/model")]
    [InlineData("not a uri")]
    public void Invalid_protocol_or_uri_is_rejected(string endpoint) =>
        Assert.False(_validator.Validate(endpoint, true).IsValid);
}

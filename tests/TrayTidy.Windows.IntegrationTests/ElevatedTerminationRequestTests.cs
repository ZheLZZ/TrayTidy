using System.IO;
using TrayTidy.App.Services;

namespace TrayTidy.Windows.IntegrationTests;

public sealed class ElevatedTerminationRequestTests
{
    [Fact]
    public void Request_hash_detects_content_replacement()
    {
        const string original = "{\"processId\":123,\"allowForceKill\":true}";
        var hash = ElevatedTerminationService.ComputeHash(original);

        Assert.True(ElevatedTerminationService.HasExpectedHash(original, hash));
        Assert.False(ElevatedTerminationService.HasExpectedHash(
            "{\"processId\":456,\"allowForceKill\":true}", hash));
        Assert.False(ElevatedTerminationService.HasExpectedHash(original, "not-a-hash"));
    }

    [Fact]
    public void Elevated_request_arguments_require_a_valid_sha256_hash()
    {
        var path = Path.Combine(Path.GetTempPath(), "TrayTidy.Tests", "request.json");
        var hash = ElevatedTerminationService.ComputeHash("request");

        Assert.True(ElevatedTerminationService.TryGetRequest(
            ["--elevated-force-request", path, hash], out var parsedPath, out var parsedHash));
        Assert.Equal(Path.GetFullPath(path), parsedPath);
        Assert.Equal(hash, parsedHash);
        Assert.False(ElevatedTerminationService.TryGetRequest(
            ["--elevated-force-request", path, "invalid"], out _, out _));
        Assert.False(ElevatedTerminationService.TryGetRequest(
            ["--elevated-force-request", path], out _, out _));
    }
}

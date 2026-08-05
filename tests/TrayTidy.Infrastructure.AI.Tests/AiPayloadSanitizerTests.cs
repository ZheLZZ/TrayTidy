using System.Text.Json;
using TrayTidy.Core;
using TrayTidy.Infrastructure.AI;

namespace TrayTidy.Infrastructure.AI.Tests;

public sealed class AiPayloadSanitizerTests
{
    [Fact]
    public void Serialized_descriptor_excludes_paths_user_pid_app_key_and_api_key()
    {
        var sanitizer = new AiPayloadSanitizer(timeProvider: new FixedTimeProvider(AiTestData.Now));
        var request = sanitizer.Build(AiTestData.Group(), "a1");
        var json = JsonSerializer.Serialize(request.Descriptor, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        Assert.DoesNotContain(@"C:\Users", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("zzlqx", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("4321", json, StringComparison.Ordinal);
        Assert.DoesNotContain(request.AppKey, json, StringComparison.Ordinal);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sample.exe", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Control_characters_and_oversized_fields_are_removed_or_truncated()
    {
        var processes = Enumerable.Range(1, 20).Select(index => new ProcessSnapshot
        {
            Identity = new ProcessIdentity(5000 + index, AiTestData.Now.AddHours(-1)),
            ProcessName = $"process-{index}\u0001-{new string('x', 100)}",
            SessionId = 1,
            ExecutablePath = $@"C:\Apps\Process{index}\process-{index}.exe",
            ProductName = new string('p', 300) + "\u0002",
            FileDescription = new string('d', 500),
            CompanyName = new string('c', 300),
            IdentityReadable = true
        }).ToList();
        var request = new AiPayloadSanitizer(timeProvider: new FixedTimeProvider(AiTestData.Now))
            .Build(AiTestData.Group(processes: processes), "a1");

        Assert.DoesNotContain(request.Descriptor.ProcessFileNames, value => value.Any(char.IsControl));
        Assert.True(request.Descriptor.ProcessFileNames.Count <= 12);
        Assert.All(request.Descriptor.ProcessFileNames, value => Assert.True(value.Length <= 80));
        Assert.True(request.Descriptor.ProductName!.Length <= 120);
        Assert.True(request.Descriptor.FileDescription!.Length <= 240);
    }
}

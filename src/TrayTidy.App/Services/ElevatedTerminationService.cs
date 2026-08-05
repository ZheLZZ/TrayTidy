using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using TrayTidy.Core;
using TrayTidy.Persistence;

namespace TrayTidy.App.Services;

internal sealed class ElevatedTerminationService : IElevatedTerminationService
{
    private const string RequestArgument = "--elevated-force-request";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly LocalDataPaths _paths;

    public ElevatedTerminationService(LocalDataPaths paths) => _paths = paths;

    public async Task<TerminationResult> TerminateAsAdministratorAsync(
        ApplicationGroup application,
        CancellationToken cancellationToken = default)
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
            return new TerminationResult(TerminationResultCode.Failed,
                "找不到当前程序路径，无法请求管理员权限。");

        var requestDirectory = Path.Combine(_paths.RootDirectory, "elevation");
        Directory.CreateDirectory(requestDirectory);
        var requestPath = Path.Combine(requestDirectory, $"{Guid.NewGuid():N}.request.json");
        var responsePath = GetResponsePath(requestPath);

        try
        {
            var request = new ElevatedForceRequest(application);
            var requestJson = JsonSerializer.Serialize(request, JsonOptions);
            var requestHash = ComputeHash(requestJson);
            await WriteNewTextAsync(requestPath, requestJson, cancellationToken);

            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden
            };
            startInfo.ArgumentList.Add(RequestArgument);
            startInfo.ArgumentList.Add(requestPath);
            startInfo.ArgumentList.Add(requestHash);

            Process? process;
            try
            {
                process = Process.Start(startInfo);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return new TerminationResult(TerminationResultCode.AccessDenied,
                    "已取消管理员权限请求，未终止进程。");
            }
            catch (Win32Exception ex)
            {
                return new TerminationResult(TerminationResultCode.AccessDenied,
                    $"无法请求管理员权限：{ex.Message}");
            }

            if (process is null)
                return new TerminationResult(TerminationResultCode.Failed,
                    "管理员权限进程未能启动，未终止进程。");

            using (process)
                await process.WaitForExitAsync(cancellationToken);

            if (!File.Exists(responsePath))
                return new TerminationResult(TerminationResultCode.Failed,
                    "管理员权限操作没有返回结果，未确认进程已终止。");

            var responseJson = await File.ReadAllTextAsync(responsePath, cancellationToken);
            var response = JsonSerializer.Deserialize<ElevatedForceResponse>(responseJson, JsonOptions);
            return response is null
                ? new TerminationResult(TerminationResultCode.Failed, "无法读取管理员权限操作结果。")
                : new TerminationResult(response.Code, response.Message, response.RemainingProcesses);
        }
        catch (OperationCanceledException)
        {
            return new TerminationResult(TerminationResultCode.Failed, "管理员权限操作已取消。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new TerminationResult(TerminationResultCode.Failed,
                $"管理员权限操作失败：{ex.GetType().Name}");
        }
        finally
        {
            TryDelete(requestPath);
            TryDelete(responsePath);
        }
    }

    internal static bool TryGetRequest(IReadOnlyList<string> arguments, out string requestPath,
        out string expectedHash)
    {
        requestPath = string.Empty;
        expectedHash = string.Empty;
        if (arguments.Count != 3 ||
            !arguments[0].Equals(RequestArgument, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(arguments[1]) ||
            string.IsNullOrWhiteSpace(arguments[2]))
            return false;

        try
        {
            var hashBytes = Convert.FromHexString(arguments[2]);
            if (hashBytes.Length != SHA256.HashSizeInBytes) return false;
            requestPath = Path.GetFullPath(arguments[1]);
            expectedHash = arguments[2];
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    internal static async Task ProcessRequestAsync(IServiceProvider services, string requestPath,
        string expectedHash)
    {
        var paths = services.GetRequiredService<LocalDataPaths>();
        if (!IsPathInside(requestPath, Path.Combine(paths.RootDirectory, "elevation")))
            return;

        var responsePath = GetResponsePath(requestPath);
        TerminationResult result;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            if (!principal.IsInRole(WindowsBuiltInRole.Administrator))
            {
                result = new TerminationResult(TerminationResultCode.AccessDenied,
                    "管理员权限未生效，未终止进程。");
            }
            else
            {
                var json = await File.ReadAllTextAsync(requestPath);
                if (!HasExpectedHash(json, expectedHash))
                {
                    result = new TerminationResult(TerminationResultCode.Failed,
                        "管理员权限请求已发生变化，未终止任何进程。");
                }
                else
                {
                    var request = JsonSerializer.Deserialize<ElevatedForceRequest>(json, JsonOptions);
                    if (request?.Application is null || !request.Application.Rule.AllowForceKill)
                    {
                        result = new TerminationResult(TerminationResultCode.Failed,
                            "管理员权限请求内容无效，未终止进程。");
                    }
                    else
                    {
                        var termination = services.GetRequiredService<IApplicationTerminationService>();
                        result = await termination.TerminateAsync(request.Application, TerminationMode.ForceTree);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            result = new TerminationResult(TerminationResultCode.Failed,
                $"管理员权限操作失败：{ex.GetType().Name}");
        }

        finally
        {
            // The elevated process also owns request cleanup in case the caller exits early.
            TryDelete(requestPath);
        }

        var response = new ElevatedForceResponse(result.Code, result.Message, result.RemainingProcesses);
        try
        {
            await WriteNewTextAsync(responsePath, JsonSerializer.Serialize(response, JsonOptions));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An existing response path is treated as tampering or a stale request. Never overwrite it elevated.
        }
    }

    private static string GetResponsePath(string requestPath) => requestPath + ".response.json";

    internal static string ComputeHash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    internal static bool HasExpectedHash(string content, string expectedHash)
    {
        try
        {
            var expected = Convert.FromHexString(expectedHash);
            var actual = SHA256.HashData(Encoding.UTF8.GetBytes(content));
            return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static async Task WriteNewTextAsync(string path, string content,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            4096, FileOptions.Asynchronous | FileOptions.WriteThrough);
        await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    private static bool IsPathInside(string path, string directory)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var fullDirectory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) +
                                Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record ElevatedForceRequest(ApplicationGroup Application);
    private sealed record ElevatedForceResponse(
        TerminationResultCode Code,
        string Message,
        IReadOnlyList<ProcessIdentity>? RemainingProcesses);
}

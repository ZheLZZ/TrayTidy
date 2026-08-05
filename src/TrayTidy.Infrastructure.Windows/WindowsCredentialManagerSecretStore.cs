using System.ComponentModel;
using System.Runtime.InteropServices;
using TrayTidy.Core;

namespace TrayTidy.Infrastructure.Windows;

public sealed class WindowsCredentialManagerSecretStore : IAiSecretStore
{
    public const string CredentialTargetName = "TrayTidy/AiAdvisorApiKey";
    private const int CredentialTypeGeneric = 1;
    private const int CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaximumApiKeyLength = 1024;

    public Task<string?> GetApiKeyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredRead(CredentialTargetName, CredentialTypeGeneric, 0, out var credentialPointer))
        {
            if (Marshal.GetLastWin32Error() == ErrorNotFound) return Task.FromResult<string?>(null);
            throw CreateCredentialException();
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
            if (credential.CredentialBlob == nint.Zero || credential.CredentialBlobSize == 0)
                return Task.FromResult<string?>(null);
            var apiKey = Marshal.PtrToStringUni(
                credential.CredentialBlob,
                checked((int)credential.CredentialBlobSize / sizeof(char)));
            return Task.FromResult<string?>(apiKey);
        }
        finally
        {
            CredFree(credentialPointer);
        }
    }

    public async Task<bool> HasApiKeyAsync(CancellationToken cancellationToken = default) =>
        !string.IsNullOrEmpty(await GetApiKeyAsync(cancellationToken).ConfigureAwait(false));

    public Task SaveApiKeyAsync(string apiKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(apiKey);
        apiKey = apiKey.Trim();
        if (apiKey.Length == 0) return DeleteApiKeyAsync(cancellationToken);
        if (apiKey.Length > MaximumApiKeyLength || apiKey.Any(char.IsControl))
            throw new ArgumentException("模型凭据格式无效。", nameof(apiKey));

        var blob = Marshal.StringToCoTaskMemUni(apiKey);
        try
        {
            var credential = new NativeCredential
            {
                Type = CredentialTypeGeneric,
                TargetName = CredentialTargetName,
                CredentialBlobSize = checked((uint)(apiKey.Length * sizeof(char))),
                CredentialBlob = blob,
                Persist = CredentialPersistLocalMachine,
                UserName = "TrayTidy"
            };
            if (!CredWrite(ref credential, 0)) throw CreateCredentialException();
            return Task.CompletedTask;
        }
        finally
        {
            for (var index = 0; index < apiKey.Length; index++) Marshal.WriteInt16(blob, index * 2, 0);
            Marshal.FreeCoTaskMem(blob);
        }
    }

    public Task DeleteApiKeyAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CredDelete(CredentialTargetName, CredentialTypeGeneric, 0) &&
            Marshal.GetLastWin32Error() != ErrorNotFound)
            throw CreateCredentialException();
        return Task.CompletedTask;
    }

    private static InvalidOperationException CreateCredentialException()
    {
        var error = new Win32Exception(Marshal.GetLastWin32Error());
        return new InvalidOperationException($"无法访问 Windows Credential Manager（错误 {error.NativeErrorCode}）。");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string? TargetName;
        public string? Comment;
        public long LastWritten;
        public uint CredentialBlobSize;
        public nint CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("Advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, int type, int reservedFlag, out nint credentialPointer);

    [DllImport("Advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite([In] ref NativeCredential credential, uint flags);

    [DllImport("Advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("Advapi32.dll")]
    private static extern void CredFree(nint buffer);
}

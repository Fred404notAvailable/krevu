using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Krevu.Api.Logging;

namespace Krevu.Api.Secrets;

/// <summary>
/// Where secrets (model keys) are kept. Nothing else in the API holds them, and no
/// endpoint returns them: the model-key endpoint only writes.
/// </summary>
public interface ISecretStore
{
    void Write(string name, string value);
    /// <summary>For the worker's use in a later phase. Never called by an endpoint.</summary>
    string? Read(string name);
    bool Delete(string name);
}

/// <summary>For tests and for machines without a credential store.</summary>
public sealed class InMemorySecretStore : ISecretStore
{
    private readonly ConcurrentDictionary<string, string> _values = new();

    public void Write(string name, string value)
    {
        _values[name] = value;
        Redactor.AddSecret(value);
    }

    public string? Read(string name) => _values.TryGetValue(name, out var v) ? v : null;

    public bool Delete(string name)
    {
        if (!_values.TryRemove(name, out var v)) return false;
        Redactor.ForgetSecret(v);
        return true;
    }

    public int Count => _values.Count;
}

/// <summary>
/// File-backed secret store for Linux/container deployments where Windows Credential Manager
/// is unavailable. Stores secrets in <c>secrets.json</c> inside <c>DataDir</c> with owner-only
/// permissions (0600 on Unix) and registers every secret with <see cref="Redactor"/>.
/// </summary>
public sealed class FileSecretStore : ISecretStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public FileSecretStore(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        _path = Path.Combine(dataDir, "secrets.json");
    }

    public void Write(string name, string value)
    {
        lock (_gate)
        {
            var dict = Load();
            dict[name] = value;
            Save(dict);
            Redactor.AddSecret(value);
        }
    }

    public string? Read(string name)
    {
        lock (_gate)
        {
            if (!Load().TryGetValue(name, out var value)) return null;
            Redactor.AddSecret(value);
            return value;
        }
    }

    public bool Delete(string name)
    {
        lock (_gate)
        {
            var dict = Load();
            if (!dict.Remove(name, out var old)) return false;
            Save(dict);
            Redactor.ForgetSecret(old);
            return true;
        }
    }

    private Dictionary<string, string> Load()
    {
        if (!File.Exists(_path)) return new Dictionary<string, string>(StringComparer.Ordinal);
        var json = File.ReadAllText(_path);
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(json)
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
    }

    private void Save(Dictionary<string, string> dict)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(dict);
        File.WriteAllText(_path, json);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}

/// <summary>Windows Credential Manager, generic credentials, one per name, for this user on this machine.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsCredentialStore : ISecretStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    public void Write(string name, string value)
    {
        var blob = Encoding.Unicode.GetBytes(value);
        var ptr = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, ptr, blob.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = name,
                CredentialBlobSize = blob.Length,
                CredentialBlob = ptr,
                Persist = CredPersistLocalMachine,
                UserName = "krevu",
            };
            if (!CredWrite(ref cred, 0))
                throw new InvalidOperationException($"Could not store the secret (Windows error {Marshal.GetLastWin32Error()}).");
            Redactor.AddSecret(value);
        }
        finally
        {
            // Do not leave the secret in freed memory.
            Marshal.Copy(new byte[blob.Length], 0, ptr, blob.Length);
            Marshal.FreeHGlobal(ptr);
        }
    }

    public string? Read(string name)
    {
        if (!CredRead(name, CredTypeGeneric, 0, out var ptr))
        {
            var err = Marshal.GetLastWin32Error();
            return err == ErrorNotFound ? null : throw new InvalidOperationException($"Could not read the secret (Windows error {err}).");
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlobSize == 0) return "";
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            var value = Encoding.Unicode.GetString(bytes);
            Redactor.AddSecret(value);
            return value;
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public bool Delete(string name)
    {
        if (CredDelete(name, CredTypeGeneric, 0)) return true;
        var err = Marshal.GetLastWin32Error();
        return err == ErrorNotFound ? false : throw new InvalidOperationException($"Could not delete the secret (Windows error {err}).");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}

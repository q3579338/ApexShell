using System.Security.Cryptography;

namespace SshWorkbench.Core;

public enum HostKeyDecision { Cancel, Once, Save }

public sealed record HostIdentity(string Host, int Port, string Algorithm, string Fingerprint)
{
    public string Endpoint => Host.Contains(':') && !Host.StartsWith('[') ? $"[{Host}]:{Port}" : $"{Host}:{Port}";

    public static string Sha256(byte[] hostKey) =>
        "SHA256:" + Convert.ToBase64String(SHA256.HashData(hostKey)).TrimEnd('=');
}

public sealed class HostPinException(HostIdentity identity, string? previous) : IOException(
    previous is null
        ? CoreMessages.F($"主机指纹尚未确认。\n{identity.Endpoint}  {identity.Fingerprint}")
        : CoreMessages.F($"主机指纹已变化，连接已停止。\n原指纹  {previous}\n新指纹  {identity.Fingerprint}"))
{
    public HostIdentity Identity { get; } = identity;
    public string? PreviousFingerprint { get; } = previous;
}

public sealed class HostPins(string directory, PortableVault? vault = null)
{
    private readonly string path = Path.Combine(directory, vault == null ? "host-keys.json" : "host-keys.apx");
    private static readonly object gate = new();

    private static string Key(string host, int port) => $"{host.Trim().ToLowerInvariant()}:{port}";

    public string? Get(string host, int port)
    {
        lock (gate) return (JsonFile.Read<Dictionary<string, string>>(path, vault) ?? []).GetValueOrDefault(Key(host, port));
    }

    // Existing non-interactive clients can only approve previously unknown keys.
    internal static Func<HostIdentity, string?, HostKeyDecision> FirstUseOnly(Func<HostIdentity, bool>? approve) =>
        (identity, previous) => previous == null && approve?.Invoke(identity) == true
            ? HostKeyDecision.Save : HostKeyDecision.Cancel;

    public bool Verify(HostIdentity identity, Func<HostIdentity, bool>? approve) =>
        VerifyInteractive(identity, FirstUseOnly(approve), CancellationToken.None);

    internal bool VerifyInteractive(HostIdentity identity, Func<HostIdentity, string?, HostKeyDecision>? decide,
        CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        var previous = Get(identity.Host, identity.Port);
        if (previous == identity.Fingerprint) return true;
        var decision = decide?.Invoke(identity, previous);
        if (decision is not (HostKeyDecision.Once or HostKeyDecision.Save) || token.IsCancellationRequested) return false;
        if (decision == HostKeyDecision.Once) return true;

        // Never hold the file lock while waiting for the user's decision. Don't overwrite
        // another tab's update or remove the old pin before the replacement is committed.
        lock (gate)
        {
            var data = JsonFile.Read<Dictionary<string, string>>(path, vault) ?? [];
            var key = Key(identity.Host, identity.Port);
            string? current = data.GetValueOrDefault(key);
            if (token.IsCancellationRequested) return false;
            if (current == identity.Fingerprint) return true;
            if (current != previous) return false;
            data[key] = identity.Fingerprint;
            JsonFile.Write(path, data, vault);
            return true;
        }
    }

    public void Forget(string host, int port)
    {
        lock (gate)
        {
            var data = JsonFile.Read<Dictionary<string, string>>(path, vault) ?? [];
            if (data.Remove(Key(host, port))) JsonFile.Write(path, data, vault);
        }
    }

    public void CopyTo(HostPins target)
    {
        lock (gate)
        {
            var data = JsonFile.Read<Dictionary<string, string>>(path, vault);
            if (data != null) JsonFile.Write(target.path, data, target.Protection);
        }
    }

    private PortableVault? Protection => vault;
}

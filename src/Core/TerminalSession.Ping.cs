using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Renci.SshNet.Common;

namespace SshWorkbench.Core;

internal enum PingState
{
    Reply, NoReply, Unreachable, InvalidHost, ResolveFailed, MissingPing, PermissionDenied,
    ExecDisabled, Disconnected, TimedOut, ExecFailed, Unavailable
}

internal readonly record struct PingSample(PingState State, double Milliseconds = 0);

internal static class PingProbe
{
    // Produce only a canonical unicast IP or an ASCII DNS name. Never quote raw profile text.
    internal static string? Host(string value)
    {
        if (value.Length is 0 or > 255 || value.Any(c => char.IsControl(c) || char.IsWhiteSpace(c))) return null;
        if (value.StartsWith('[') && value.EndsWith(']') && value.Contains(':')) value = value[1..^1];
        if (IPAddress.TryParse(value, out var ip))
        {
            if (!Unicast(ip) || value.Any(c => !char.IsAsciiHexDigit(c) && c is not (':' or '.')) ||
                (ip.AddressFamily == AddressFamily.InterNetwork && ip.ToString() != value)) return null;
            return ip.ToString();
        }
        string ascii;
        try { ascii = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(value); }
        catch (ArgumentException) { return null; }
        var name = ascii.EndsWith('.') ? ascii[..^1] : ascii;
        if (name.Length is 0 or > 253 || name.All(c => char.IsAsciiDigit(c) || c == '.') ||
            name.Split('.').Any(p => p.Length is 0 or > 63 || p[0] == '-' || p[^1] == '-' ||
                p.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-'))) return null;
        return ascii;
    }

    private static bool Unicast(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        return ip.AddressFamily == AddressFamily.InterNetwork
            ? ip.GetAddressBytes()[0] is > 0 and < 224
            : !ip.IsIPv6Multicast && !ip.Equals(IPAddress.IPv6Any);
    }

    internal static async Task<PingSample> LocalAsync(string target, CancellationToken token)
    {
        if (Host(target) is not { } host) return new(PingState.InvalidHost);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, deadline.Token).ConfigureAwait(false);
            var ip = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && Unicast(a))
                ?? addresses.FirstOrDefault(Unicast);
            if (ip == null) return new(PingState.ResolveFailed);
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, TimeSpan.FromSeconds(2), new byte[32], null, deadline.Token)
                .ConfigureAwait(false);
            return reply.Status switch
            {
                IPStatus.Success => new(PingState.Reply, reply.RoundtripTime),
                IPStatus.TimedOut => new(PingState.NoReply),
                IPStatus.DestinationHostUnreachable or IPStatus.DestinationNetworkUnreachable or
                    IPStatus.DestinationUnreachable => new(PingState.Unreachable),
                _ => new(PingState.Unavailable)
            };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(PingState.TimedOut); }
        catch (SocketException) { return new(PingState.ResolveFailed); }
        catch (UnauthorizedAccessException) { return new(PingState.PermissionDenied); }
        catch (PingException) { return new(PingState.Unavailable); }
    }

    // A remote failure is not evidence of packet loss. Require an actual one-packet summary.
    internal static PingSample Parse(int? exit, string output, string error)
    {
        if (exit == 127) return new(PingState.MissingPing);
        if (output.Length > 8192 || error.Length > 8192) return new(PingState.ExecFailed);
        if (exit == 0)
        {
            var match = Regex.Match(output, @"\btime\s*=\s*(\d{1,8}(?:\.\d{1,9})?)\s*ms\b");
            if (match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double ms)) return new(PingState.Reply, ms);
        }
        var text = output + "\n" + error;
        bool Has(string fragment) => text.Contains(fragment, StringComparison.OrdinalIgnoreCase);
        if (exit == 126 || Has("permission denied") || Has("not permitted")) return new(PingState.PermissionDenied);
        if (Has("unknown host") || Has("bad address") || Has("name or service not known") ||
            Has("name resolution") || Has("cannot resolve")) return new(PingState.ResolveFailed);
        if (Has(" unreachable") || Has("no route") || Has("time to live exceeded")) return new(PingState.Unreachable);
        if (exit == 1 && string.IsNullOrWhiteSpace(error) && !Has(" errors") && !Has(" failed") &&
            Regex.IsMatch(output, @"\b1 packets? transmitted,\s*0 (?:packets? )?received,\s*100(?:\.0+)?% packet loss\b"))
            return new(PingState.NoReply);
        return new(PingState.ExecFailed);
    }
}

public sealed partial class TerminalSession
{
    internal PingState? PingBlocked => Volatile.Read(ref closed) != 0 || sessionToken.IsCancellationRequested
        ? PingState.Disconnected : !execChannelEnabled ? PingState.ExecDisabled : null;

    internal async Task<PingSample> PingAsync(string target, CancellationToken token)
    {
        if (PingBlocked is { } reason) return new(reason);
        if (PingProbe.Host(target) is not { } host) return new(PingState.InvalidHost);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
        request.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            request.Token.ThrowIfCancellationRequested();
            using var command = client.CreateCommand($"LC_ALL=C ping -n -c 1 -W 2 '{host}'");
            command.CommandTimeout = TimeSpan.FromSeconds(4);
            await command.ExecuteAsync(request.Token).ConfigureAwait(false);
            request.Token.ThrowIfCancellationRequested();
            return PingProbe.Parse(command.ExitStatus, command.Result, command.Error);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SshException or IOException or
            ObjectDisposedException or InvalidOperationException or SocketException or TimeoutException)
        {
            token.ThrowIfCancellationRequested();
            if (PingBlocked is { } blocked) return new(blocked);
            if (ex is SshConnectionException or ObjectDisposedException) return new(PingState.Disconnected);
            if (request.IsCancellationRequested || ex is TimeoutException or SshOperationTimeoutException or OperationCanceledException)
                return new(PingState.TimedOut);
            return new(PingState.ExecFailed);
        }
    }
}

using System.Globalization;

namespace SshWorkbench.Core;

public sealed record ProcessInfo(int Id, double Cpu, double Memory, string StartTime, string Name, long ResidentBytes = -1);
public sealed record NetworkCounters(string Name, long Received, long Sent);
public sealed record MountInfo(string Name, long Capacity, long Free);
public sealed record SystemSnapshot(DateTime Sampled, long Total, long Idle, long MemoryBytes, long AvailableBytes,
    long DiskBytes, long DiskUsed, long Received, long Sent, IReadOnlyList<ProcessInfo> Processes, long Uptime = -1, string Load = "—",
    long SwapTotal = -1, long SwapFree = -1, IReadOnlyList<MountInfo>? Mounts = null, IReadOnlyList<NetworkCounters>? Interfaces = null);

public static class LinuxMonitor
{
    public const string Probe = """
        export LC_ALL=C
        if [ ! -r /proc/stat ] || [ ! -r /proc/meminfo ]; then echo 'Linux /proc is unavailable' >&2; exit 1; fi
        awk '/^cpu / { t=0; for(i=2;i<=9;i++) t+=$i; printf "cpu %.0f %.0f\n",t,$5+$6; exit }' /proc/stat
        awk '/^MemTotal:/ {t=$2} /^MemAvailable:/ {a=$2} /^MemFree:/ {f=$2} END { printf "mem %.0f %.0f\n",t*1024,(a?a:f)*1024 }' /proc/meminfo
        df -Pk / | awk 'NR==2 {printf "disk %.0f %.0f\n",$2*1024,$3*1024}'
        awk -F '[: ]+' 'NR>2 {sub(/^[ ]+/,""); if ($1!="lo") {rx+=$2; tx+=$10}} END {printf "net %.0f %.0f\n",rx,tx}' /proc/net/dev
        awk '{printf "up %.0f\n", $1}' /proc/uptime
        awk '{print "load",$1,$2,$3}' /proc/loadavg
        awk '/^SwapTotal:/ {t=$2} /^SwapFree:/ {f=$2} END {printf "swap %.0f %.0f\n",t*1024,f*1024}' /proc/meminfo
        awk -F '[: ]+' 'NR>2 {sub(/^[ ]+/,""); if ($1!="lo") printf "nic %s %.0f %.0f\n",$1,$2,$10}' /proc/net/dev
        df -Pkl | awk 'NR>1 && $6 !~ "^/snap/" {printf "mount %.0f %.0f %s\n",$2*1024,$4*1024,$6}' | head -n 80
        ps -eo pid=,pcpu=,pmem=,rss=,lstart=,comm= --sort=-pcpu | head -n 1000
        """;

    public static SystemSnapshot Parse(string output)
    {
        var lines = output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 4) throw new InvalidDataException(CoreMessages.T("需要 Linux 的 /proc、df 和 ps。"));
        (long, long) Pair(int index, string name)
        {
            var fields = lines[index].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 3 || fields[0] != name || !long.TryParse(fields[1], out var first) ||
                !long.TryParse(fields[2], out var second)) throw new InvalidDataException(CoreMessages.T("无法读取 Linux 资源统计。"));
            return (first, second);
        }
        var (total, idle) = Pair(0, "cpu");
        var (memory, available) = Pair(1, "mem");
        var (disk, used) = Pair(2, "disk");
        var (received, sent) = Pair(3, "net");
        var processes = new List<ProcessInfo>();
        long uptime = -1, swapTotal = -1, swapFree = -1;
        string load = "—";
        List<MountInfo> mounts = [];
        List<NetworkCounters> interfaces = [];
        foreach (var line in lines.Skip(4))
        {
            var fields = line.Split(' ', 9, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (fields is ["nic", var nic, var rx, var tx] && long.TryParse(rx, out var inbound) && long.TryParse(tx, out var outbound))
            { interfaces.Add(new(nic, inbound, outbound)); continue; }
            if (fields is ["up", var up] && long.TryParse(up, out long seconds)) { uptime = seconds; continue; }
            if (fields is ["load", var one, var five, var fifteen]) { load = $"{one}  {five}  {fifteen}"; continue; }
            if (fields is ["swap", var swap, var remaining] && long.TryParse(swap, out var st) && long.TryParse(remaining, out var sf))
            { swapTotal = st; swapFree = sf; continue; }
            if (fields is ["mount", var cap, var free, var path] && long.TryParse(cap, out var bytes) && long.TryParse(free, out var availableSpace))
            { mounts.Add(new MountInfo(path, bytes, availableSpace)); continue; }
            if (fields.Length != 9 || !int.TryParse(fields[0], out int id) ||
                !double.TryParse(fields[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var cpu) ||
                !double.TryParse(fields[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var percent)) continue;
            if (long.TryParse(fields[3], out var rss))
            {
                var tail = fields[8].Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                if (tail.Length == 2)
                    processes.Add(new(id, cpu, percent, string.Join(" ", fields[4..8]) + " " + tail[0], tail[1], rss * 1024));
            }
            else processes.Add(new(id, cpu, percent, string.Join(" ", fields[3..8]), fields[8]));
        }
        return new SystemSnapshot(DateTime.UtcNow, total, idle, memory, available, disk, used, received, sent, processes, uptime, load, swapTotal, swapFree, mounts, interfaces);
    }

    internal static string TerminateCommand(ProcessInfo process)
    {
        if (process.Id <= 1 || !DateTime.TryParseExact(process.StartTime, "ddd MMM d HH:mm:ss yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var started))
            throw new ArgumentException(CoreMessages.T("进程标识无效，请刷新列表。"));
        var expected = started.ToString("ddd MMM d HH:mm:ss yyyy", CultureInfo.InvariantCulture);
        return $"export LC_ALL=C; current=$(ps -p {process.Id} -o lstart= | awk '{{$1=$1;print}}'); " +
               $"[ \"$current\" = '{expected}' ] || {{ echo 'Process has changed' >&2; exit 1; }}; kill -TERM {process.Id}";
    }
}

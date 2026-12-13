using SshWorkbench.Core;
using System.Windows;
using System.Windows.Controls;

namespace SshWorkbench.Desktop;

// Measure the name at its final available width, including on the first frame of the popup.
// A second star-sized grid can measure the text at half width and leave it ellipsized after arrange.
public sealed class TreeLabelInset : Decorator
{
    public static readonly DependencyProperty IndentProperty = DependencyProperty.Register(
        nameof(Indent), typeof(double), typeof(TreeLabelInset),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double Indent { get => (double)GetValue(IndentProperty); set => SetValue(IndentProperty, value); }

    private double Inset(double width) => Math.Min(Indent, Math.Max(0, width - 72));

    protected override Size MeasureOverride(Size available)
    {
        if (Child is null) return default;
        var left = Inset(available.Width);
        Child.Measure(new Size(available.Width - left, available.Height));
        return new Size(left + Child.DesiredSize.Width, Child.DesiredSize.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var left = Inset(finalSize.Width);
        Child?.Arrange(new Rect(left, 0, finalSize.Width - left, finalSize.Height));
        return finalSize;
    }
}

public sealed class ServerTreeNode(ServerGroup? group, ServerProfile? server, IReadOnlyList<ServerTreeNode> children) : System.ComponentModel.INotifyPropertyChanged
{
    public ServerGroup? Group { get; } = group;
    public ServerProfile? Server { get; } = server;
    public IReadOnlyList<ServerTreeNode> Children { get; } = children;
    private bool expanded;
    private bool marked;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public bool IsMarked
    {
        get => marked;
        internal set { if (marked == value) return; marked = value; PropertyChanged?.Invoke(this, new(nameof(IsMarked))); }
    }
    public bool IsExpanded
    {
        get => expanded;
        set { if (expanded == value) return; expanded = value; PropertyChanged?.Invoke(this, new(nameof(IsExpanded))); }
    }
    public int Depth { get; init; }
    public System.Windows.Thickness Indent => new(Math.Min(Depth, 12) * 17, 0, 0, 0);
    public bool IsDeleted { get; init; }
    public bool NeedsKey { get; private set; }
    public string Info { get; private set; } = "";
    internal void RefreshKey(IReadOnlyDictionary<Guid, SshKeyInfo>? keys)
    {
        if (Server is not { } server) return;
        var key = server.ManagedKeyId is Guid id ? keys?.GetValueOrDefault(id) : null;
        NeedsKey = !IsDeleted && server.Protocol == ProtocolKind.Ssh && server.Authentication == AuthenticationKind.PrivateKey &&
            (server.ManagedKeyId.HasValue ? key == null : string.IsNullOrWhiteSpace(server.KeyPath));
        Info = IsDeleted ? Ui.T("已删除") : server.ImportNote is { } note ? Ui.ImportNote(note) : server.Notes ?? key?.Name ?? "";
        PropertyChanged?.Invoke(this, new(nameof(NeedsKey)));
        PropertyChanged?.Invoke(this, new(nameof(Info)));
    }
    public string Name => Group?.Name ?? Server!.Name;
    public bool IsGroup => Group is not null;
    public bool IsDesktop => Server?.Protocol == ProtocolKind.Rdp;
    public string Subtitle => Server?.Endpoint ?? "";
    public int Count { get; } = server is null ? children.Sum(node => node.Count) : 1;
    public string CountText => IsGroup ? Count.ToString() : "";
    public string Tooltip => IsGroup ? Name : $"{Name}\n{Subtitle}";
}

public sealed record ConnectionRow(ServerProfile Server, string GroupName)
{
    public string Name => Server.Name;
    public bool IsDesktop => Server.Protocol == ProtocolKind.Rdp;
    public string Protocol => IsDesktop ? "RDP" : "SSH";
    public string Endpoint => Server.Endpoint;
    public string Username => Server.Username;
}

internal sealed class ConnectionIndex
{
    public IReadOnlyList<ServerTreeNode> Roots { get; }

    public ConnectionIndex(Workspace workspace, string filter, ProtocolKind? protocol = null, bool showDeleted = false,
        IReadOnlyDictionary<Guid, SshKeyInfo>? keys = null)
    {
        var roots = BuildTree(workspace.Groups.ToLookup(group => group.ParentId),
            workspace.Servers.Where(MatchesProtocol).ToLookup(server => server.GroupId), deleted: false);
        if (showDeleted)
        {
            var groups = workspace.DeletedGroups.DistinctBy(group => group.Id).ToDictionary(group => group.Id);
            Guid? DeletedParent(Guid id, Guid? parent) =>
                parent is Guid key && groups.ContainsKey(key) && workspace.SameRemoval(id, key) ? key : null;

            // Break a corrupt parent loop at one edge so the entire branch remains reachable.
            var parents = new Dictionary<Guid, Guid?>();
            var path = new HashSet<Guid>();
            foreach (var start in groups.Values)
            {
                path.Clear();
                var group = start;
                while (parents.TryAdd(group.Id, null))
                {
                    path.Add(group.Id);
                    if (DeletedParent(group.Id, group.ParentId) is not Guid parent || path.Contains(parent)) break;
                    parents[group.Id] = parent;
                    group = groups[parent];
                }
            }
            roots.AddRange(BuildTree(workspace.DeletedGroups.ToLookup(group => parents[group.Id]),
                workspace.DeletedServers.Where(MatchesProtocol).ToLookup(server => DeletedParent(server.Id, server.GroupId)), deleted: true));
        }
        Roots = roots;
        RefreshKeys(keys);

        bool Matches(string value) => value.Contains(filter, StringComparison.OrdinalIgnoreCase);
        bool MatchesProtocol(ServerProfile server) => protocol is null || protocol == server.Protocol;

        List<ServerTreeNode> BuildTree(ILookup<Guid?, ServerGroup> folders, ILookup<Guid?, ServerProfile> hosts, bool deleted)
        {
            var seen = new HashSet<Guid>();
            return Build(null, filter.Length == 0, 0);

            List<ServerTreeNode> Build(Guid? parent, bool includeAll, int depth)
            {
                // Keep deleted roots in their original list order and sort folder contents as usual.
                IEnumerable<T> Ordered<T>(IEnumerable<T> items, Func<T, string> name) =>
                    deleted && parent is null ? items : items.OrderBy(name, StringComparer.CurrentCultureIgnoreCase);

                var nodes = new List<ServerTreeNode>();
                foreach (var folder in Ordered(folders[parent], group => group.Name))
                {
                    if (!seen.Add(folder.Id)) continue;
                    bool include = includeAll || Matches(folder.Name);
                    var children = Build(folder.Id, include, depth + 1);
                    if ((include && protocol is null) || children.Count > 0)
                        nodes.Add(new ServerTreeNode(folder, null, children)
                        {
                            IsExpanded = filter.Length > 0 || protocol is not null, Depth = depth, IsDeleted = deleted
                        });
                }
                foreach (var host in Ordered(hosts[parent], server => server.Name))
                    if (includeAll || Matches(host.Name) || Matches(host.Endpoint) || Matches(host.Username))
                        nodes.Add(new ServerTreeNode(null, host, []) { Depth = depth, IsDeleted = deleted });
                return nodes;
            }
        }
    }

    public void RefreshKeys(IReadOnlyDictionary<Guid, SshKeyInfo>? keys)
    {
        void Visit(IReadOnlyList<ServerTreeNode> nodes)
        {
            foreach (var node in nodes) { node.RefreshKey(keys); if (node.IsGroup) Visit(node.Children); }
        }
        Visit(Roots);
    }

    public IEnumerable<ConnectionRow> Rows(ServerTreeNode? group) =>
        Flatten(group?.Children ?? Roots, group?.Name ?? Ui.T("未分组"));

    public IList<ServerTreeNode> VisibleNodes() => Visible(Roots).ToList();

    private static IEnumerable<ServerTreeNode> Visible(IEnumerable<ServerTreeNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            if (node.IsExpanded)
                foreach (var child in Visible(node.Children)) yield return child;
        }
    }

    private static IEnumerable<ConnectionRow> Flatten(IEnumerable<ServerTreeNode> nodes, string groupName)
    {
        foreach (var node in nodes)
        {
            if (node.IsDeleted) continue;
            if (node.Server is { } server) yield return new ConnectionRow(server, groupName);
            else
                foreach (var child in Flatten(node.Children, node.Name))
                    yield return child;
        }
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace TaoDBM;

/// <summary>治根第三枪（run 49073924715 终账定谳，12-12 自决令）：WinUI TreeView 的 UIA 树是扁平的——
/// 全部可见节点都是 TreeViewList 的直接 TreeItem 子元（十一轮 treeuia 转储实证：单一容器下 11 个直接
/// TreeItem 子元，按 UIA 父节点分桶无嵌套层）。执行器 connScope 按「连接子树 Descendants」找库/表节点
/// 结构性必空（库节点是连接节点的 UIA 兄弟而非后代），S96 族连红七轮根因；此前七轮治根全在容器实现化
/// 层打转，方向错位。子类化 TreeView 换自定义对等：GetChildrenCore 按数据模型（RootNodes 递归）输出
/// 嵌套 TreeItem 对等——已实现化节点直接委托真实容器对等（保留全部既有模式与矩形，S07/S08 等既有绿场
/// 行为不变），未实现化节点落合成对等（Name/AutomationId/TreeItem 类型/展开态随数据模型）。UIA 层级
/// 恢复嵌套，connScope 结构性修复，读屏层级同步受益。</summary>
public sealed class AutomationTreeView : TreeView
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ConnTreeAutomationPeer(this);
}

/// <summary>对象树自定义对等：子元＝数据模型嵌套树（真实容器对等优先，未实现化落合成对等）。</summary>
public sealed class ConnTreeAutomationPeer : FrameworkElementAutomationPeer
{
    public ConnTreeAutomationPeer(AutomationTreeView owner) : base(owner) { }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var tree = (AutomationTreeView)Owner;
        var acc = new List<AutomationPeer>();
        if (tree is null) return acc;
        foreach (var root in tree.RootNodes) CollectNodePeers(tree, root, acc, ancestorSynthetic: false);
        return acc;
    }

    /// <summary>递归收集：真实容器对等优先；祖先未实现化（容器缺）时其后代容器必然也缺，整条子链落
    /// 合成对等，避免半嵌套混淆。</summary>
    internal static void CollectNodePeers(AutomationTreeView tree, TreeViewNode node, List<AutomationPeer> acc, bool ancestorSynthetic)
    {
        AutomationPeer peer;
        var synthetic = ancestorSynthetic;
        var container = ancestorSynthetic ? null : tree.ContainerFromNode(node) as TreeViewItem;
        if (container is not null &&
            FrameworkElementAutomationPeer.CreatePeerForElement(container) is { } real)
        {
            peer = real;
        }
        else
        {
            peer = new SyntheticTreeNodePeer(tree, node);
            synthetic = true;
        }
        acc.Add(peer);
        if (!node.IsExpanded) return;
        foreach (var child in node.Children) CollectNodePeers(tree, child, acc, synthetic);
    }
}

internal static class TreeNodePeerFactory
{
    internal static string NodeName(TreeViewNode node)
    {
        var named = AutomationProperties.GetName(node);
        if (!string.IsNullOrEmpty(named)) return named;
        return node.Content?.ToString() ?? "";
    }
}

/// <summary>未实现化节点的合成对等：名字/AutomationId/TreeItem 类型/展开态随数据模型，只读兜底；
/// 矩形不落（基类空矩形）——可点击目标一律以真实容器对等为准（修红十二轮换全量非虚拟化面板后，
/// 可见节点容器应全部实现化，合成对等只兜枚举可见性）。Expand 走容器 IsExpanded（有容器才动，
/// 无容器静默跳过不造假状态）。</summary>
internal sealed class SyntheticTreeNodePeer : AutomationPeer, IExpandCollapseProvider
{
    private readonly AutomationTreeView _tree;
    private readonly TreeViewNode _node;

    internal SyntheticTreeNodePeer(AutomationTreeView tree, TreeViewNode node)
    {
        _tree = tree;
        _node = node;
    }

    protected override string GetNameCore() => TreeNodePeerFactory.NodeName(_node);

    protected override string GetAutomationIdCore() => AutomationProperties.GetAutomationId(_node) ?? "";

    protected override string GetClassNameCore() => "TaoDBMTreeNode";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var acc = new List<AutomationPeer>();
        if (_node.IsExpanded)
            foreach (var child in _node.Children) ConnTreeAutomationPeer.CollectNodePeers(_tree, child, acc, ancestorSynthetic: true);
        return acc;
    }

    protected override object GetPatternCore(PatternInterface patternInterface)
        => patternInterface == PatternInterface.ExpandCollapsePattern ? this : null!;

    public ExpandCollapseState ExpandCollapseState
    {
        get
        {
            if (_node.Children.Count == 0) return ExpandCollapseState.Leaf;
            return _node.IsExpanded ? ExpandCollapseState.Expanded : ExpandCollapseState.Collapsed;
        }
    }

    public void Expand() => Toggle(true);

    public void Collapse() => Toggle(false);

    private void Toggle(bool expand)
    {
        var queue = _tree.DispatcherQueue;
        void Act()
        {
            try { if (_tree.ContainerFromNode(_node) is TreeViewItem item) item.IsExpanded = expand; }
            catch { }
        }
        if (queue is null || queue.HasThreadAccess) Act();
        else queue.TryEnqueue(Act);
    }
}

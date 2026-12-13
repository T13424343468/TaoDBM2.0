using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;

namespace TaoDBM;

/// <summary>治根第四枪（十三轮 run 49096306548 终账定谳，12-12 自决令）：第三枪嵌套仍未生效的两处结构缺陷——
/// ①树对等 GetChildrenCore 把全部后代递归塞进同一扁平列表（十三轮 seg4b 转储 Tree/ConnTree 桶直接平列
/// 11 个 TreeItem 含 main，与十轮前扁平形态同构）；②已实现化节点委托真实容器对等，而 WinUI 真对等的
/// 子元是模板 Text 非模型子代（seg4a 转储 TreeItem/ 桶 children=11 types=Textx11 实证），virt=off 后
/// 全量实现化、合成嵌套路径永远走不到。第四枪改为对等结构全量按数据模型输出：树对等只出根节点对等，
/// 每个节点统一落 TreeNodePeer（子元＝模型子代递归），真实容器只作属性委托源——Name/AutomationId/
/// 矩形/SelectionItem 优先取真实容器（既有绿场选中、坐标点击行为不变），展开态与子代结构随数据模型。
/// UIA 层级恢复嵌套，connScope（conn 子树 Descendants）结构性修复，读屏层级同步受益。
/// 第五枪（十五轮 run 49110944551 终账定谳，12-12 自决令）：第四枪嵌套第二层仍未被 UIA 编组——
/// S96f 四段同签名红（tree text missing: ui-auto-sqlite-2）、newuser seg2 N09 与 mssql a S09（tree text
/// missing: orders），applog 模型子代在而 treeuia 全窗仅根 TreeItem。定谳：裸对等（直接继承
/// AutomationPeer、不挂元素）默认无父链，UIA 片段按父子链路编组，深度 1 因树对等是元素对等而侥幸可达，
/// 深度 2 起断链不可达。治法＝对等挂接：每处创建 TreeNodePeer 后立即 SetParent(父对等)，显式补全
/// UIA 父子链路（WinRT 系无 GetRuntimeIdCore 可覆写，SetParent 为官方父链挂接口）。
/// 第六枪（十六轮 run 49127461199 终账定谳，12-12 自决令）：第五枪 SetParent 后主五段仍全红同签名
/// （S96f ui-auto-sqlite-2／S96an work-import not found／S09·N09 orders），连红第十轮。定谳：GetChildrenCore
/// 每次调用新建临时对等，WinRT UIA 桥对对等持弱引用，调用返回后临时对等即被 GC、回调失联，且每次
/// 新实例身份漂移——父链挂了也挂不住。治法两条：①对等实例保活——ConditionalWeakTable&lt;TreeViewNode,
/// TreeNodePeer&gt; 按模型节点常驻缓存对等，同一节点恒返回同一对等实例（节点存活对等即存活，身份稳定、
/// 回调可达），SetParent 在每次遍历时刷新；②NavigateCore 显式补导航——按 AutomationNavigationDirection
/// 显式解析父子/兄弟（WinRT 系签名为 object NavigateCore(AutomationNavigationDirection)），不再依赖
/// 基类对编组状态的假设。</summary>
public sealed class AutomationTreeView : TreeView
{
    protected override AutomationPeer OnCreateAutomationPeer() => new ConnTreeAutomationPeer(this);
}

/// <summary>对象树自定义对等：子元＝根节点的模型对等（嵌套由 TreeNodePeer 逐级按数据模型输出）。</summary>
public sealed class ConnTreeAutomationPeer : FrameworkElementAutomationPeer
{
    public ConnTreeAutomationPeer(AutomationTreeView owner) : base(owner) { }

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tree;

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var acc = new List<AutomationPeer>();
        if (Owner is not AutomationTreeView tree) return acc;
        foreach (var root in tree.RootNodes)
        {
            var peer = TreeNodePeer.Obtain(tree, root);
            peer.SetParent(this);
            acc.Add(peer);
        }
        return acc;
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

/// <summary>模型驱动节点对等（已实现化/未实现化统一）：结构（TreeItem 类型/展开态/子代）随数据模型，
/// 属性（Name/AutomationId/矩形/SelectionItem）优先委托真实容器——可见节点容器在全量非虚拟化面板下
/// 必然实现化，委托保住既有绿场的名字账、坐标点击与选中行为；未实现化节点矩形落空（基类空矩形），
/// 只兜枚举可见性。Expand 走容器 IsExpanded（有容器才动，无容器静默跳过不造假状态）。</summary>
internal sealed class TreeNodePeer : AutomationPeer, IExpandCollapseProvider
{
    // 第六枪：对等实例保活——按模型节点常驻缓存，同一节点恒返回同一对等实例，
    // 节点存活对等即存活（WinRT UIA 桥对对等持弱引用，临时对等返回即被 GC 致回调失联）。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TreeViewNode, TreeNodePeer> PeerCache =
        new System.Runtime.CompilerServices.ConditionalWeakTable<TreeViewNode, TreeNodePeer>();

    internal static TreeNodePeer Obtain(AutomationTreeView tree, TreeViewNode node)
    {
        if (PeerCache.TryGetValue(node, out var existing)) return existing;
        var peer = new TreeNodePeer(tree, node);
        PeerCache.Add(node, peer);
        return peer;
    }

    private readonly AutomationTreeView _tree;
    private readonly TreeViewNode _node;

    internal TreeNodePeer(AutomationTreeView tree, TreeViewNode node)
    {
        _tree = tree;
        _node = node;
    }

    private TreeViewItem? RealizedContainer() => _tree.ContainerFromNode(_node) as TreeViewItem;

    protected override string GetNameCore()
    {
        var named = AutomationProperties.GetName(_node);
        if (!string.IsNullOrEmpty(named)) return named;
        var c = RealizedContainer();
        if (c is not null)
        {
            var n = FrameworkElementAutomationPeer.CreatePeerForElement(c)?.GetName();
            if (!string.IsNullOrEmpty(n)) return n;
        }
        return TreeNodePeerFactory.NodeName(_node);
    }

    protected override string GetAutomationIdCore()
    {
        var named = AutomationProperties.GetAutomationId(_node);
        if (!string.IsNullOrEmpty(named)) return named;
        var c = RealizedContainer();
        return c is null ? "" : AutomationProperties.GetAutomationId(c) ?? "";
    }

    protected override string GetClassNameCore() => "TaoDBMTreeNode";

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.TreeItem;

    protected override bool IsControlElementCore() => true;

    protected override bool IsContentElementCore() => true;

    protected override Windows.Foundation.Rect GetBoundingRectangleCore()
    {
        var c = RealizedContainer();
        if (c is null) return default;
        try
        {
            return FrameworkElementAutomationPeer.CreatePeerForElement(c)?.GetBoundingRectangle() ?? default;
        }
        catch { return default; }
    }

    protected override IList<AutomationPeer> GetChildrenCore()
    {
        var acc = new List<AutomationPeer>();
        if (_node.IsExpanded)
            foreach (var child in _node.Children)
            {
                var peer = Obtain(_tree, child);
                peer.SetParent(this);
                acc.Add(peer);
            }
        return acc;
    }

    // 第六枪：NavigateCore 显式补导航——父子/兄弟按模型与缓存对等解析，
    // 不依赖基类对编组状态的假设（WinRT 系签名为 object NavigateCore(AutomationNavigationDirection)）。
    protected override object NavigateCore(AutomationNavigationDirection direction)
    {
        switch (direction)
        {
            case AutomationNavigationDirection.FirstChild:
            case AutomationNavigationDirection.LastChild:
                {
                    var kids = GetChildrenCore();
                    if (kids.Count == 0) return null!;
                    return direction == AutomationNavigationDirection.FirstChild ? kids[0] : kids[kids.Count - 1];
                }
            case AutomationNavigationDirection.NextSibling:
            case AutomationNavigationDirection.PreviousSibling:
                {
                    var parent = GetParent();
                    if (parent is null) return null!;
                    var kids = parent.GetChildren();
                    for (int i = 0; i < kids.Count; i++)
                        if (ReferenceEquals(kids[i], this))
                            return direction == AutomationNavigationDirection.NextSibling
                                ? (i + 1 < kids.Count ? kids[i + 1] : null!)
                                : (i > 0 ? kids[i - 1] : null!);
                    return null!;
                }
            case AutomationNavigationDirection.Parent:
                return GetParent()!;
            default:
                return base.NavigateCore(direction);
        }
    }

    protected override object GetPatternCore(PatternInterface patternInterface)
    {
        if (patternInterface == PatternInterface.ExpandCollapse) return this;
        if (patternInterface == PatternInterface.SelectionItem)
        {
            var c = RealizedContainer();
            if (c is not null &&
                FrameworkElementAutomationPeer.CreatePeerForElement(c) is { } real &&
                real.GetPattern(PatternInterface.SelectionItem) is ISelectionItemProvider sel)
            {
                return sel;
            }
        }
        return null!;
    }

    public ExpandCollapseState ExpandCollapseState
    {
        get
        {
            if (_node.Children.Count == 0) return ExpandCollapseState.LeafNode;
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

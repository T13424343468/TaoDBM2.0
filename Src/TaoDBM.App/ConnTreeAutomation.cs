using Microsoft.UI.Xaml.Controls;

namespace TaoDBM;

/// <summary>A 方案（12-14 自决令，S96 族连红十一轮后换道）：弃自定义对等嵌套链，回归真实控件天然暴露。
/// 十一轮定谳链：WinRT UIA 桥对裸对等（不挂元素）持弱引用、返回即 GC、身份逐次漂移，SetParent/NavigateCore/
/// CWT 保活三枪均未能让合成嵌套链被 UIA 编组（十七轮 run 49147236663 终账 S96 族连红第十一轮）。
/// 治法＝不再与 WinRT 对自定义对等嵌套的根本弱支持较劲：树对等回归 WinUI 原生 TreeView 对等，
/// 子元＝真实 TreeViewItem 对等（十轮已关虚拟化，容器全量实现化）；节点名经双通道天然可达——
/// ①容器对等名取 Content.ToString()（NodePanel.NodeName，#288 定谳口径）；
/// ②模板根元素 NodePanel 挂 AutomationProperties.Name=节点全文（MainWindow.NodeIconText），
/// 模板内 TextBlock 的 Text 对等天然带文本。ExpandCollapse/SelectionItem/矩形/导航全部走真实容器
/// 原生实现，合成对等的弱引用 GC、身份漂移、编组断链面整体消除。
/// ForceTreeUiaPeersAsync（MainWindow）对已实现化容器强制建对等＋StructureChanged 广播保留：
/// 动态挂载节点 WinUI 不自动建对等（七轮定谳）仍成立，强制建对等是兜底不是替代。</summary>
public sealed class AutomationTreeView : TreeView
{
}

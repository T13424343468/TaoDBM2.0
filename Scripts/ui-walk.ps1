# ui-walk.ps1 — v3.14 走页冒烟·真库真用真对比（清单驱动）
# 流程：真启动 -> 主界面截图（硬闸）-> UIA 覆盖率首账 -> 加载走查清单逐项真操作
#       SQLite：真连接、真浏览表、真执行 SQL、结果与预期清单逐项比对、逐页截图留证
# 断言：critical 步骤失败或查询结果与预期不符 => exit 1（红场）；非关键步骤记档不拦场
param(
  [Parameter(Mandatory = $true)][string]$ExePath,
  [string]$DbFile = "",
  [string]$Expected = "",
  [string]$PlanPath = "",
  [string]$SkipIds = "",
  [string]$HostName = "localhost",
  [string]$DbUser = "",
  [string]$DbPass = "",
  [string]$DbName = "",
  [switch]$ShotAll   # ux-sweep: every step saves a screenshot when set (off by default, unchanged behavior)
)
$ErrorActionPreference = 'Continue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$src = 'using System; using System.Runtime.InteropServices; public class WinNative { [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow); [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr hWnd, System.Text.StringBuilder buf, int max); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string title); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern bool SetWindowTextW(IntPtr hWnd, string text); [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr hWnd, int id); [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd); [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult); [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId); [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint); [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow(); [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach); [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags); [DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, IntPtr dwExtraInfo); [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId(); [DllImport("user32.dll")] public static extern IntPtr SendMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam); [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern int GetWindowTextW(IntPtr hWnd, System.Text.StringBuilder buf, int max); }'
Add-Type -TypeDefinition $src
# 云535修红：OS 层落点探针——点停「点没送到」定谳用（光标回读＋坐标落点窗口归属）
$probeSrc = @'
using System;
using System.Runtime.InteropServices;
public class WinProbe {
  public struct PT { public int X; public int Y; }
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
  [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(PT p);
}
'@
Add-Type -TypeDefinition $probeSrc
# ---------- 3b. 真鼠标点击（恢复自 b7fefa823，合并解决方向误删） ----------
# Tapped/DoubleTapped/ContextFlyout 只认真鼠标事件，UIA Invoke 打不进（双击表/排序/右键菜单均此路）
$mouseSrc = @'
using System;
using System.Runtime.InteropServices;
public class MouseNative {
  [StructLayout(LayoutKind.Sequential)]
  public struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }
  [StructLayout(LayoutKind.Sequential)]
  public struct INPUT { public uint type; public MOUSEINPUT mi; }
  const uint LEFTDOWN = 0x0002, LEFTUP = 0x0004, RIGHTDOWN = 0x0008, RIGHTUP = 0x0010;
  [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  static void One(uint down, uint up) {
    var a = new INPUT { type = 0 }; a.mi.dwFlags = down;
    var b = new INPUT { type = 0 }; b.mi.dwFlags = up;
    SendInput(2, new INPUT[] { a, b }, Marshal.SizeOf(typeof(INPUT)));
  }
  public static void Click(int x, int y, bool right, bool dbl) {
    SetCursorPos(x, y);
    System.Threading.Thread.Sleep(150);
    if (right) { One(RIGHTDOWN, RIGHTUP); return; }
    One(LEFTDOWN, LEFTUP);
    if (dbl) { System.Threading.Thread.Sleep(120); One(LEFTDOWN, LEFTUP); }
  }
  public static void Move(int x, int y) { SetCursorPos(x, y); }
}
'@
Add-Type -TypeDefinition $mouseSrc

function Click-ElMouse([System.Windows.Automation.AutomationElement]$el, [string]$mode) {
  $r = $el.Current.BoundingRectangle
  $tabRect = $null
  if ($r.IsEmpty) {
    # 云437 修红（测试岗，seg3 S37/S39 实锤）：长面板折叠区下方按钮 UIA 有节点但矩形空（屏外未现形）——
    # 沿 ControlView 祖先链找 ScrollViewer 滚到底部让按钮现形，再重读矩形
    try {
      $wkS = [System.Windows.Automation.TreeWalker]::ControlViewWalker
      $ancS = $wkS.GetParent($el)
      $hopS = 0
      while ($null -ne $ancS -and $hopS -lt 8) {
        try {
          $spat = $ancS.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
          $spat.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
          Start-Sleep -Milliseconds 800
          $r = $el.Current.BoundingRectangle
          if (-not $r.IsEmpty) { Push-Evidence "empty-rect-scroll-hit"; break }
        } catch { }
        $ancS = $wkS.GetParent($ancS)
        $hopS++
      }
    } catch { }
  }
  if ($r.IsEmpty) {
    # 发现79：TabView 关闭钮仅悬停页签时渲染，UIA 树里有节点但 BoundingRectangle 为空（云343 S66a/S66e 十段同因定谇）——先悬停页签祖先中心让关闭钮现形，再重读矩形
    try {
      $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
      $anc = $walker.GetParent($el)
      $hop = 0
      while ($null -ne $anc -and $hop -lt 6) {
        if ($anc.Current.ControlType.ProgrammaticName -eq 'ControlType.TabItem') {
          $tr = $anc.Current.BoundingRectangle
          if (-not $tr.IsEmpty) {
            $tabRect = $tr
            [MouseNative]::Move([int]($tr.X + $tr.Width / 2), [int]($tr.Y + $tr.Height / 2))
            Start-Sleep -Milliseconds 800
            $r = $el.Current.BoundingRectangle
            # 云346 追修：悬停后对原元素回读仍空（UIA 缓存不刷新，346 mysql-b 实锤）——对悬停页签重新 FindAll Button，取非空矩形者替换点击目标
            if ($r.IsEmpty) {
              try {
                $btns2 = $anc.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
                foreach ($b2 in $btns2) {
                  $br2 = $b2.Current.BoundingRectangle
                  if (-not $br2.IsEmpty -and $br2.Width -gt 1 -and $br2.Height -gt 1) { $el = $b2; $r = $br2; break }
                }
              } catch { }
            }
          }
          break
        }
        $anc = $walker.GetParent($anc)
        $hop++
      }
    } catch { }
  }
  if ($r.IsEmpty) {
    # 云345 追修：悬停后 UIA 仍回读空矩形（截图实锤关闭钮可见而 UIA 不刷新）——按页签矩形右缘几何点击兜底（TabView 关闭钮贴页签右缘，中心约在右缘内 14px）
    if ($null -ne $tabRect -and -not $tabRect.IsEmpty) {
      $x = [int]($tabRect.Right - 14)
      $y = [int]($tabRect.Y + $tabRect.Height / 2)
      [MouseNative]::Click($x, $y, ($mode -eq 'right'), ($mode -eq 'double'))
      return
    }
    # 云401 取证（mysql 三作业 S66a 关闭钮与页签矩形全空）：枚举全部页签名与矩形入账，定谝溢出未渲染 vs 页签不在树
    try {
      $tabsAll = $mainRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TabItem)))
      $tinfo = @()
      foreach ($t in $tabsAll) { try { $tr2 = $t.Current.BoundingRectangle; $tinfo += ("{0}[{1}x{2}@{3},{4}]" -f $t.Current.Name, [int]$tr2.Width, [int]$tr2.Height, [int]$tr2.X, [int]$tr2.Y) } catch { } }
      Push-Evidence ("empty-rect-tabs " + ($tinfo -join ' | '))
    } catch { }
    throw "mouse target has empty rect"
  }
  $x = [int]($r.X + $r.Width / 2)
  $y = [int]($r.Y + $r.Height / 2)
  [MouseNative]::Click($x, $y, ($mode -eq 'right'), ($mode -eq 'double'))
}
function Click-TreeItemText([System.Windows.Automation.AutomationElement]$el, [string]$mode) {
  # 子级树节点右键定谳（2026-11-24 二轮）：UIA TreeItem BoundingRectangle 是整行宽度，行中心点落在文本右侧空白＝点在树背景上，菜单不开；
  # 连接节点文本长、行中心恰在文本上才侥幸成功。改为优先点节点内 Text 子元素中心，兜底点左缘+60px；先 ScrollIntoView 防虚拟化偏移。
  try {
    ($el.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern)).ScrollIntoView()
    Start-Sleep -Milliseconds 400
  } catch { }
  $r = $el.Current.BoundingRectangle
  if ($r.IsEmpty) { throw "mouse target has empty rect" }
  $tx = $null
  try {
    $texts = $el.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)))
    foreach ($t in $texts) {
      $tr = $t.Current.BoundingRectangle
      if (-not $tr.IsEmpty -and $tr.Width -gt 1) { $tx = $tr; break }
    }
  } catch { }
  if ($null -ne $tx) {
    $x = [int]($tx.X + $tx.Width / 2)
    $y = [int]($tx.Y + $tx.Height / 2)
  } else {
    $x = [int]($r.X + [Math]::Min($r.Width / 2, 60))
    $y = [int]($r.Y + $r.Height / 2)
  }
  [MouseNative]::Click($x, $y, ($mode -eq 'right'), ($mode -eq 'double'))
}

function Get-AppLogTail([int]$n) {
  foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
    if (Test-Path $lg) { return (Get-Content $lg -Tail $n) }
  }
  return @()
}

function Save-AppLogSnapshot([string]$tag, [int]$n = 4000) {
  # 云532修红（run46934654690 seg2 定谳）：S20 判红时刻的探针账（执行启动/心跳/点击到达）被 45 分钟后
  # 收尾段补全测试刷屏冲出 tail-400 尾窗——Push-Evidence 每次用当下 tail-400 覆盖 ev-applog.txt 并
  # force-push，S20 现场永远只留最后一刻。修法（纯证据侧，不动应用行为）：判红当场把应用日志大窗
  # 快照落独立证据文件 ev-applog-<tag>.txt，该文件此后只被重读提交、不再改写，S20 时刻账面定格保留。
  foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
    if (Test-Path $lg) {
      try { Get-Content $lg -Tail $n | Set-Content ("ev-applog-" + $tag + ".txt") -Encoding utf8; Log ("applog snapshot saved: ev-applog-" + $tag + ".txt n<=" + $n) } catch { Log ("applog snapshot failed: " + $_.Exception.Message) }
      break
    }
  }
}


$shots = New-Object System.Collections.Generic.List[string]
$walkLog = New-Object System.Collections.Generic.List[string]
$funcCov = New-Object System.Collections.Generic.List[string]
$hardFail = $false
function Log([string]$m) { $walkLog.Add($m); Write-Host "[WALK] $m"; try { $walkLog | Set-Content ui-walk-log.txt -Encoding utf8 } catch { } }

function Force-AppForeground([string]$why) {
  # #322 定谳：裸 SetForegroundWindow 被前台锁静默拒绝（截图实锤宿主终端整窗盖住应用，键鼠全落终端）——AttachThreadInput 强制夺回并复核
  for ($att = 1; $att -le 2; $att++) {
    try {
      $fgHwnd = [WinNative]::GetForegroundWindow()
      if ($fgHwnd -eq $handle) { return $true }
      $fgProcId = [uint32]0
      $tidFg = [WinNative]::GetWindowThreadProcessId($fgHwnd, [ref]$fgProcId)
      $tidCur = [WinNative]::GetCurrentThreadId()
      $attached = $false
      if ($fgHwnd -ne [IntPtr]::Zero -and $tidFg -ne $tidCur) { $attached = [WinNative]::AttachThreadInput($tidCur, $tidFg, $true) }
      try {
        [WinNative]::ShowWindow($handle, 9) | Out-Null
        [WinNative]::SetWindowPos($handle, [IntPtr]::Zero, 0, 0, 0, 0, 0x0043) | Out-Null
        [WinNative]::SetForegroundWindow($handle) | Out-Null
      } finally {
        if ($attached) { [WinNative]::AttachThreadInput($tidCur, $tidFg, $false) | Out-Null }
      }
      Start-Sleep -Milliseconds 250
      if ([WinNative]::GetForegroundWindow() -eq $handle) { return $true }
    } catch { }
    # 第二发前敲一下 ALT（模拟用户输入解除前台锁限制）
    try { [WinNative]::keybd_event(0x12, 0, 0, [IntPtr]::Zero); [WinNative]::keybd_event(0x12, 0, 2, [IntPtr]::Zero) } catch { }
    Start-Sleep -Milliseconds 150
  }
  Log "foreground force failed ($why)"
  Push-Evidence "fg-force-failed $why"
  return $false
}

function Save-Shot([string]$name) {
  try {
    $vs = [System.Windows.Forms.SystemInformation]::VirtualScreen
    $bmp = New-Object System.Drawing.Bitmap($vs.Width, $vs.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen(0, 0, 0, 0, $bmp.Size)
    $path = Join-Path $PWD $name
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    $shots.Add($name)
    Log "shot $name $((Get-Item $path).Length) bytes"
  } catch { Log "shot $name FAILED $($_.Exception.Message)" }
}

# ---------- 1. 真启动（硬闸） ----------
$dir = Split-Path $ExePath -Parent
# 云531修红（run530 seg1/seg2 留证定谳）：连接档案跨轮持久（TaoPaths connections.json），重跑协议二轮启动
# 带进首轮连接——树显两个同名连接、状态栏「2 连接 · 1 已连接」，S83b 单连接守卫断言落空，树定位也被同名节点搅浑。
# 修法：走查启动前清空连接档案，每轮从零建连，跑法彻底密闭化
foreach ($cj in @('D:\TaoDBMData\TaoDBM\connections.json', (Join-Path $env:LOCALAPPDATA 'TaoDBM\connections.json'))) {
  if (Test-Path $cj) { try { Remove-Item $cj -Force; Log "hermetic: removed $($cj)" } catch { } }
}
# 云464修红（run464 定谳）：去 pid 过滤枚举仍零 dlg-found、UIA 桌面子级同盲，跨进程对 out-of-proc
# 文件对话框不可见是云机环境事实，测试侧关闭通道无解——启动 app 时声明 30s 自动关闭窗，S65d 等
# 打开账后框由 app 自己收（WM_CLOSE=取消），关闭账必落；正常交互流程 30s 内完成，看护不触发。
$env:TDB_DIALOG_AUTOCLOSE_MS = '30000'
$proc = Start-Process $ExePath -WorkingDirectory $dir -PassThru
$handle = [IntPtr]::Zero
for ($i = 0; $i -lt 60; $i++) {
  Start-Sleep -Milliseconds 500
  $proc.Refresh()
  if ($proc.MainWindowHandle -ne [IntPtr]::Zero) { $handle = $proc.MainWindowHandle; break }
}
if ($handle -eq [IntPtr]::Zero) {
  if ($proc.HasExited) { Write-Host "::error::app exited early code=$($proc.ExitCode)" } else { Write-Host "::error::no main window after 30s" }
  exit 1
}
[WinNative]::ShowWindow($handle, 3) | Out-Null
Force-AppForeground 'startup' | Out-Null
Start-Sleep -Seconds 8
$proc.Refresh()
if ($proc.HasExited) { Write-Host "::error::app exited before walk code=$($proc.ExitCode)"; exit 1 }

# 云机器死亡时钟实锤（run 82/83/93/94 四轮六杀，job 起点 1.5-3.5 分钟随机回收，与步骤无关）：
# 静置探针缩到 10 秒仅保留最小时间相关数据点，把走查窗口让给 S12-S19 定谳
Log "probe quiet-watch start (10s, no UIA)"
Push-Evidence "quiet-watch start"
for ($qw = 1; $qw -le 2; $qw++) {
  Start-Sleep -Seconds 5
  $proc.Refresh()
  if ($proc.HasExited) { Write-Host "::error::app exited during quiet-watch q$qw code=$($proc.ExitCode)"; exit 1 }
}
Log "probe quiet-watch done"
Push-Evidence "quiet-watch done"

Save-Shot "shot-01-start.png"

# ---------- 2. 主窗口控件覆盖率首账 ----------
try {
  $root = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
  $cond = [System.Windows.Automation.Condition]::TrueCondition
  $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
  $cov = New-Object System.Collections.Generic.List[string]
  $named = 0
  foreach ($el in $all) {
    $nm = $el.Current.Name
    if (-not [string]::IsNullOrWhiteSpace($nm)) {
      $named++
      if ($cov.Count -lt 200) { $cov.Add("$($el.Current.ControlType.ProgrammaticName) | $($el.Current.IsOffscreen) | $nm") }
    }
  }
  "main-window named-interactive-elements: $named (visible-list capped 200)" | Set-Content ui-coverage.txt -Encoding utf8
  $cov | Add-Content ui-coverage.txt -Encoding utf8
  Log "coverage: $named named elements in main window"
} catch { Log "coverage enumeration failed: $($_.Exception.Message)"; "coverage enumeration failed: $($_.Exception.Message)" | Set-Content ui-coverage.txt -Encoding utf8 }

# ---------- 3. UIA 助手 ----------
$desktop = [System.Windows.Automation.AutomationElement]::RootElement
function Find-El([System.Windows.Automation.AutomationElement]$scope, $find) {
  if ($null -eq $scope) { return $null }
  $cons = New-Object System.Collections.Generic.List[System.Windows.Automation.Condition]
  if ($find.automationId) {
    $cons.Add((New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $find.automationId)))
  }
  if ($find.controlType) {
    $ct = $null
    try { $ct = [System.Windows.Automation.ControlType]::$($find.controlType) } catch { }
    if ($ct) { $cons.Add((New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, $ct))) }
  }
  if ($find.name) {
    $cons.Add((New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $find.name)))
  }
  if ($cons.Count -eq 0) { return $null }
  $and = $null
  if ($cons.Count -eq 1) { $and = $cons[0] } else { $and = New-Object System.Windows.Automation.AndCondition($cons.ToArray()) }
  $el = $scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $and)
  if ($null -ne $el) { return $el }
  # 精确名未命中 -> 按包含关系兜底（枚举过滤）
  if ($find.name) {
    try {
      $allEls = $scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
      foreach ($e in $allEls) {
        if ($e.Current.Name -like ("*" + $find.name + "*")) { return $e }
      }
    } catch { }
  }
  # 发现78：nameAny 此前未实现，find 静默退化成「任意第一个 Button」（S66a 点到无关按钮，未保存确认框永不出现）——多候选名依次精确→包含
  if ($find.nameAny) {
    foreach ($n in $find.nameAny) {
      $c = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, [string]$n)
      $el = $scope.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
      if ($null -ne $el) { return $el }
    }
    try {
      $allEls = $scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
      foreach ($n in $find.nameAny) {
        foreach ($e in $allEls) {
          if ($e.Current.Name -like ("*" + $n + "*")) { return $e }
        }
      }
    } catch { }
  }
  return $null
}
function Find-ElWait($find, [int]$seconds, $scope) {
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) {
    $sc = $scope
    if ($null -eq $sc) { $sc = $desktop }
    # S20 二次修红（2026-11-28）：UI 线程忙时 UIA FindFirst 抛 0x80131505 直接炸步（run 46026058698 S20 实锤）——按未找到续等，到点才判负
    try { $el = Find-El $sc $find } catch { $el = $null }
    if ($null -ne $el) { return $el }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Get-ScopeText([System.Windows.Automation.AutomationElement]$scope) {
  $sb = New-Object System.Text.StringBuilder
  try {
    $allEls = $scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    foreach ($e in $allEls) {
      $nm = $e.Current.Name
      if (-not [string]::IsNullOrWhiteSpace($nm)) { [void]$sb.Append($nm); [void]$sb.Append(" | ") }
    }
  } catch { }
  return $sb.ToString()
}

function Open-TreeContextFlyout([System.Windows.Automation.AutomationElement]$treeItem, [string]$needle, [string]$label) {
  # 右键弹层三段式（2026-11-24 二轮定谳）：直接右键 → 左键选中再右键 → Shift+F10；每段失败记录屏上窗口名，弹层开没开当场留证
  for ($attempt = 1; $attempt -le 3; $attempt++) {
    # run 47998267630 seg2 定谳：attempt1 Click-TreeItemText 抛空矩形会带崩整个三段式（attempt2/3 永不到达）——
    # 每段点击各自兜错，失败落账续走下一段
    if ($attempt -eq 1) {
      try { Click-TreeItemText $treeItem 'right' } catch { Log "ctx click $label attempt $attempt failed: $($_.Exception.Message)" }
    } elseif ($attempt -eq 2) {
      Log "ctx retry $label : select-then-rightclick"
      try { Invoke-El $treeItem | Out-Null } catch { }
      Start-Sleep -Milliseconds 600
      try { Click-TreeItemText $treeItem 'right' } catch { Log "ctx click $label attempt $attempt failed: $($_.Exception.Message)" }
    } else {
      Log "ctx retry $label : shift-f10"
      try { Invoke-El $treeItem | Out-Null } catch { }
      Start-Sleep -Milliseconds 600
      try { [System.Windows.Forms.SendKeys]::SendWait("+{F10}") } catch { }
    }
    Start-Sleep -Seconds 1
    $mi = Find-ElWait @{ name = $needle } 4 $mainRoot
    if ($null -eq $mi) { $mi = Find-ElWait @{ name = $needle } 3 $null }
    if ($null -ne $mi) { return $mi }
    try {
      $wins = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)))
      $names = @(); foreach ($w in $wins) { $names += ("[{0}]" -f $w.Current.Name) }
      Log ("ctx miss $label attempt $attempt windows-on-screen: " + ($names -join ' '))
      Push-Evidence ("ctx-miss $label attempt $attempt windows: " + ($names -join ' '))
    } catch { }
    try { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } catch { }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Invoke-El([System.Windows.Automation.AutomationElement]$el) {
  try { ($el.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke(); return $true } catch { }
  try { ($el.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select(); return $true } catch { }
  try { $el.SetFocus(); return $true } catch { }
  return $false
}
function Split-SendKeysTokens([string]$keys) {
  # 云438修红（主班降级自查，seg4b S60f 实锤）：SendKeys 不认 "^a^c" 连写（is not valid）——
  # 按「修饰符串 + 单字符 / 花括号键」拆成单序列数组，逐发 SendWait（"^a" "^c" 各一发）
  $tokens = @()
  $i = 0
  while ($i -lt $keys.Length) {
    $mods = ''
    while ($i -lt $keys.Length -and ('^%+'.IndexOf($keys[$i]) -ge 0)) { $mods += $keys[$i]; $i++ }
    if ($i -ge $keys.Length) { break }
    if ($keys[$i] -eq '{') {
      $j = $keys.IndexOf('}', $i)
      if ($j -lt 0) { throw "unbalanced brace in keys [$keys]" }
      $tokens += ($mods + $keys.Substring($i, $j - $i + 1))
      $i = $j + 1
    } else {
      $tokens += ($mods + $keys[$i])
      $i++
    }
  }
  if ($tokens.Count -eq 0) { throw "empty keys [$keys]" }
  return $tokens
}
function Get-WalkDiagnostics {
  # 红场诊断（#77 教训：云端日志锁在登录侧、runner 还会在红后回收）：当场把屏上窗口与程序日志写成注解，注解在取消后仍公开可见
  $out = New-Object System.Collections.Generic.List[string]
  try {
    $wins = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)))
    $names = @()
    foreach ($w in $wins) { $names += ("[{0}]" -f $w.Current.Name) }
    $out.Add("windows-on-screen: " + ($names -join ' '))
  } catch { $out.Add("window enum failed: $($_.Exception.Message)") }
  foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
    try {
      if (Test-Path $lg) {
        $out.Add("applog $lg tail:")
        $tail = (Get-Content $lg -Tail 25) -join ' | '
        if ($tail.Length -gt 2900) { $tail = $tail.Substring($tail.Length - 2900) }
        $out.Add("APPLOG: $tail")
        break
      }
    } catch { $out.Add("applog read failed: $($_.Exception.Message)") }
  }
  return $out
}
function Get-TreeUiaDump {
  # 修红十一轮·纯诊断升格（12-13 定，十轮治根代码零改动）：S96 族七轮未收，virt=off 生效与否此前只能
  # 靠登录态作业日志核验（接口 403）。树相关步骤红场当场落账，只读不干预任何 UIA 状态：
  # ①主窗 UIA 全量实况——元素总数＋ControlType 分布＋逐容器子元类型账（执行器侧对等实况，与产品侧
  #   mix= 账对照分辨「容器缺/对等缺/枚举缺」）；②产品侧 [对象树] 诊断行尾窗——virt= 状态随行带出。
  # 修红十二轮·诊断再升格：TreeItem 子元逐个累计 Name（每父桶≤14 个、单名截 40 字符、空名落 <empty>），
  #   容器行尾 names=——十一轮定谳 UIA 扁平（单容器 11 个直接 TreeItem 子元），下轮转储直接核验
  #   产品侧自定义嵌套对等是否让 main 成为 conn 的 UIA 后代（父桶应从 Tree/ListControl 变为 conn 的 TreeItem）。
  # 行数≤7、单行≤2900 字符，注解预算（每步 10 条）内。
  $out = New-Object System.Collections.Generic.List[string]
  try {
    $scopeRoot = $null
    try { if ($script:mainRoot) { $scopeRoot = $script:mainRoot } } catch { }
    if ($null -eq $scopeRoot) { $scopeRoot = $desktop }
    $all = $scopeRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $n = $all.Count
    $maxScan = [Math]::Min($n, 800)
    $ctCount = @{}
    $byParent = @{}
    $itemNames = @{}
    for ($i = 0; $i -lt $maxScan; $i++) {
      try {
        $e = $all[$i]
        $ct = '?'
        try { $ct = $e.Current.ControlType.ProgrammaticName -replace '^ControlType\.', '' } catch { }
        if (-not $ctCount.ContainsKey($ct)) { $ctCount[$ct] = 0 }
        $ctCount[$ct]++
        $pk = '(root)'
        try {
          $par = [System.Windows.Automation.TreeWalker]::ControlViewWalker.GetParent($e)
          if ($null -ne $par) { $pk = ('{0}|{1}' -f ($par.Current.ControlType.ProgrammaticName -replace '^ControlType\.', ''), $par.Current.AutomationId) }
        } catch { $pk = '(unreadable)' }
        if (-not $byParent.ContainsKey($pk)) { $byParent[$pk] = @{} }
        if (-not $byParent[$pk].ContainsKey($ct)) { $byParent[$pk][$ct] = 0 }
        $byParent[$pk][$ct]++
        if ($ct -eq 'TreeItem') {
          $nm = '<empty>'
          try { $nm0 = $e.Current.Name; if (-not [string]::IsNullOrWhiteSpace($nm0)) { $nm = $nm0 } } catch { }
          if ($nm.Length -gt 40) { $nm = $nm.Substring(0, 40) }
          if (-not $itemNames.ContainsKey($pk)) { $itemNames[$pk] = New-Object System.Collections.Generic.List[string] }
          if ($itemNames[$pk].Count -lt 14) { [void]$itemNames[$pk].Add($nm) }
        }
      } catch { }
    }
    $ctAcc = ($ctCount.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { "{0}x{1}" -f $_.Key, $_.Value }) -join ','
    $out.Add(("treeuia elements={0} scanned={1} types={2}" -f $n, $maxScan, $ctAcc))
    # 修红十三轮：Tree 父桶必现——十九轮 Tree 桶与 List 桶同 11 子元，计分排序把 Tree 挤出前四，
    # 转储缺树桶名账＝红场盲区。改 top-3 计分＋Tree 桶强制兜底占第四，总容器行数不超预算。
    function Format-TreeUiaBucket($kv) {
      $childSum = ($kv.Value.Values | Measure-Object -Sum).Sum
      $acc = ($kv.Value.GetEnumerator() | Sort-Object Value -Descending | ForEach-Object { "{0}x{1}" -f $_.Key, $_.Value }) -join ','
      $namesAcc = ''
      if ($itemNames.ContainsKey($kv.Key) -and $itemNames[$kv.Key].Count -gt 0) { $namesAcc = (' names=' + ($itemNames[$kv.Key] -join ',')) }
      $line = ("treeuia container {0} children={1} types={2}{3}" -f ($kv.Key -replace '\|', '/'), $childSum, $acc, $namesAcc)
      if ($line.Length -gt 2900) { $line = $line.Substring(0, 2900) }
      return $line
    }
    $rank = 0
    $treeEmitted = $false
    foreach ($kv in ($byParent.GetEnumerator() | Sort-Object { ($_.Value.Values | Measure-Object -Sum).Sum } -Descending)) {
      if ($rank -ge 3) { break }
      if ($kv.Key -like 'Tree|*') { $treeEmitted = $true }
      $out.Add((Format-TreeUiaBucket $kv))
      $rank++
    }
    if (-not $treeEmitted) {
      $treeBuckets = @($byParent.GetEnumerator() | Where-Object { $_.Key -like 'Tree|*' } | Sort-Object { ($_.Value.Values | Measure-Object -Sum).Sum } -Descending)
      if ($treeBuckets.Count -gt 0) { $out.Add((Format-TreeUiaBucket $treeBuckets[0])) }
    }
  } catch { $out.Add("treeuia enum failed: $($_.Exception.Message)") }
  foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
    try {
      if (Test-Path $lg) {
        $treeLines = @(Get-Content $lg -Tail 400 | Where-Object { $_ -match '\[对象树\]' } | Select-Object -Last 6)
        $joined = ($treeLines -join ' || ')
        if ($joined.Length -gt 2700) { $joined = $joined.Substring($joined.Length - 2700) }
        if ($joined.Length -gt 0) { $out.Add("treeuia applog: $joined") }
        break
      }
    } catch { $out.Add("treeuia applog read failed: $($_.Exception.Message)") }
  }
  return $out
}
function Close-ExtraWindows($mainHwnd) {
  # #250 定谳: 桌面级 UIA FindAll 是进程级 COM 崩溃点(#201 同类), seg4b/c2b x2 软页步同点死亡(#222/#248/#249/#250 四轮);
  # 热点路径零 UIA: 纯 user32 FindWindowExW 顶层游走 + WM_CLOSE 关外来窗口, 切记跳过自身进程窗口
  try {
    $hScan = [IntPtr]::Zero
    do {
      $hScan = [WinNative]::FindWindowExW([IntPtr]::Zero, $hScan, $null, $null)
      if ($hScan -ne [IntPtr]::Zero -and $hScan -ne $mainHwnd -and [WinNative]::IsWindowVisible($hScan)) {
        $cls = New-Object System.Text.StringBuilder 256
        [void][WinNative]::GetClassNameW($hScan, $cls, 256)
        $cn = $cls.ToString()
        $wpid = [uint32]0
        [void][WinNative]::GetWindowThreadProcessId($hScan, [ref]$wpid)
        if ($cn -notmatch 'Progman|WorkerW|Shell_TrayWnd|CoreWindow|ApplicationFrameWindow' -and $wpid -ne $PID) {
          $res = [IntPtr]::Zero
          [void][WinNative]::SendMessageTimeoutW($hScan, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero, 0x0002, 1000, [ref]$res)
        }
      }
    } while ($hScan -ne [IntPtr]::Zero)
  } catch { }
  Start-Sleep -Milliseconds 800
  [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
  Start-Sleep -Milliseconds 500
}
function Escape-SendKeys([string]$s) {
  # 单遍逐字符映射：先转义花括号再映射其余特殊符，避免二次转义
  $sb = New-Object System.Text.StringBuilder
  foreach ($c in $s.ToCharArray()) {
    switch ($c) {
      '{' { [void]$sb.Append('{{}') }
      '}' { [void]$sb.Append('{}}') }
      '+' { [void]$sb.Append('{+}') }
      '^' { [void]$sb.Append('{^}') }
      '%' { [void]$sb.Append('{%}') }
      '~' { [void]$sb.Append('{~}') }
      '(' { [void]$sb.Append('{(}') }
      ')' { [void]$sb.Append('{)}') }
      '[' { [void]$sb.Append('{[}') }
      ']' { [void]$sb.Append('{]}') }
      default { [void]$sb.Append($c) }
    }
  }
  return $sb.ToString()
}
function Test-MaskReadback([string]$v) {
  # 云437 修红（测试岗，mssql S04d 实锤）：PasswordBox 回读 ValuePattern 返回 ● 掩码（非 null），
  # 走「可回读但不一致＝真红」分支硬红——脚本注释自称「读不回（密码框类）不硬红」但掩码被当真值。
  # 回读值全为 ● (U+25CF) 或 * 即判定掩码回读，按「不可校验」处理
  if ([string]::IsNullOrEmpty($v)) { return $false }
  $t = $v.Trim()
  if ($t.Length -eq 0) { return $false }
  foreach ($ch in $t.ToCharArray()) { if ($ch -ne [char]0x25CF -and $ch -ne '*') { return $false } }
  return $true
}
function Set-TextValue([System.Windows.Automation.AutomationElement]$el, [string]$value) {
  $ok = $false
  try {
    $vp = $el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $vp.SetValue($value)
    $ok = $true
  } catch { }
  if (-not $ok) {
    try {
      $el.SetFocus()
      Start-Sleep -Milliseconds 300
      [System.Windows.Forms.SendKeys]::SendWait("^a")
      Start-Sleep -Milliseconds 150
      [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
      Start-Sleep -Milliseconds 150
      [System.Windows.Forms.SendKeys]::SendWait((Escape-SendKeys $value))
      $ok = $true
    } catch { }
  }
  return $ok
}
# 云481修红（run46490010150/46491128504 全量 query/editor-set 红定谳）：编辑器回读拿到的占位符
# （PlaceholderText，WorkTab.cs）被旧判据当成「编辑器有内容」，每步误开新页签（红场两页签并存实锤）。
# 占位符＝空编辑器，统一在此判空
$script:EditorWatermark = '在此输入 SQL / 过滤器 / 命令，F5 或 Ctrl+Enter 执行'
function Test-EditorBlank([string]$t) {
  if ($null -eq $t) { return $true }
  $u = $t.Trim()
  return ($u.Length -eq 0 -or $u -eq $script:EditorWatermark)
}
function Read-ElTextOwn([System.Windows.Automation.AutomationElement]$el) {
  # 云441修红（主班降级自查，seg2 S20 实锤）：红场截图两个查询页签并存——Read-EditorTextSafe 的
  # root 重找兜底可能落到非焦点页签的编辑器，置文重试全在错页签上叠（回读 got-len 每轮增长）。
  # 本助手只读传入元素自身（ValuePattern→TextPattern），绝不跨元素重找；全路拿不到返回 $null
  foreach ($round in 1..3) {
    try { $v = ($el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value; if ($null -ne $v) { return $v } } catch { }
    try { $tp = $el.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern); $v = $tp.DocumentRange.GetText(-1); if ($v) { return $v } } catch { }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Set-EditorSqlRobust([System.Windows.Automation.AutomationElement]$ed, [string]$want, [System.Windows.Automation.AutomationElement]$root, [string]$id) {
  # 云440修红（主班降级自查，seg2 S20 实锤）：stop-query 置文在脏编辑器上追加（回读 got-len 每轮 +119，
  # #313 同型「脏编辑器 SetValue 回读不一致」）——原地重试 3 轮全在脏底上叠，必红。
  # 改 editor-set 同口径：清空（ValuePattern 先行＋^a DEL 兜底）＋剪贴板整段粘贴重试；
  # 云441 追修：回读改 Read-ElTextOwn 只读本元素（两页签并存时 root 重找会读到错页签）；
  # null 读回＝脚本不可验证，放行交账本裁决；读到错内容才硬红
  # 云496根修：置文前编辑器非空先开新查询页签（query/editor-set 同口径），粘贴不依赖 ^a（云机 ^a 被吞实锤）
  try {
    $cur0 = Read-ElTextOwn $ed
    if (-not (Test-EditorBlank $cur0)) {
      $fresh0 = Open-FreshQueryTab $root
      if ($null -ne $fresh0) { $ed = $fresh0 }
    }
  } catch { }
  foreach ($attempt in 1..3) {
    # 云469修红：置文前先 {ESC} 收补全浮层（真库十段追加签名同源，浮层吞键实锤）
    try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
    Start-Sleep -Milliseconds 300
    try { $ed.SetFocus() } catch { }
    Start-Sleep -Milliseconds 400
    # 云481修红：Set-TextValue 的逐字打字兜底在云机触发补全浮层吞键（applog [补全] 触发 词=W 实锤，
    # 首字符开浮层吃掉余键）——改 ValuePattern 单发（抛则落日志），落字交本循环末尾剪贴板粘贴通道
    try {
      ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue($want)
    } catch { Log "$id stop-query SetValue attempt $attempt threw: $($_.Exception.Message)" }
    Start-Sleep -Milliseconds 600
    $got = Read-ElTextOwn $ed
    if ($null -ne $got -and $got.Trim() -eq $want.Trim()) { return $true }
    # 云523修红（run46713015153 seg2 S20 四红定谳）：回读 null 不再提前放行——云机 SetValue 恒抛、
    # 回读恒 null，旧逻辑「accept set and defer」在 SetValue 抛的云机上等于交白卷：编辑器空、
    # run Invoke 空转（applog 止于开页签零执行账实锤）、重试同型两轮全废＝query never started。
    # 改：null 读回照旧落剪贴板粘贴通道（S12-S14 同通道在 seg2 实证可落字出账），末轮仍不可读才交账本裁决
    if ($null -eq $got) {
      Log "$id stop-query editor unreadable after SetValue, proceed to paste channel"
    } else {
      Log "$id stop-query set verify retry $attempt (got-len=$($got.Length) want-len=$($want.Length))"
      Push-Evidence "$id editor-set-mismatch"
    }
    # 云462修红（seg2 S20 实锤，got-len=591≈5×119 叠加）：置文全程补全浮层反复打开（applog [补全] 打开/触发实锤），
    # 原地清空 ^a/DEL 被浮层吞掉、剪贴板粘贴变追加——重试口径对齐 editor-set：先 {ESC} 收浮层，
    # 再开新查询页签拿干净编辑器；开不出新页签才退回原地清空（ValuePattern 先行＋^a DEL 兜底），最后剪贴板整段粘贴
    try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
    Start-Sleep -Milliseconds 300
    $fresh = Open-FreshQueryTab $root
    if ($null -ne $fresh) {
      $ed = $fresh
    } else {
      try { ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue('') } catch { }
      Start-Sleep -Milliseconds 400
      $curClr = Read-ElTextOwn $ed
      if ($null -ne $curClr -and $curClr.Trim().Length -gt 0) {
        try {
          $ed.SetFocus()
          Start-Sleep -Milliseconds 300
          [System.Windows.Forms.SendKeys]::SendWait("^a")
          Start-Sleep -Milliseconds 150
          [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
          Start-Sleep -Milliseconds 300
        } catch { }
      }
    }
    try {
      Set-Clipboard -Value $want
      # 云512修红：粘贴前一律原地清空（caret-end＋退格连发，不依赖 ^a）——新页签自带脚手架句且云机 ^a 被吞，
      # 粘贴落光标处叠句（a 段 S74「SE+默认句」实锤）
      $null = Clear-EditorInPlace $ed $id
      [System.Windows.Forms.SendKeys]::SendWait("^v")
    } catch { }
    Start-Sleep -Milliseconds 600
  }
  $got = Read-ElTextOwn $ed
  if ($null -eq $got) { Log "$id stop-query final unreadable, deferring to ledger check"; return $true }
  if ($got.Trim() -ne $want.Trim()) { throw "stop-query editor set verify failed (readback mismatch got-len=$($got.Length))" }
  return $true
}
function Read-EditorTextSafe([System.Windows.Automation.AutomationElement]$el, [System.Windows.Automation.AutomationElement]$root) {
  # #244 追修：并行高负载下 ValuePattern 回读偶发拿空——多路回读＋重试，全路拿不到返回 $null（读不回≠读到错）
  foreach ($round in 1..3) {
    try { $v = ($el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value; if ($v) { return $v } } catch { }
    try { $tp = $el.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern); $v = $tp.DocumentRange.GetText(-1); if ($v) { return $v } } catch { }
    try { $n = $el.Current.Name; if ($n) { return $n } } catch { }
    if ($null -ne $root) {
      try {
        $el2 = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'work-editor')))
        if ($null -ne $el2) {
          try { $v = ($el2.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value; if ($v) { return $v } } catch { }
        }
      } catch { }
    }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Open-FreshQueryTab([System.Windows.Automation.AutomationElement]$root) {
  # #245 追修：第二查询步起 ^a 清空竞态实锤（DEL 吃旧句首字母→粘贴叠罗汉）——编辑器有内容时直接开新查询页签，绕开清空按键
  # 云496根修：失败不再静默——哪一步找不到落日志（真库段 S74 重试四轮 fresh-tab 全败实锤，静默失败无从查）
  try {
    $btn = Find-ElWait @{ automationId = 'BtnLogo' } 6 $root
    if ($null -eq $btn) { Log "fresh-tab: BtnLogo not found"; return $null }
    $null = Invoke-El $btn
    $item = Find-ElWait @{ name = '新建查询' } 6 $root
    if ($null -eq $item) { $item = Find-ElWait @{ name = '新建查询' } 4 $null }
    if ($null -eq $item) { Log "fresh-tab: 新建查询 item not found"; return $null }
    $null = Invoke-El $item
    # 云466修红（seg2 S20 七红定谳，run b7f3ef8 现场）：logo 菜单经 UIA Invoke 调「新建查询」后浮层不散——
    # 红场截图实锤整个 20s 点停窗都开着，XAML 浮层轻消散层吃掉后续全部实体输入（4 次坐标点击＋ESC 全落空，
    # S22 排序点击同被吞→S23 无锚连带）。开完新页签立即 ESC 收浮层再返回，防下游实体输入被吞
    Start-Sleep -Milliseconds 300
    try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
    Start-Sleep -Milliseconds 300
    $ed2 = Find-ElWait @{ automationId = 'work-editor' } 15 $root
    # #246 定谳：Invoke-El 布尔返回值未吸收→函数输出成 Object[]，下游单元素参数类型转换崩（S12/N12 全红段同型）；数组取末个（最新页签）
    if ($ed2 -is [System.Array]) { $ed2 = $ed2[-1] }
    # 云512修红（run46623440444 a 段 S74 定谳）：logo 菜单「新建查询」带表上下文（applog kind=Table name=orders 实锤），
    # 新页签编辑器自带脚手架句 SELECT * FROM <表> LIMIT 50;——「干净页签」前提不成立，云机 ^a 被吞后
    # 粘贴落光标处＝「SE+默认句」。开页签后一律原地清空（caret-end＋退格连发，不依赖 ^a）再返回
    if ($null -ne $ed2) {
      try {
        $cur2 = Read-ElTextOwn $ed2
        if ($null -ne $cur2 -and -not (Test-EditorBlank $cur2)) {
          Log ("fresh-tab: editor pre-filled (len={0}), clear in place" -f $cur2.Length)
          $null = Clear-EditorInPlace $ed2 'fresh-tab'
        }
      } catch { }
    }
    return $ed2
  } catch { return $null }
}
function Find-EditorActive([System.Windows.Automation.AutomationElement]$root) {
  # 云497修红（run46598843630 全账定谳）：多页签并存时 FindFirst 恒中最旧页签的编辑器——fresh-tab 预开后
  # 置文落新页签、执行/回读却落旧页签（a 段 S74 回读错句实锤）。改取全部 work-editor 的最后一个
  # （页签按开序排列，最新在末尾；#246 Open-FreshQueryTab 数组取末个同口径）
  try {
    $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'work-editor')
    $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
    if ($null -ne $all -and $all.Count -gt 0) { return $all[$all.Count - 1] }
  } catch { }
  return Find-ElWait @{ automationId = 'work-editor' } 4 $root
}
function Find-IdLatest([string]$automationId, [int]$seconds, $root) {
  # 云497修红：work-run/work-stop 同口径——执行与点停必须落在置文的活动页签上；FindFirst 命中最旧页签
  # 禁用按钮＝Invoke 空转（S20 子进程 exit 0 无回执实锤）
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) {
    try {
      $cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $automationId)
      $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
      if ($null -ne $all -and $all.Count -gt 0) { return $all[$all.Count - 1] }
    } catch { }
    Start-Sleep -Milliseconds 500
  }
  return $null
}
function Clear-EditorInPlace([System.Windows.Automation.AutomationElement]$ed, [string]$id) {
  # 云497修红：sameTab 通道原地清空——caret-end 后连发退格（不依赖 ^a，云机被吞实锤；不开新页签，
  # 保住「横幅页签内改成功→收起落账」的页签实例语义 WorkTab.cs:266）
  try { $ed.SetFocus() } catch { }
  Start-Sleep -Milliseconds 300
  # 云512追修：焦点护栏——SetFocus 失败时退格连发会落错控件（paste focus= 空实锤），先点入编辑器再清
  try {
    $feC = [System.Windows.Automation.AutomationElement]::FocusedElement
    if ($null -eq $feC -or $feC.AutomationId -ne 'work-editor') {
      try { Click-ElMouse $ed 'left' } catch { try { $ed.SetFocus() } catch { } }
      Start-Sleep -Milliseconds 300
    }
  } catch { }
  try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
  Start-Sleep -Milliseconds 200
  try { [System.Windows.Forms.SendKeys]::SendWait('^{END}') } catch { }
  Start-Sleep -Milliseconds 200
  for ($round = 1; $round -le 2; $round++) {
    try { [System.Windows.Forms.SendKeys]::SendWait('{BACKSPACE 120}') } catch { }
    Start-Sleep -Milliseconds 400
    $cur = Read-ElTextOwn $ed
    if ($null -eq $cur -or (Test-EditorBlank $cur)) { break }
    Log "$id in-place clear round $round residual-len=$($cur.Length)"
  }
  # 云518修红（mssql-c2b S63g/h 定谳）：退格连发逐键触发补全浮层，浮层开着抢键盘焦点——
  # 随后的 ^v 整段被浮层吞掉（编辑器恒空、横幅收起账永不落）。清完补一发 ESC 收浮层再返回
  try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
  Start-Sleep -Milliseconds 200
  return $true
}
function Select-ComboItem([System.Windows.Automation.AutomationElement]$combo, [string]$itemName) {
  try { ($combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand() } catch { }
  Start-Sleep -Milliseconds 1200
  $item = Find-ElWait @{ controlType = 'ListItem'; name = $itemName } 4 $null
  if ($null -eq $item) { return $false }
  # 云527修红（run519/524/525 mssql-c2b S63g/h 三连红定谳）：引擎下拉 UIA 选中后应用内引擎态未随动
  # （云345 老账「setcombo 显示 pass 而引擎仍 MySQL」同型——WinUI 下拉浮层只认真鼠标事件，浮层项上
  # SelectionItem 静默不触发 SelectionChanged），连接落库成 MySQL、S63b 首次执行必抛 MySqlException、
  # 横幅永不收起。改真鼠标点击主通道（菜单族同款双通道）：浮层项矩形非空直点，UIA Select/Invoke 退兜底
  try {
    $ciRect = $item.Current.BoundingRectangle
    if (-not $ciRect.IsEmpty) { Click-ElMouse $item 'left'; return $true }
  } catch { }
  try { ($item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select(); return $true } catch { }
  try { Invoke-El $item; return $true } catch { }
  return $false
}
function Push-Evidence([string]$tag) {
  # 证据分步落公开分支：机器死亡时最后一次成功推送即死亡现场（#79-#82 四轮六杀全死在走查中途，登录侧什么都拿不到）
  try {
    if (-not (Test-Path .git)) { return }
    Copy-Item ui-walk-log.txt ev-walklog.txt -Force -ErrorAction SilentlyContinue
    foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
      if (Test-Path $lg) { Get-Content $lg -Tail 400 | Set-Content ev-applog.txt -Encoding utf8; break }
    }
    # 云470修红：真库段「未连接·树空」疑应用中途崩溃重启——crash.log 一并留证，掉线定性不再靠猜
    foreach ($cl in @('D:\TaoDBMData\TaoDBM\crash.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\crash.log'))) {
      if (Test-Path $cl) { Get-Content $cl -Tail 100 | Set-Content ev-crash.txt -Encoding utf8; break }
    }
    $amem = 0
    try { $script:proc.Refresh(); $amem = [int]($script:proc.WorkingSet64 / 1MB) } catch { }
    "tag=$tag time=$(Get-Date -Format o) appMem=$amem MB" | Add-Content ev-meta.txt
    git add ev-walklog.txt ev-applog.txt ev-meta.txt ev-crash.txt 2>$null
    # 云532修红：S20 判红当场快照（Save-AppLogSnapshot）独立留证——存在即入账，后续每次推送都带出，不被尾窗覆盖
    if (Test-Path ev-applog-s20.txt) { git add ev-applog-s20.txt 2>$null }
    # 云472追证：选择性 add 曾静默漏采（ev-meta 自产却未入账），补一次全量 add 兜底
    git add -A 2>$null
    git add ev-shot-*.png 2>$null
    git -c user.email=ci@taodbm.local -c user.name=TaoDBM-CI commit -m "evi $tag" 2>$null | Out-Null
    # #154 定谁：矩阵作业共用 ui-smoke-evidence 时 --force 互相覆盖，MSSQL 现场被并跑作业顶掉（取证通道相撞）
    # 修法：WALK_EVIDENCE_BRANCH 按作业注入独立分支；未注入时保留旧通道兜底
    $evBranch = if ($env:WALK_EVIDENCE_BRANCH) { $env:WALK_EVIDENCE_BRANCH } else { 'ui-smoke-evidence' }
    # 云528修红：push 静默失败（S20 现场证据丢失实锤）——失败显性化，退出码与输出落作业日志
    $pushOut = git push origin HEAD:$evBranch --force 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0) { Write-Host ("[EV] push FAILED exit={0}: {1}" -f $LASTEXITCODE, $pushOut.Trim()) } else { Write-Host ("[EV] push -> {0} ok" -f $evBranch) }
  } catch { }
}
function Assert-AppAlive([string]$where) {
  # 就地定谳：应用一死立刻红场注解带 applog/屏上现场，不等下一撞（#79-#81 机器死在走查中途且无应用侧取证）
  try {
    $script:proc.Refresh()
    if ($script:proc.HasExited) {
      Write-Host "::error::app exited at $where code=$($script:proc.ExitCode)"
      Log "APP EXITED at $where exitcode=$($script:proc.ExitCode)"
      foreach ($d in (Get-WalkDiagnostics)) { Write-Host ("::error::" + $d) }
      exit 1
    }
  } catch { }
}
function Find-TreeItemBestOnce([string]$prefix, $scope, $connEl) {
  # 修红五轮（run 48055176218 定谳）：原全局包含匹配先到先得——S94 分组与 S96e 存第二连接各触发 RebuildRoots
  # 全树收拢，conn1 子树未实现化；conn2 名「ui-auto-sqlite-2」含 conn1 名「ui-auto-sqlite」且顶层可见，
  # S96ax/S96ay/S96u 全部误中 conn2（12:47:56 连接展开实为 conn2、12:50:08 库展开 children=0 实为 conn2 空
  # main——taodbm-ui-2.db 从不播种、12:51:19 批量清理执行 no such table: orders，三账齐）。
  # 改 best-match：精确名 > 前缀起手 > 包含，同类取最短名；connEl 给出时只在连接子树内找（同名 main 消歧）。
  # 修红九轮（run 49017917662 定谳）：改双通道——第一通道限 TreeItem（原口径）全 miss 时走第二通道不限
  # ControlType（七轮定谳：动态挂载节点元素在屏、枚举可及但 ControlType 非 TreeItem，Expand/Select 打上
  # 却静默无效）；第二通道只收精确名>前缀起手两档，包含档在非 TreeItem 元素上误中面太宽不放开。
  # A 方案定谳（十八轮 run 49240558777 终账）：原生 UIA 树平铺——Tree 控件直接子元即全部 TreeItem
  # （names=走查分组,conn,main,orders…全平级，dump 实证），连接子树 Descendants 恒空＝S96u 五段同签名
  # 「tree item not found: main」根因。
  # 修红十三轮（十九轮 run 49269599745 终账定谳）：几何切片证伪——WinUI TreeView（TreeViewList 扁平 UIA）
  # 的 TreeViewItem 控行件整行同 X（缩进画在行内 gutter，不抬元素原点；BoundingRectangle 且可为空），
  # 切片首项 X==connX 必 break、切片恒空＝十九轮四段同签名根因。改序切片：FindAll 序即视觉 DFS 序
  # （dump names 序实证 conn1 后紧跟 main…触发器、conn2 在尾），连接子树＝锚点之后到下一连接节点之间
  # 的连续项；边界＝名字同值或锚名去「（引擎）」尾缀后的同基变体（conn2「ui-auto-sqlite-2（SQLite）」命中
  # conn1 基名「ui-auto-sqlite」前缀；main/orders/▸视图/走查分组不命中）。切片为空退回 Descendants
  # （兼容嵌套实现）。真实元素真实名字真实模式不变，仅作用域解析随原生 UIA 形态。
  $batches = @()
  if ($null -ne $connEl) {
    try {
      $connRid = ''; try { $connRid = ($connEl.Current.RuntimeId) -join ',' } catch { }
      $connNm = ''; try { $connNm = $connEl.Current.Name } catch { }
      $connBase = ''
      if ($connNm -ne '') { $connBase = $connNm -replace '（[^）]*）$', '' }
      $tiCond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::TreeItem)
      $scanRoot = $script:mainRoot
      if ($null -eq $scanRoot) { $scanRoot = $scope }
      $all = $scanRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, $tiCond)
      $inScope = New-Object System.Collections.Generic.List[object]
      $started = $false
      foreach ($e in $all) {
        $nm2 = ''; try { $nm2 = $e.Current.Name } catch { }
        if (-not $started) {
          $rid = ''; try { $rid = ($e.Current.RuntimeId) -join ',' } catch { }
          if (($connRid -ne '' -and $rid -eq $connRid) -or ($connNm -ne '' -and $nm2 -eq $connNm)) { $started = $true; continue }
          continue
        }
        if ($connNm -ne '' -and $nm2 -eq $connNm) { break }
        if ($connBase -ne '' -and $nm2.StartsWith($connBase) -and $nm2 -ne $connNm) { break }
        $inScope.Add($e)
      }
      if ($started -and $inScope.Count -gt 0) { $batches += ,@($inScope.ToArray()) }
    } catch { }
    if ($batches.Count -eq 0) {
      try { $batches += ,@($connEl.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) } catch { }
    }
  } else {
    if ($null -ne $scope) {
      try { $batches += ,@($scope.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) } catch { }
    }
  }
  foreach ($onlyTreeItem in @($true, $false)) {
    foreach ($allEls in $batches) {
      $best = $null; $bestRank = 99; $bestLen = [int]::MaxValue
      foreach ($e in $allEls) {
        try { if ($onlyTreeItem -and $e.Current.ControlType.ProgrammaticName -ne 'ControlType.TreeItem') { continue } } catch { continue }
        $nm = $e.Current.Name
        if ([string]::IsNullOrEmpty($nm)) { continue }
        $rank = $null
        if ($nm -eq $prefix) { $rank = 0 } elseif ($nm.StartsWith($prefix)) { $rank = 1 } elseif ($onlyTreeItem -and $nm.Contains($prefix)) { $rank = 2 }
        if ($null -eq $rank) { continue }
        if ($rank -lt $bestRank -or ($rank -eq $bestRank -and $nm.Length -lt $bestLen)) { $best = $e; $bestRank = $rank; $bestLen = $nm.Length }
      }
      if ($null -ne $best) { return $best }
    }
  }
  return $null
}
function Find-TreeItemBest([string]$prefix, [int]$seconds, $scope, $connEl) {
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) {
    $e = Find-TreeItemBestOnce $prefix $scope $connEl
    if ($null -ne $e) { return $e }
    Start-Sleep -Milliseconds 600
  }
  return $null
}
function Expand-TreeItem([string]$prefix, [int]$seconds, $connEl = $null) {
  # 扫描限缩到主窗 scope：原实现在全桌面 Descendants 上 600ms 轮询重扫 15 秒，是 #79-#81 走查中途机器死亡的头号嫌疑
  $scope = $desktop
  try { if ($script:mainRoot) { $scope = $script:mainRoot } } catch { }
  $deadline = (Get-Date).AddSeconds($seconds)
  $polls = 0
  while ((Get-Date) -lt $deadline) {
    $e = Find-TreeItemBestOnce $prefix $scope $connEl
    if ($null -ne $e) {
      try { ($e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand() } catch { }
      Start-Sleep -Milliseconds 400   # 展开事件入队后留传播窗，状态读取不再抢跑
      # 修红六轮·做完善：展开核实——UIA Expand 对库子节点静默无效（expand-keyboard 定谳，连接根节点同款却成功），
      # 状态未 Expanded 补键盘展开兜底（Select/SetFocus＋{RIGHT}，已验证通道）；核实结果落证据
      $ecState = 'no-pattern'
      try { $ecState = ($e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState } catch { }
      if ($ecState -ne 'Expanded') {
        try { $e.SetFocus() } catch { }
        Start-Sleep -Milliseconds 400
        try { [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}") } catch { }
        Start-Sleep -Milliseconds 1200
        try { $ecState = ($e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState } catch { }
      }
      Push-Evidence "expand-ok $prefix state=$ecState"
      return $e
    }
    Assert-AppAlive "expand $prefix"
    $polls++
    if ($polls % 8 -eq 0) { Push-Evidence "poll $prefix n$polls" }
    Start-Sleep -Milliseconds 600
  }
  return $null
}
function Select-TreeItem([string]$prefix, [int]$seconds, $connEl = $null) {
  # 修红五轮：匹配口径同 Expand-TreeItem（best-match＋可选连接子树消歧）
  $scope = $desktop
  try { if ($script:mainRoot) { $scope = $script:mainRoot } } catch { }
  $deadline = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $deadline) {
    $e = Find-TreeItemBestOnce $prefix $scope $connEl
    if ($null -ne $e) {
      try { ($e.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select() } catch { try { $e.SetFocus() } catch { } }
      return $e
    }
    Start-Sleep -Milliseconds 600
  }
  return $null
}
function Get-TreeLogLen {
  $logPath = 'D:\TaoDBMData\TaoDBM\logs\taodbm.log'
  if (-not (Test-Path $logPath)) { $logPath = Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log' }
  try { if (Test-Path $logPath) { return [long](Get-Item $logPath).Length } } catch { }
  return 0
}
function Wait-TreeLoaded($el, [int]$seconds, [string]$expect = '', [string]$connExpect = '', [long]$startLen = -1) {
  # 修红六轮·治根（12-12 老板令「产品侧补装载完成信号」）：产品侧装载完成/失败必落一行——
  # [对象树] 装载完成 kind=… name=… db=… conn=… nodes=… ／ [对象树] 装载失败 …（子节点挂树后才落完成行）。
  # 本 helper 等信号：①主通道＝日志新增装载完成行（expect 按 name 字段精确匹配、connExpect 按 conn 字段精确
  # 匹配——两连接同名 main 消歧，子串误中已根除）；②辅通道＝ItemStatus 可读且非 Loading；
  # ③装载失败行＝立即 fail loud 带根因。修红六轮修正：旧版「状态读不到立即放行」在装载期 UIA 不可读时
  # 形同虚设——读不到一律等日志主通道到超时，不再空放。
  if ($startLen -lt 0) { $startLen = Get-TreeLogLen }
  $logPath = 'D:\TaoDBMData\TaoDBM\logs\taodbm.log'
  if (-not (Test-Path $logPath)) { $logPath = Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log' }
  $sw = (Get-Date)
  $deadline = (Get-Date).AddSeconds([Math]::Max($seconds, 5))
  while ((Get-Date) -lt $deadline) {
    $failLine = ''
    try {
      if (Test-Path $logPath) {
        $len = (Get-Item $logPath).Length
        if ($len -gt $startLen) {
          $tail = @(Get-Content $logPath -Tail 40 | Where-Object { $_ -match '\[对象树\] 装载(完成|失败)' })
          foreach ($ln in $tail) {
            $lnName = ''; $lnConn = ''
            if ($ln -match ' name=(.*?) db=') { $lnName = $Matches[1] }
            if ($ln -match ' conn=(.*) nodes=') { $lnConn = $Matches[1] }
            if ($ln -match '\[对象树\] 装载失败') {
              if (($expect -eq '' -or $lnName -eq $expect) -and ($connExpect -eq '' -or $lnConn -eq $connExpect)) { $failLine = $ln }
              continue
            }
            if (($expect -eq '' -or $lnName -eq $expect) -and ($connExpect -eq '' -or $lnConn -eq $connExpect)) { return }
          }
        }
      }
    } catch { }   # 日志读瞬态失败不挡等待，下一轮重读
    if ($failLine) { throw "tree load failed: $failLine" }
    if ($null -ne $el) {
      # 辅通道加 1.5 秒宽限：展开事件处理器置 Loading 前信号短暂读空，立即放行会漏等（竞态防护）
      if (((Get-Date) - $sw).TotalMilliseconds -gt 1500) {
        try {
          $st = $el.Current.ItemStatus
          if ([string]::IsNullOrWhiteSpace($st) -or $st -ne 'Loading') { return }
        } catch { }   # 读不到＝装载期 UIA 不可读，等日志主通道，不再立即放行
      }
    }
    Start-Sleep -Milliseconds 400
  }
  Push-Evidence "load-wait-timeout expect=$expect conn=$connExpect"
}
function New-DlgScope {
  try {
    $wins = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Window)))
    foreach ($w in $wins) {
      if ($w.Current.Name -match '新建连接|编辑连接') { return $w }
    }
  } catch { }
  return $desktop
}

# ---------- 4. 清单加载与模板替换 ----------
$mainRoot = [System.Windows.Automation.AutomationElement]::FromHandle($handle)
if ([string]::IsNullOrWhiteSpace($PlanPath) -or -not (Test-Path $PlanPath)) {
  Log "plan missing; walk ends after coverage account"
  "walk finished (no plan); shots=$($shots -join ',')" | Set-Content ui-walk-report.txt -Encoding utf8
  Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
  exit 0
}
$plan = Get-Content $PlanPath -Raw -Encoding utf8 | ConvertFrom-Json
$connName = 'ui-auto-sqlite'
$tbl1 = 'orders'; $tbl2 = 'products'
$ordC = '5000'; $sumA = '22722500'; $nullE = '92'; $name7 = 'prod-0007'; $nullN = '454'
$exp = $null
if (-not [string]::IsNullOrWhiteSpace($Expected) -and (Test-Path $Expected)) {
  $exp = Get-Content $Expected -Raw -Encoding utf8 | ConvertFrom-Json
}
if ($exp) {
  $connName = [string]$exp.conn_name
  $tbl1 = [string]$exp.tables[0]
  $tbl2 = [string]$exp.tables[1]
  $ordC = [string]$exp.orders_count
  $sumA = [string]$exp.sum_amount
  $nullE = [string]$exp.null_email_count
  $name7 = [string]$exp.product7_name
  $nullN = [string]$exp.null_note_count
}
$tpl = @{
  '__DBFILE__'       = $DbFile
  '__CONN_NAME__'    = $connName
  '__CONN2_NAME__'   = "$($connName)-2"
  '__DBFILE2__'      = $(if ($DbFile -match '\.([A-Za-z0-9]+)$') { $DbFile -replace '\.([A-Za-z0-9]+)$', '-2.$1' } else { "$DbFile-2.db" })
  '__TBL1__'         = $tbl1
  '__TBL2__'         = $tbl2
  '__ORDERS_COUNT__' = $ordC
  '__SUM_AMOUNT__'   = $sumA
  '__NULLEMAILS__'   = $nullE
  '__NAME7__'        = $name7
  '__NULLNOTES__'    = $nullN
  '__HOST__'         = $HostName
  '__USER__'         = $DbUser
  '__PASS__'         = $DbPass
  '__DBNAME__'       = $(if ([string]::IsNullOrEmpty($DbName)) { 'main' } else { $DbName })
}
function Tpl([string]$s) {
  $t = $s
  foreach ($k in $tpl.Keys) { $t = $t.Replace($k, [string]$tpl[$k]) }
  return $t
}
function Cov([string]$id, [string]$feature, [string]$outcome) {
  $funcCov.Add("[$id] $feature => $outcome")
  Log "coverage-func $id $feature => $outcome"
}

# ---------- 5. 清单解释器 ----------
$failed = $false
foreach ($s in $plan.steps) {
  $id = $s.id; $feature = Tpl ([string]$s.feature); $action = $s.action
  # 跳段走查（2026-11-19）：已定谳段可跳过，让尾部步骤在机器死亡窗口（走查起点 ~2.2 分钟）内完赛
  if ($SkipIds -split ',' -contains $id) {
    Log "step $id skipped (SkipIds)"
    Cov $id $feature 'skip'
    continue
  }
  # 步进进度注解：近期 #79/#80 机器回收死在走查中途且零红，公开注解只剩启动告警——每步起点留里程碑，
  # 注解上限约 10 条/步，恰好覆盖 S01-S10 关键窗（存盘 S05/树 S06 均在内），机器死前也能对出走到哪步；
  # 同时带应用内存读数并断言存活，把 S08 一带的静默死亡变成可读账
  Assert-AppAlive "step $id"
  Force-AppForeground $id | Out-Null
  $appMem = 0
  try { $script:proc.Refresh(); $appMem = [int]($script:proc.WorkingSet64 / 1MB) } catch { }
  Write-Host ("::notice::WALK step {0} start ({1}; app={2}MB)" -f $id, $feature, $appMem)
  Push-Evidence "step-start $id"
  $critical = ($s.critical -eq $true) -or ($action -eq 'query')
  $allowMiss = ($s.allowMiss -eq $true)
  $outcome = 'pass'
  try {
    switch ($action) {
      'click' {
        $sc = New-DlgScope
        $el = Find-ElWait $s.find 8 $sc
        if ($null -eq $el) {
          # 云401 取证（mssql 四作业 S05 保存钮 8 秒不现）：枚举主窗全部按钮名入账，定谝「对话框没开 vs 按钮不在树 vs 名字变了」
          try {
            $btns = $mainRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)))
            $bnames = @()
            foreach ($b in $btns) { try { $bn = $b.Current.Name; if (-not [string]::IsNullOrWhiteSpace($bn)) { $bnames += $bn } } catch { } }
            Push-Evidence ("click-fail-buttons " + (($bnames | Select-Object -First 40) -join ' | '))
          } catch { }
          try {
            $wins = $desktop.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
            $wnames = @()
            foreach ($w in $wins) { try { $wnames += $w.Current.Name } catch { } }
            Push-Evidence ("click-fail-windows " + (($wnames | Select-Object -First 10) -join ' | '))
          } catch { }
          throw "target not found"
        }
        if (-not (Invoke-El $el)) { throw "invoke failed" }
        if ($s.shot) { Start-Sleep -Seconds 2; Save-Shot (Tpl $s.shot) }
      }
      'setcombo' {
        # 云345 追修（mssql c2b 实锤：setcombo 显示 pass 而引擎仍 MySQL）——选择后回读选中项校验，不一致重试，3 次仍不一致才红
        $sc = New-DlgScope
        $el = Find-ElWait $s.find 8 $sc
        if ($null -eq $el) { throw "combo not found" }
        $want = (Tpl $s.value)
        $ok = $false
        $everRead = $false
        foreach ($attempt in 1..3) {
          if (-not (Select-ComboItem $el $want)) { Log "$id setcombo attempt $attempt select failed"; Start-Sleep -Milliseconds 800; continue }
          Start-Sleep -Milliseconds 1200
          $got = $null
          try { $sel = ($el.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern)).Current.GetSelection(); if ($sel.Length -gt 0) { $got = $sel[0].Current.Name } } catch { }
          if ($null -eq $got) { try { $got = ($el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value } catch { } }
          if ($null -eq $got) { continue }
          $everRead = $true
          if ($got -eq $want) { $ok = $true; break }
          Log "$id setcombo retry $attempt (readback got=$got want=$want)"
        }
        # 读得回但不一致＝真红；全程读不回＝脚本不可校验，留账接受不硬红
        if (-not $ok -and $everRead) { throw "combo set verify failed after retries (want=$want)" }
        if (-not $everRead) { Log "$id setcombo unreadable, accepted without verify" }
        Start-Sleep -Milliseconds 800
      }
      'setvalue' {
        # 云345 追修（mysql c2b 实锤：SetValue 竞态静默丢值，连接落库成空用户）——置文后回读校验，不一致换剪贴板粘贴法重试；读不回（密码框类）双法各置一次留账不硬红
        $sc = New-DlgScope
        $el = Find-ElWait $s.find 8 $sc
        if ($null -eq $el) { throw "field not found" }
        $want = (Tpl $s.value)
        $readable = $true
        foreach ($attempt in 1..3) {
          if (-not (Set-TextValue $el $want)) { Log "$id setvalue attempt $attempt Set-TextValue failed" }
          Start-Sleep -Milliseconds 600
          $got = $null
          try { $got = ($el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value } catch { }
          if (Test-MaskReadback $got) {
            # 云437 修红（测试岗）：掩码回读（PasswordBox 类）＝不可校验，剪贴板法再置一次留账接受，不硬红
            if ($readable) {
              $readable = $false
              Log "$id setvalue field mask-readback (password-like), clipboard-paste fallback once, accepted without verify"
              try {
                Set-Clipboard -Value $want
                $el.SetFocus()
                Start-Sleep -Milliseconds 300
                [System.Windows.Forms.SendKeys]::SendWait("^a")
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait("^v")
                Start-Sleep -Milliseconds 600
              } catch { }
            }
            break
          }
          if ($null -eq $got) {
            # 首轮读不回＝字段不可回读（密码框类）：换剪贴板法再置一次，留账后接受（无法校验≠置失败）
            if ($readable) {
              $readable = $false
              Log "$id setvalue field unreadable, clipboard-paste fallback once"
              try {
                Set-Clipboard -Value $want
                $el.SetFocus()
                Start-Sleep -Milliseconds 300
                [System.Windows.Forms.SendKeys]::SendWait("^a")
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait("^v")
                Start-Sleep -Milliseconds 600
              } catch { }
            }
            break
          }
          if ($got -eq $want) { break }
          Log "$id setvalue retry $attempt (readback got=$got want=$want)"
          try {
            Set-Clipboard -Value $want
            $el.SetFocus()
            Start-Sleep -Milliseconds 300
            [System.Windows.Forms.SendKeys]::SendWait("^a")
            Start-Sleep -Milliseconds 150
            [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
            Start-Sleep -Milliseconds 150
            [System.Windows.Forms.SendKeys]::SendWait("^v")
            Start-Sleep -Milliseconds 600
          } catch { }
        }
        # 可回读字段终审：3 轮后仍不一致＝真红；读不回（密码框类）不硬红
        if ($readable) {
          $fin = $null
          try { $fin = ($el.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).Current.Value } catch { }
          if ($null -ne $fin -and $fin -ne $want) { throw "set value verify failed (got=$fin want=$want)" }
        }
      }
      'tree-contains' {
        # 保存→RebuildRoots 异步重建，单次读树会竞速（#76 S06 误报嫌疑）：轮询 10 秒等节点出现
        $needle = Tpl $s.value
        $txt = ''
        for ($i = 0; $i -lt 10; $i++) {
          $treeEl = Find-ElWait @{ automationId = 'ConnTree' } 6 $mainRoot
          $sc = if ($treeEl) { $treeEl } else { $mainRoot }
          $txt = Get-ScopeText $sc
          if ($txt.Contains($needle)) { break }
          Start-Sleep -Seconds 1
        }
        if (-not $txt.Contains($needle)) { throw "tree text missing: $needle" }
      }
      'tree-contains-all' {
        $needles = @($s.value | ForEach-Object { Tpl ([string]$_) })
        $txt = ''
        for ($i = 0; $i -lt 10; $i++) {
          $treeEl = Find-ElWait @{ automationId = 'ConnTree' } 6 $mainRoot
          $sc = if ($treeEl) { $treeEl } else { $mainRoot }
          $txt = Get-ScopeText $sc
          $allFound = $true
          foreach ($v in $needles) { if (-not $txt.Contains($v)) { $allFound = $false; break } }
          if ($allFound) { break }
          Start-Sleep -Seconds 1
        }
        foreach ($v in $needles) {
          if (-not $txt.Contains($v)) {
            # #153 取证先行（MSSQL S09 三轮同模式失败）：树全文 dump（限 4000 字符，不再 300 截断）
            # ＋ 应用日志装载/连接相关行入证据，定谳「装库没载入 vs 目录查询没返回 vs 读树口径」
            $snap = ($txt -replace '\r?\n', ' | ')
            if ($snap.Length -gt 4000) { $snap = $snap.Substring(0, 4000) }
            Push-Evidence "treetxt $snap"
            foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
              if (Test-Path $lg) {
                $errLines = @(Get-Content $lg -Tail 200 | Where-Object { $_ -match '连接|装载|展开|错误|error|Exception|catalog|tree' })
                if ($errLines.Count -gt 0) { Push-Evidence ("applog-conn " + (($errLines | Select-Object -Last 20) -join ' || ')) }
                break
              }
            }
            throw "tree text missing: $v"
          }
        }
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'expand' {
        # 修红五轮：可选 connScope——先定位连接节点，库级展开限缩其子树（S96ay 不再误展 conn2 空 main）
        $expScopeEl = $null
        $expConnName = ''
        if ($s.PSObject.Properties['connScope'] -and $s.connScope) {
          $expConnName = Tpl ([string]$s.connScope)
          $expScopeEl = Find-TreeItemBest $expConnName 15 $mainRoot $null
          if ($null -eq $expScopeEl) { throw "conn scope item not found: $expConnName" }
        }
        # 修红六轮：展开前先记日志长度——装载完成行以展开前偏移为界，避免装载先于等待完成而漏读
        $preLen = Get-TreeLogLen
        $el = Expand-TreeItem (Tpl $s.prefix) 15 $expScopeEl
        if ($null -eq $el) { throw "tree item not found: $(Tpl $s.prefix)" }
        # 修红六轮：等装载完成信号（日志装载行按 name/conn 精确匹配为主通道，ItemStatus 为辅），不再盲睡猜窗
        $loadT = 30
        if ($s.loadTimeout) { $loadT = [int]$s.loadTimeout }
        Wait-TreeLoaded $el $loadT (Tpl $s.prefix) $expConnName $preLen
        $sleepSec = 3
        if ($s.sleepAfter) { $sleepSec = [int]$s.sleepAfter }
        Start-Sleep -Seconds $sleepSec
      }
      'expand-keyboard' {
        # dd6edf3 轮定谳（treetxt 快照）：树文本一直读的是主窗回退（Find-ElWait ConnTree 从未命中），
        # 主窗 FindAll 实际读得到「📁 main」——库节点在且已渲染，只是没展开（表名 orders 缺）；
        # 旧 kb 扫描在 null 的 ConnTree scope 上被跳过才报 none，且嵌套项 ControlType 未必是 TreeItem。
        # 本轮：扫描回退主窗、不限 ControlType 按名找 main 节点；有 ExpandCollapse 就单元素展开（S07 同款已验证安全），
        # 没有就 Select＋SetFocus＋{RIGHT}；S09 仍按真实表清单终审
        $sel = Select-TreeItem (Tpl $s.selectPrefix) 10
        if ($null -eq $sel) { throw "tree item not found: $(Tpl $s.selectPrefix)" }
        try { $sel.SetFocus() } catch { }
        Start-Sleep -Milliseconds 500
        [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
        Start-Sleep -Milliseconds 800
        $needle = (Tpl $s.childPrefix) -replace '^[^\s]+\s+', ''
        $dbState = 'notfound'
        $dbItem = $null
        $itemNames = @()
        try {
          $scanRoot = $mainRoot
          $all = $scanRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
          foreach ($e in $all) {
            try {
              $nm = $e.Current.Name
              if (-not [string]::IsNullOrWhiteSpace($nm)) {
                $itemNames += $nm
                if ($dbItem -eq $null -and $nm -like ("*" + $needle + "*")) {
                  $dbItem = $e
                  try { $dbState = ($e.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState } catch { $dbState = 'no-pattern' }
                }
              }
            } catch { }
          }
        } catch { }
        Push-Evidence ("kb-tree-items " + (($itemNames | Select-Object -First 20) -join ' | '))
        Push-Evidence "kb-state $needle $dbState"
        if ($dbItem -and $dbState -ne 'Expanded') {
          # 3c05bf6 轮定谳：单元素 Expand() 打上后状态仍 Collapsed——UIA 展开对库子节点静默无效（连接根节点 S07 同款却成功）。
          # 有界自愈序列，每步复读状态入账：
          # A) Expand() 重试一发；B) Select＋SetFocus＋{RIGHT} 键盘；C) 再 {RIGHT}（焦点已在节点上时展开）
          try {
            ($dbItem.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Expand()
            Start-Sleep -Milliseconds 1500
            $dbState = ($dbItem.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState
          } catch { $dbState = 'expand-threw' }
          Push-Evidence "kb-state-afterA $needle $dbState"
          if ($dbState -ne 'Expanded') {
            try {
              try { ($dbItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)).Select() } catch { }
              try { $dbItem.SetFocus() } catch { }
              Start-Sleep -Milliseconds 400
              [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
              Start-Sleep -Milliseconds 1500
              try { $dbState = ($dbItem.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState } catch { $dbState = 'kbB-threw' }
            } catch { $dbState = 'kbB-threw' }
            Push-Evidence "kb-state-afterB $needle $dbState"
          }
          if ($dbState -ne 'Expanded') {
            try {
              [System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
              Start-Sleep -Milliseconds 1500
              try { $dbState = ($dbItem.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)).Current.ExpandCollapseState } catch { $dbState = 'kbC-threw' }
            } catch { $dbState = 'kbC-threw' }
            Push-Evidence "kb-state-afterC $needle $dbState"
          }
          # 终态复核：不论状态账如何，重新全名扫一遍看表名是否已落地
          try {
            $all2 = $mainRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
            $names2 = @()
            foreach ($e2 in $all2) {
              try { $n2 = $e2.Current.Name; if (-not [string]::IsNullOrWhiteSpace($n2)) { $names2 += $n2 } } catch { }
            }
            Push-Evidence ("kb-tree-items-after " + (($names2 | Select-Object -First 24) -join ' | '))
          } catch { }
        }
        Assert-AppAlive "expand-keyboard $(Tpl $s.selectPrefix)"
        Push-Evidence ("expand-kb-ok {0} child={1} state={2}" -f (Tpl $s.selectPrefix), $needle, $dbState)
        $sleepSec = 3
        if ($s.sleepAfter) { $sleepSec = [int]$s.sleepAfter }
        Start-Sleep -Seconds $sleepSec
      }
      'select' {
        $el = Select-TreeItem (Tpl $s.prefix) 10
        if ($null -eq $el) { throw "tree item not found: $(Tpl $s.prefix)" }
        Start-Sleep -Seconds 1
      }
      'menu' {
        # #88 S11 连三轮崩且 applog 零打点＝死点在步内未细分辨：找按钮/Invoke/找菜单项逐段留证（崩前最后一条即凶手段位）
        Push-Evidence "menu-find-start"
        $btn = Find-ElWait @{ automationId = $s.buttonAutomationId } 6 $mainRoot
        if ($null -eq $btn) { $btn = Find-ElWait @{ controlType = 'Button'; name = $s.buttonAutomationId } 3 $mainRoot }
        if ($null -eq $btn) { throw "menu button not found: $($s.buttonAutomationId)" }
        Push-Evidence "menu-button-found"
        # 云531修红（run530 seg1/mssql-c1 S79 同签名定谳）：菜单项一次找不到即红——弹层开合是瞬态，
        # 焦点漂移即收口。改重试：夺前台→Invoke 按钮→找项，两轮不中才红
        $item = $null
        for ($mAtt = 1; $mAtt -le 2 -and $null -eq $item; $mAtt++) {
          Force-AppForeground $id | Out-Null
          Start-Sleep -Milliseconds 400
          Invoke-El $btn
          Push-Evidence "menu-button-invoked att=$mAtt"
          # 菜单项先从主窗根找（弹层挂在应用窗 UIA 树内），桌面全根全扫是压舱雷，找不到再降级全根
          $item = Find-ElWait @{ name = (Tpl $s.itemName) } 6 $mainRoot
          if ($null -eq $item) { $item = Find-ElWait @{ name = (Tpl $s.itemName) } 4 $null }
          if ($null -eq $item -and $mAtt -eq 1) {
            Push-Evidence "menu-item-miss att=1, esc and retry"
            try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
            Start-Sleep -Milliseconds 700
          }
        }
        if ($null -eq $item) { throw "menu item not found: $($s.itemName)" }
        Push-Evidence "menu-item-found"
        Invoke-El $item
        Push-Evidence "menu-item-invoked"
        Start-Sleep -Seconds 3
        # #320 到达复核：计划声明 arrivalLog 时轮询 applog，未到达则回前台重开菜单补点一发（只补一次）
        if ($s.arrivalLog) {
          $needle = Tpl ([string]$s.arrivalLog)
          $arrived = $false
          for ($ai = 0; $ai -lt 5; $ai++) {
            if (((Get-AppLogTail 60) -join "`n").Contains($needle)) { $arrived = $true; break }
            Start-Sleep -Seconds 1
          }
          if (-not $arrived) {
            Log "$id menu arrival missing, retry once with foreground"
            Push-Evidence "$id menu-arrival-retry"
            Force-AppForeground $id | Out-Null
            Start-Sleep -Milliseconds 400
            Invoke-El $btn
            Start-Sleep -Milliseconds 600
            $item2 = Find-ElWait @{ name = (Tpl $s.itemName) } 6 $mainRoot
            if ($null -eq $item2) { $item2 = Find-ElWait @{ name = (Tpl $s.itemName) } 4 $null }
            if ($null -ne $item2) { Invoke-El $item2; Push-Evidence "$id menu-item-reinvoked" }
            Start-Sleep -Seconds 3
          }
        }
      }
      'query' {
        $ed = Find-ElWait @{ automationId = 'work-editor' } 15 $mainRoot
        if ($null -eq $ed) { throw "work-editor not found" }
        # #245 追修：编辑器已有内容（第二查询步起）先开新查询页签，杜绝 ^a/DEL 清空竞态叠罗汉；
        # 云481修红：占位符不算脏（Test-EditorBlank 判空），旧判据每步误开新页签
        $curContent = Read-EditorTextSafe $ed $mainRoot
        if (-not (Test-EditorBlank $curContent)) {
          Push-Evidence "$id editor-dirty, fresh tab"
          $fresh = Open-FreshQueryTab $mainRoot
          if ($null -ne $fresh) { $ed = $fresh }
        }
        # 云481修红（run46490010150/46491128504 全量 query/editor-set 红定谳）：ValuePattern.SetValue
        # 在云机恒抛（聚焦恢复后仍抛，回读恒占位符，异常消息本轮起落日志）——云机 UIA 写通道不可用，
        # 落字只能走键盘级粘贴（run472 叠加签名即粘贴落字实锤）。改双通道：ValuePattern 先行（本地可用），
        # 抛或不中即剪贴板整段粘贴；每轮未中先开新查询页签拿干净编辑器再重试，脏底叠加无从发生
        $sqlText = Tpl $s.sql
        $setOk = $false
        foreach ($attempt in 1..4) {
          $ed = Find-EditorActive $mainRoot
          if ($null -eq $ed) { throw "work-editor not found" }
          try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }   # 收补全浮层（若开）
          Start-Sleep -Milliseconds 300
          Force-AppForeground "$id editor-set" | Out-Null
          try { $ed.SetFocus() } catch { }
          Start-Sleep -Milliseconds 400
          # 焦点护栏（press-keys 同口径）：焦点不在编辑器时鼠标点入再复核
          try {
            $fe = [System.Windows.Automation.AutomationElement]::FocusedElement
            if ($null -eq $fe -or $fe.AutomationId -ne 'work-editor') {
              try { Click-ElMouse $ed 'left' } catch { try { $ed.SetFocus() } catch { } }
              Start-Sleep -Milliseconds 400
            }
          } catch { }
          try {
            ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue($sqlText)
          } catch { Log "$id editor SetValue attempt $attempt threw: $($_.Exception.Message)" }
          Start-Sleep -Milliseconds 800
          $got = Read-ElTextOwn $ed
          if ($null -ne $got -and $got.Trim() -eq $sqlText.Trim()) { $setOk = $true; break }
          # 通道二：剪贴板整段粘贴（键盘级输入，不受 UIA 写限制；干净编辑器上无叠加源）
          try {
            Set-Clipboard -Value $sqlText
            # 云512修红：粘贴前原地清空（不依赖 ^a）——新页签自带脚手架句，粘贴落光标处叠句（S74 同源）
            $null = Clear-EditorInPlace $ed $id
            [System.Windows.Forms.SendKeys]::SendWait('^v')
          } catch { Log "$id editor paste attempt $attempt threw: $($_.Exception.Message)" }
          Start-Sleep -Milliseconds 800
          $got = Read-ElTextOwn $ed
          if ($null -ne $got -and $got.Trim() -eq $sqlText.Trim()) { $setOk = $true; break }
          if ($null -eq $got) { Log "$id editor-verify retry $attempt unreadable (defer to ledger)" }
          else { Log "$id editor-verify retry $attempt got=$got" }
          # 未中即开新页签拿干净编辑器，杜绝脏底叠加；云496根修：开不出重试三次（云机静默失败实锤），全败退回原地清空
          $freshOk = $false
          foreach ($fr in 1..3) {
            $fresh = Open-FreshQueryTab $mainRoot
            if ($null -ne $fresh) { $ed = $fresh; $freshOk = $true; break }
            Start-Sleep -Seconds 1
          }
          if (-not $freshOk) {
            Log "$id fresh-tab failed x3, fallback in-place clear"
            try { ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue('') } catch { }
            Start-Sleep -Milliseconds 400
            try {
              $ed.SetFocus() | Out-Null
              Start-Sleep -Milliseconds 300
              [System.Windows.Forms.SendKeys]::SendWait("^a")
              Start-Sleep -Milliseconds 150
              [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
            } catch { }
          }
          Start-Sleep -Seconds 1
        }
        if (-not $setOk) {
          $ed = Find-EditorActive $mainRoot
          $got = Read-ElTextOwn $ed
          if ($null -eq $got) { $got = Read-EditorTextSafe $ed $mainRoot }
          # 读不回＝脚本不可验证，交账本对账裁决；读到错内容才是硬红
          if ($null -ne $got -and $got.Trim() -ne $sqlText.Trim()) { throw "editor verify failed: sql mismatch after retries (got=$got)" }
          if ($null -eq $got) { Log "$id editor-verify final unreadable, deferring to ledger check" }
        }
        Start-Sleep -Milliseconds 300
        # 云497修红：执行钮落活动页签（FindFirst 恒中最旧页签＝执行落错页签）
        $run = Find-IdLatest 'work-run' 6 $mainRoot
        if ($null -eq $run) { throw "work-run not found" }
        Invoke-El $run
        # 段位锚点：机器死在点击执行前后一眼可辨
        Push-Evidence "$id run-invoked"
        # 账本对账制（run 94/95/96 八连死实锤：机器集中死于点击执行后的 UIA 读结果轮询；产品执行实测仅 1ms 且截图健在）：
        # 彻底放弃点击后 UIA 轮询——睡 3 秒、截图、直接读应用日志 [执行账] 行对账，零 UIA
        $expects = @()
        foreach ($v in $s.expectContains) { $expects += (Tpl $v) }
        Start-Sleep -Seconds 3
        try { Save-Shot "ev-shot-result-$id.png" } catch { }
        Push-Evidence "$id result-shot"
        $ledger = $null
        foreach ($lg in @('D:\TaoDBMData\TaoDBM\logs\taodbm.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\logs\taodbm.log'))) {
          if (Test-Path $lg) {
            $ledger = (Get-Content $lg -Tail 40 | Where-Object { $_ -match '\[执行账\]' } | Select-Object -Last 1)
            break
          }
        }
        if (-not $ledger) { throw "execution ledger missing (no [执行账] line in applog)" }
        Log "$id ledger: $ledger"
        if ($ledger -match 'error=') { throw "execution error: $ledger" }
        $allHit = $true
        foreach ($want in $expects) { if (-not $ledger.Contains($want)) { $allHit = $false } }
        if (-not $allHit) { throw "query result mismatch: expected $(($expects -join ',')) not found in ledger" }
        Push-Evidence "$id ledger-hit"
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'mouse-click' {
        # 真鼠标点击（left/right/double）：Tapped/DoubleTapped/ContextFlyout 只认实体鼠标事件
        $el = Find-ElWait $s.find 10 $mainRoot
        if ($null -eq $el) { throw "mouse target not found" }
        $mode = 'left'
        if ($s.button) { $mode = $s.button }
        # 云437 修红（测试岗）：clickOffset 偏移点击——网格数据行/表头 TextBlock UIA 不可见（seg2 S24/seg3 S27 实锤），
        # 改对 work-results 元素矩形按偏移落点（dx/dy 相对元素左上角）；声明偏移时只按偏移点一次，不先点元素中心
        if ($s.clickOffset) {
          $orr = $el.Current.BoundingRectangle
          if ($orr.IsEmpty) { throw "offset base has empty rect" }
          $ox = [int]($orr.X + (Tpl ([double]$s.clickOffset.dx)))
          $oy = [int]($orr.Y + (Tpl ([double]$s.clickOffset.dy)))
          # 云459修红（seg2 S22/S23 实锤）：偏移点击单发不可靠（S22 点完 S23 锚账缺失，红场无排序箭头）——
          # 计划声明 untilLog 时点后等 2s 查锚账，未中重试（最多 4 次）；坐标与元素矩形落证据可核对几何
          $untilLog = $null
          if ($s.PSObject.Properties['untilLog']) { $untilLog = (Tpl ([string]$s.untilLog)) }
          $tries = 1
          if ($untilLog) { $tries = 4 }
          for ($t = 1; $t -le $tries; $t++) {
            Push-Evidence "$id offset-click t=$t ox=$ox oy=$oy rect=$([int]$orr.X),$([int]$orr.Y),$([int]$orr.Width),$([int]$orr.Height)"
            [MouseNative]::Click($ox, $oy, ($mode -eq 'right'), ($mode -eq 'double'))
            if (-not $untilLog) { break }
            Start-Sleep -Seconds 2
            if (((Get-AppLogTail 200) -join "`n").Contains($untilLog)) { Push-Evidence "$id until-log-hit t=$t"; break }
            if ($t -lt $tries) { Push-Evidence "$id until-log-miss t=$t" }
          }
        } else {
          Click-ElMouse $el $mode
        }
        Start-Sleep -Seconds 2
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'invoke' {
        # 云438修红（主班降级自查，seg3 S37/S39 实锤）：智能工具页签内 smart-register/smart-center
        # 按钮在折叠区下方屏外，空矩形沿祖先链滚动修复未生效——改 UIA InvokePattern 直调
        # （按钮有 Click 事件，Invoke 可用且不受屏外影响）
        $el = Find-ElWait $s.find 10 $mainRoot
        if ($null -eq $el) { throw "invoke target not found" }
        if (-not (Invoke-El $el)) { throw "invoke pattern failed" }
        Start-Sleep -Seconds 2
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'stop-query' {
        # #01 停止按钮实效断言 v3（2026-11-28 二次修红，run 46026058698 实锤）：长查执行中 UI 线程忙，
        # UIA FindFirst 找 work-stop 阻塞 100s+（0x80131505），停止根本没点上。改为执行前先定位停止钮
        # 并缓存屏幕坐标（按钮常驻工具栏仅禁用态，矩形稳定），执行后按坐标实体点击，忙窗零 UIA；
        # 断言读账 tail-60 扩到 tail-400（设计助手逐格刷屏已删，双保险防执行账被挤出窗）。
        $ed = Find-ElWait @{ automationId = 'work-editor' } 15 $mainRoot
        if ($null -eq $ed) {
          # 云483修红（S74 同族口径）：编辑器不在场先开新查询页签自愈，不再直接红
          Push-Evidence "$id editor-missing, fresh tab recover"
          $fresh = Open-FreshQueryTab $mainRoot
          if ($null -ne $fresh) { $ed = $fresh } else { $ed = Find-ElWait @{ automationId = 'work-editor' } 10 $mainRoot }
          if ($null -eq $ed) { throw "work-editor not found" }
        }
        try { $ed.SetFocus() } catch { }
        Start-Sleep -Milliseconds 400
        # 云437 修红（测试岗，seg2 S20 实锤）：置文后不回读，编辑器实际内容被截断（只剩 SQL 尾段）→
        # 语法错横幅→执行即败→_cancelable=false (WorkTab.cs:808)→点停走 stop-unsupported 分支无回执。
        # 云440 追修（seg2 S20 再红实锤）：原地重试在脏编辑器上追加（回读每轮 +119）——改 Set-EditorSqlRobust
        # 助手（清空＋剪贴板整段粘贴重试，editor-set 同口径；null 读回=放行交账本裁决）
        # 云441 追修（seg2 S20 三红实锤）：红场截图两个查询页签并存——回读兜底跨元素重找落到错页签，
        # 置文重试全在错页签上叠，置文耗时过长查询先跑完（停止钮已禁用、结果 5000 行落账），点停自然无回执。
        # 改：置文前编辑器有内容先开新查询页签（editor-set 同口径）拿干净编辑器；回读已改 Read-ElTextOwn 只读本元素
        # 云497修红：置文页签必须与执行/点停同页——改取活动页签（最后一个）编辑器
        $ed = Find-EditorActive $mainRoot
        if ($null -eq $ed) { throw "work-editor not found" }
        $curEd = Read-ElTextOwn $ed
        if (-not (Test-EditorBlank $curEd)) {
          Push-Evidence "$id editor-dirty, fresh tab"
          $fresh = Open-FreshQueryTab $mainRoot
          if ($null -ne $fresh) { $ed = $fresh }
        }
        $wantSql = (Tpl $s.sql)
        # 云535修红（run46988643216 第6轮定谳）：子进程预热后 82 秒读诊断账整份为空＝pwsh 冷启 2-3 分钟
        # （run530 实锤），预热贴着 run 派生时整个点停窗都在启动中，子进程从未进搜索循环——「禁用态预定位
        # 成功、启用态探不到」实为「启动完时查询早已结束」。修法：预热前移到置文前（置文约 35 秒＋执行窗
        # 吸收启动），子进程改触发文件门控——触发前零 UIA 完全惰性不干扰他步，主流程执行派发即写触发，
        # 子进程见触发秒级开搜；诊断账直落走查证据目录搭归档通配车，跑机销毁也留档。
        $invChild = @'
param([int]$AppPid, [long]$MainHwnd)
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
$evPath = 'ev-applog-stopinvoker.txt'
function Dbg([string]$m) { try { ("{0} {1}" -f (Get-Date -Format 'HH:mm:ss.fff'), $m) | Add-Content -Path $evPath } catch { } }
Dbg ("boot pid={0} scriptStart={1}" -f $PID, (Get-Date -Format 'HH:mm:ss.fff'))
$rectPath = Join-Path $env:TEMP 'tao-stop-rect.txt'
$trigPath = Join-Path $env:TEMP 'tao-stop-trigger.txt'
$donePath = Join-Path $env:TEMP 'tao-stop-done.txt'
function Save-StopRect($el, $path) {
  try {
    $r = $el.Current.BoundingRectangle
    if (-not $r.IsEmpty) { Set-Content -Path $path -Value ('{0} {1}' -f [int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2)) -Encoding Ascii }
  } catch { }
}
# 暖等窗：触发前零 UIA（崩溃隔离＋不干扰他步），300 秒硬顶；done 先到＝启动太迟错过窗口
$sw = [System.Diagnostics.Stopwatch]::StartNew()
$triggered = $false
$lastWaitLog = -30.0
while ($sw.Elapsed.TotalSeconds -lt 300) {
  if (Test-Path $trigPath) { $triggered = $true; break }
  if (Test-Path $donePath) { Dbg 'exit: done before trigger (boot too late, window missed)'; exit 5 }
  if (($sw.Elapsed.TotalSeconds - $lastWaitLog) -ge 30) { $lastWaitLog = $sw.Elapsed.TotalSeconds; Dbg ("warm-wait t={0:F0}s" -f $sw.Elapsed.TotalSeconds) }
  Start-Sleep -Milliseconds 500
}
if (-not $triggered) { Dbg 'no trigger in 300s'; exit 6 }
Dbg ("trigger seen t={0:F1}s" -f $sw.Elapsed.TotalSeconds)
# 搜索根：主窗句柄直取（免桌面全树行走）；失败退桌面根
$root = [System.Windows.Automation.AutomationElement]::RootElement
if ($MainHwnd -ne 0) { try { $hw = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$MainHwnd); if ($null -ne $hw) { $root = $hw; Dbg 'root=main-window' } } catch { Dbg ("root fallback desktop: " + $_.Exception.Message) } }
# CacheRequest：enabled/name/rect 一次跨进程取齐，忙窗免逐属性阻塞
$req = New-Object System.Windows.Automation.CacheRequest
$req.TreeScope = [System.Windows.Automation.TreeScope]::Descendants
$null = $req.Add([System.Windows.Automation.AutomationElement]::IsEnabledProperty)
$null = $req.Add([System.Windows.Automation.AutomationElement]::NameProperty)
$null = $req.Add([System.Windows.Automation.AutomationElement]::BoundingRectangleProperty)
$condId = New-Object System.Windows.Automation.AndCondition(
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $AppPid)),
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'work-stop')))
# 换定位条件：AutomationId 零命中 20 秒后补 Name 条件（Content 直取名；[char] 拼接防 ASCII 落盘转码）
$stopName = [string][char]0x25A0 + ' ' + [string][char]0x505C + [string][char]0x6B62
$condName = New-Object System.Windows.Automation.AndCondition(
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $AppPid)),
  (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $stopName)))
$stopEl = $null
$everEnabled = $false
$seenN = -1
$lastLog = -2.0
$lastHit = $sw.Elapsed.TotalSeconds
$useName = $false
while ($sw.Elapsed.TotalSeconds -lt 300) {
  if (Test-Path $donePath) { Dbg 'done file seen in search loop, exit'; if (-not $everEnabled) { exit 5 }; break }
  $cond = $condId
  if ($useName) { $cond = $condName }
  $t0 = Get-Date
  $all = $null
  try { $all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond) } catch { Dbg ("findall threw: " + $_.Exception.Message) }
  $dur = [int]((Get-Date) - $t0).TotalMilliseconds
  $n = 0; if ($null -ne $all) { $n = $all.Count }
  if ($n -gt 0) {
    $lastHit = $sw.Elapsed.TotalSeconds
    if ($useName) { $useName = $false; $seenN = -1; Dbg 'name-condition hit, back to id condition' }
    if ($seenN -ne $n) {
      $seenN = $n
      Dbg ("work-stop count={0} findDur={1}ms" -f $n, $dur)
      for ($i = 0; $i -lt $n; $i++) {
        $ei = ''; try { $ei = $all[$i].Current.IsEnabled } catch { $ei = 'err' }
        $ni = ''; try { $ni = $all[$i].Current.Name } catch { }
        Dbg ("  [{0}] enabled={1} name={2}" -f $i, $ei, $ni)
      }
    }
    $stopEl = $all[$n - 1]
    $en = ''; try { $en = $stopEl.Current.IsEnabled } catch { $en = 'err' }
    if ($en -eq $true) { $everEnabled = $true; Save-StopRect $stopEl $rectPath; Dbg ("enabled hit t={0:F1}s rect-saved" -f $sw.Elapsed.TotalSeconds); break }
    if (($sw.Elapsed.TotalSeconds - $lastLog) -ge 2) { $lastLog = $sw.Elapsed.TotalSeconds; Dbg ("poll t={0:F1}s enabled={1} findDur={2}ms" -f $sw.Elapsed.TotalSeconds, $en, $dur) }
  } else {
    if (($sw.Elapsed.TotalSeconds - $lastLog) -ge 2) { $lastLog = $sw.Elapsed.TotalSeconds; Dbg ("no work-stop t={0:F1}s findDur={1}ms" -f $sw.Elapsed.TotalSeconds, $dur) }
    if (-not $useName -and ($sw.Elapsed.TotalSeconds - $lastHit) -ge 20) { $useName = $true; $seenN = -1; Dbg ("id-condition empty {0:F0}s, switching to name condition" -f ($sw.Elapsed.TotalSeconds - $lastHit)) }
  }
  Start-Sleep -Milliseconds 500
}
if ($null -eq $stopEl) { Dbg 'work-stop not found in window'; exit 3 }
if (-not $everEnabled) { Dbg 'stop-never-enabled in window (query not running or UI idle)'; exit 4 }
# 可用后循环 Invoke：每 2 秒重发直到窗结束；每轮重找（页签重试口径）＋回写 rect
$invN = 0
while ($sw.Elapsed.TotalSeconds -lt 300) {
  if (Test-Path $donePath) { Dbg ("done file seen in invoke loop after n={0}, exit" -f $invN); break }
  $invN++
  $all2 = $null
  try { $all2 = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $condId) } catch { Dbg ("invoke findall threw: " + $_.Exception.Message) }
  if ($null -ne $all2 -and $all2.Count -gt 0) { $stopEl = $all2[$all2.Count - 1] }
  Save-StopRect $stopEl $rectPath
  $en2 = ''; try { $en2 = $stopEl.Current.IsEnabled } catch { $en2 = 'err' }
  try {
    $stopEl.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    Dbg ("invoke n={0} sent enabled={1} t={2:F1}s" -f $invN, $en2, $sw.Elapsed.TotalSeconds)
  } catch { Dbg ("invoke n={0} threw: {1}" -f $invN, $_.Exception.Message) }
  Start-Sleep -Milliseconds 2000
}
Dbg ("invoke loop done n={0}" -f $invN)
exit 0
'@
        $invScript = Join-Path $env:TEMP 'tao-stop-invoker.ps1'
        Set-Content -Path $invScript -Value $invChild -Encoding Ascii
        $pwshExe = (Get-Process -Id $PID).Path
        # 诊断账/触发/完成/坐标文件每次尝试从零起，杜绝跨轮串账串坐标
        $evInvPath = 'ev-applog-stopinvoker.txt'
        $rectPath = Join-Path $env:TEMP 'tao-stop-rect.txt'
        $trigPath = Join-Path $env:TEMP 'tao-stop-trigger.txt'
        $donePath = Join-Path $env:TEMP 'tao-stop-done.txt'
        foreach ($f in @($evInvPath, $rectPath, $trigPath, $donePath)) { try { Remove-Item $f -Force -ErrorAction SilentlyContinue } catch { } }
        Log "$id stop-query pre-warming isolated child invoker (early, trigger-gated)"
        $invProc = Start-Process -FilePath $pwshExe -ArgumentList @('-NoProfile', '-File', $invScript, [string]$proc.Id, [string]$handle) -PassThru -WindowStyle Hidden
        Log ("$id stop-query child invoker pre-warmed pid={0}" -f $invProc.Id)
        $null = Set-EditorSqlRobust $ed $wantSql $mainRoot $id
        Start-Sleep -Milliseconds 600
        # 云483插桩（run46499599756 seg2 定谳）：S20 日志止于置文完成、无 step-fail 落账＝进程级死亡，
        # 在 UIA 调用间逐点留痕，下轮死亡一眼定位到行
        Log "$id stop-query editor set done, locating run/stop buttons"
        $run = Find-ElWait @{ automationId = 'work-run' } 6 $mainRoot
        if ($null -eq $run) { throw "work-run not found" }
        $stop = Find-ElWait @{ automationId = 'work-stop' } 6 $mainRoot
        if ($null -eq $stop) { throw "work-stop not found" }
        # 云497修红：执行/点停按钮落活动页签——FindFirst 命中最旧页签禁用停止钮＝Invoke 空转无回执（S20 实锤）
        $run = Find-IdLatest 'work-run' 6 $mainRoot
        if ($null -eq $run) { throw "work-run not found" }
        $stop = Find-IdLatest 'work-stop' 6 $mainRoot
        if ($null -eq $stop) { throw "work-stop not found" }
        $unsupSeen = $false
        Log "$id stop-query buttons located, caching stop rect"
        $sr = $stop.Current.BoundingRectangle
        if ($sr.IsEmpty) { throw "work-stop empty rect" }
        $sx = [int]($sr.X + $sr.Width / 2)
        $sy = [int]($sr.Y + $sr.Height / 2)
        # 云444修红（seg2 S20 四红定谳）：长查执行中 UI 线程忙，UIA 读在忙窗完全不可用（0x80131505）——
        # 「点停前 UIA 断言停止钮可用」循环在忙窗每次阻塞 ~9s，95 秒全程读不到 IsEnabled，查询完成后如实报错。
        # 拆掉 UIA 前置断言，改纯 applog 竞态判定：记 [执行账] 基数 → Invoke run → sleep 2s → ESC →
        # 按缓存坐标实体点停 → 20s 内等回执（cancelled=1 / stop-sqlite-noninterruptible=1）；
        # 无回执且出现新 [执行账] → 诚实报错 query completed before stop click；无回执无新账 → no stop receipt。
        # 流式默认开（DBM_STREAMING 未设=on），SQLite 走流式通道 _cancelable=true，点停必有回执。
        $beforeSql = ([regex]::Matches(((Get-AppLogTail 400) -join "`n"), [regex]::Escape('[执行账] sql='))).Count

        Invoke-El $run
        # 云535修红：执行派发即写触发文件，预热子进程见触发秒级开搜（触发前零 UIA 完全惰性）
        try { Set-Content -Path $trigPath -Value ('triggered {0}' -f (Get-Date -Format 'HH:mm:ss.fff')) -Encoding Ascii } catch { }
        Log "$id stop-query trigger written, child invoker entering search"
        Push-Evidence "$id run-invoked-before-stop"
        Start-Sleep -Seconds 2
        # 云438修红（seg2 S20 实锤）：连接树右键菜单仍开着，停止键实体点击被菜单吃掉——点停前先发 {ESC} 关菜单再点
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Start-Sleep -Milliseconds 400
        # 云459修红（seg2 S20 六红定谳）：红场截图状态栏 89,041ms——查询共 89 秒，点停在执行第 4.4 秒，
        # 落点在执行中却零回执＝单次点击不可靠（菜单残影/前台漂移吞点击，445 前台修法未根治）。
        # 改重试通道：每轮 夺前台→缓存坐标直点→3s 等回执，无回执再点；点前前台 pid 落证据可查。
        $hit = $false; $clickN = 0
        # 云466修红（seg2 S20 七红定谳）：实体点击被残留浮层轻消散层吞（红场截图实锤）——补 UIA InvokePattern
        # 程序化直调通道：对缓存停止钮直接触发 Click，不吃浮层/焦点/前台；3s 等回执，命中即收，未命中再进坐标点击环
        # 云467修红（run 6087129 seg2 八红定谳）：执行中 UI 线程忙，前台线程 UIA GetCurrentPattern/Invoke
        # 跨进程调用阻塞 64s（run-invoked 23:44:40 → stop-invoke-failed 23:45:47），20s 点停窗被吃光、
        # 坐标点击环 0 次进入（no stop receipt after 0 clicks）。改后台 MTA 线程直调＋4s 等待：
        # 超时不再等（线程自生自灭，UIA 自身超时后自行退出），主流程照进坐标点击环；回执判定仍以 applog 为准。
        # 云494插桩（run46563813121/46570085390/46574760911 三轮定谳）：S20 死亡窗口收窄到 run-invoked 与
        # stop-invoke 证据之间（ev-meta 末笔 run-invoked-before-stop 04:39:41，job 止 04:40:01，无 step-fail 无 APP EXITED
        # ＝pwsh 进程级死亡；云483插桩只盖到 caching stop rect，本轮把窗口内逐点落日志，死亡定到位）
        Log "$id stop-query run invoked, child invoker polling, coordinate clicks next"
        # 云527修红：点停窗在进回执等待前取值，坐标点击环恒有整窗可用；云528加高 45 秒
        # 云531改：点停窗包进尝试环——首试无回执且诊断账判没起跑时，重置文重执行后再试一轮
        $hit = $false
        for ($stopAtt = 1; $stopAtt -le 2; $stopAtt++) {
          $clickN = 0
          $deadline = (Get-Date).AddSeconds(45)
          $dlHit = (Get-Date).AddSeconds(3)
          do {
            $tail = (Get-AppLogTail 400) -join "`n"
            if ($tail.Contains('[执行账] cancelled=1') -or $tail.Contains('[执行账] stop-sqlite-noninterruptible=1')) { $hit = $true; break }
            if (-not $unsupSeen -and $tail.Contains('[执行账] stop-unsupported=1')) { $unsupSeen = $true; Push-Evidence "$id stop-unsupported-seen" }
            Start-Sleep -Milliseconds 500
          } while ((Get-Date) -lt $dlHit)
          while ((Get-Date) -lt $deadline) {
            $fgH = [WinNative]::GetForegroundWindow()
            $fgPid = [uint32]0
            if ($fgH -ne [IntPtr]::Zero) { [void][WinNative]::GetWindowThreadProcessId($fgH, [ref]$fgPid) }
            Force-AppForeground 'stop-click' | Out-Null
            Start-Sleep -Milliseconds 300
            $clickN++
            # 云534修红（run46963264365 seg2 第6轮定谳）：停止 rect 在 run invoked 前缓存，run 起来后工具栏
            # 重排致缓存坐标失准＝12 击全部点空（探针账点击到达零命中、UI 线程存活）。修法：每击前重读子进程
            # 实时回写的真实坐标文件，命中即刷新；忙窗零 UIA，应用侧行为零改动。无文件＝子进程未探得，退缓存坐标。
            try {
              if (Test-Path $rectPath) {
                $rcParts = @((Get-Content $rectPath -First 1) -split '\s+' | Where-Object { $_ -ne '' })
                if ($rcParts.Count -ge 2) {
                  $nx = [int]$rcParts[0]; $ny = [int]$rcParts[1]
                  if ($nx -ne $sx -or $ny -ne $sy) {
                    Log ("$id stop-rect refreshed ({0},{1})->({2},{3})" -f $sx, $sy, $nx, $ny)
                    $sx = $nx; $sy = $ny
                  }
                }
              }
            } catch { }
            [MouseNative]::Click($sx, $sy, $false, $false)
            # 云535修红：OS 层落点探针——点击后回读光标与落点窗口归属（WindowFromPoint），定谳
            # 坐标失准/浮层吞点/落点对但未处理三分支：pid≠应用＝被别的窗吞，cls/坐标异常＝rect 失准
            try {
              $cp = New-Object WinProbe+PT
              [void][WinProbe]::GetCursorPos([ref]$cp)
              $wpH = [WinProbe]::WindowFromPoint($cp)
              $wpPid = [uint32]0
              $wpCls = ''
              if ($wpH -ne [IntPtr]::Zero) {
                [void][WinNative]::GetWindowThreadProcessId($wpH, [ref]$wpPid)
                $wpSb = New-Object System.Text.StringBuilder 256
                [void][WinNative]::GetClassNameW($wpH, $wpSb, 256)
                $wpCls = $wpSb.ToString()
              }
              Log ("$id stop-click-probe n=$clickN cur=({0},{1}) target=({2},{3}) wnd={4} cls={5} pid={6} appPid={7}" -f $cp.X, $cp.Y, $sx, $sy, $wpH, $wpCls, $wpPid, $proc.Id)
            } catch { Log "$id stop-click-probe threw: $($_.Exception.Message)" }
            # 云528修红：Push-Evidence（git add/commit/push）在点击环内每轮 ~10 秒——环内改轻量 Log
            Log "$id stop-click n=$clickN att=$stopAtt fgPid=$fgPid appPid=$($proc.Id)"
            $dlHit = (Get-Date).AddSeconds(3)
            do {
              $tail = (Get-AppLogTail 400) -join "`n"
              if ($tail.Contains('[执行账] cancelled=1') -or $tail.Contains('[执行账] stop-sqlite-noninterruptible=1')) { $hit = $true; break }
              if (-not $unsupSeen -and $tail.Contains('[执行账] stop-unsupported=1')) { $unsupSeen = $true; Push-Evidence "$id stop-unsupported-seen" }
              Start-Sleep -Milliseconds 500
            } while ((Get-Date) -lt $dlHit)
            if ($hit) { break }
          }
          if ($hit) { break }
          # 云444修红：无回执时分流定谳——出现新 [执行账]＝查询先跑完（点停落在完成窗），否则读诊断账分流
          $afterSqlNow = ([regex]::Matches(((Get-AppLogTail 400) -join "`n"), [regex]::Escape('[执行账] sql='))).Count
          if ($afterSqlNow -gt $beforeSql) { Save-AppLogSnapshot 's20'; try { Set-Content -Path $donePath -Value 'stop-done' -Encoding Ascii } catch { }; Push-Evidence "$id query-completed-before-stop"; throw "query completed before stop click (new execution ledger, no stop receipt)" }
          # 云531：点停窗后读子进程诊断账定谳——钮未出现/始终禁用＝查询没起跑，重置文重执行后再试
          # 云531审核修：诊断账只在子进程派生前清一次，重试轮会同时含首轮 stop-never-enabled 与次轮
          # invoke sent 两类行——整文件匹配会把「发过 Invoke 仍无回执」误判成「查询没起跑」，
          # app-side silent 签名在重试路径永远不可达。改判据：只要出现过 invoke sent＝应用侧静默；
          # 全程零 invoke 且钮未出现/始终禁用才走 never-started
          Start-Sleep -Seconds 3
          Save-AppLogSnapshot 's20'
          $dbgAll = @()
          # 云535修红：诊断账直落走查证据目录（ev-applog-stopinvoker.txt，搭归档通配车），跑机销毁也留档
          try { if (Test-Path $evInvPath) { $dbgAll = Get-Content $evInvPath } } catch { }
          Push-Evidence "$id no-stop-receipt (clicks=$clickN att=$stopAtt)"
          Push-Evidence ("$id stop-invoke-dbg-final " + (($dbgAll | Select-Object -Last 12) -join ' || '))
          # 云535修红：坐标文件是否写出随红场带出——子进程探得可用钮与否一眼定谳
          $rectPresent = $false
          try { $rectPresent = (Test-Path $rectPath) } catch { }
          Push-Evidence "$id stop-rect-file present=$rectPresent"
          $invEverSent = [bool]($dbgAll | Where-Object { $_ -match 'invoke n=\d+ sent' })
          if (-not $invEverSent -and (($dbgAll -join ' ') -match 'stop-never-enabled|work-stop not found')) {
            if ($stopAtt -ge 2) {
              $appTail2 = (Get-AppLogTail 400) -join "`n"
              if ($appTail2.Contains('[错误横幅]')) { Push-Evidence "$id error-banner-seen (editor content suspect, set channel unverifiable)" }
              try { Set-Content -Path $donePath -Value 'stop-done' -Encoding Ascii } catch { }
              throw "stop-query: query never started (stop button never enabled in two attempts; editor set unverifiable on this host)"
            }
            Push-Evidence "$id query-never-started, re-set text then retry run"
            Log "$id stop-query query never started, re-set editor text then retry run invoke"
            # 云519修红：重试先重置文（脏编辑器先开干净页签）再执行；预热子进程仍在 150 秒窗内继续轮询
            try {
              $ed2 = Find-EditorActive $mainRoot
              if ($null -ne $ed2) {
                $curEd2 = Read-ElTextOwn $ed2
                if (-not (Test-EditorBlank $curEd2)) {
                  $fresh2 = Open-FreshQueryTab $mainRoot
                  if ($null -ne $fresh2) { $ed2 = $fresh2 }
                }
                $null = Set-EditorSqlRobust $ed2 $wantSql $mainRoot $id
                Start-Sleep -Milliseconds 600
                Push-Evidence "$id retry-editor-reset-done"
              } else { Push-Evidence "$id retry-editor-not-found" }
            } catch { Push-Evidence "$id retry-editor-set-threw" }
            $run2 = Find-IdLatest 'work-run' 4 $mainRoot
            if ($null -ne $run2) { Invoke-El $run2 }
            # 云535修红：重试轮执行派发后重写触发文件——子进程若仍在暖等窗即开搜新页签；已进搜索环则无副作用
            try { Set-Content -Path $trigPath -Value ('retry {0}' -f (Get-Date -Format 'HH:mm:ss.fff')) -Encoding Ascii } catch { }
            Start-Sleep -Seconds 2
            continue
          }
          # 云535修红（run46988643216 第6轮定谳）：静态「sent invokes」文案在子进程诊断账为空时误导
          # （第6轮 stop-invoke-dbg-final 内容为空实为 pwsh 冷启吃光点停窗）——改证据分流三支如实定谳
          try { Set-Content -Path $donePath -Value 'stop-done' -Encoding Ascii } catch { }
          if ($invEverSent) { throw "stop not effective: no stop receipt after $clickN clicks (child invoker sent invokes, app-side stop chain silent)" }
          elseif ($dbgAll.Count -eq 0) { throw "stop not effective: no stop receipt after $clickN clicks (child invoker account empty, boot latency suspect)" }
          else { throw ("stop not effective: no stop receipt after $clickN clicks (child invoker tail: " + (($dbgAll | Select-Object -Last 3) -join ' || ') + ")") }
        }
        Push-Evidence "$id stop-receipt-hit"
        # 云535修红：回执命中即通知子进程收工退出（done 文件），不再空转到 300 秒硬顶
        try { Set-Content -Path $donePath -Value 'stop-done' -Encoding Ascii } catch { }
        # 云459修红：红场实测 500M 递归查询 89,041ms——90s 完成等账窗太贴边，放宽 180s
        $deadline = (Get-Date).AddSeconds(180)
        $hit = $false
        do {
          $tailArr = Get-AppLogTail 400
          $tail = $tailArr -join "`n"
          $afterSql = ([regex]::Matches($tail, [regex]::Escape('[执行账] sql='))).Count
          if ($tail.Contains('[执行账] cancelled=1') -or $afterSql -gt $beforeSql) { $hit = $true; break }
          Start-Sleep -Seconds 1
        } while ((Get-Date) -lt $deadline)
        if (-not $hit) { try { Set-Content -Path $donePath -Value 'stop-done' -Encoding Ascii } catch { }; throw "stop not effective: no completion ledger in applog" }
        Push-Evidence "$id completion-hit"
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }

      'export-csv' {
        # S17 四连死拆步版 v2（2026-11-20 夜批①）：UIA SetFocus 对该保存对话框必现 1.2s 循环失败（聚焦手段无效，11-19 定谳）。
        # 改走 Win32 句柄直取：GetClassName 过滤 #32770/Picker 类对话框 → FindWindowExW/GetDlgItem 定位文件名编辑框
        # → SetWindowTextW 写路径 + IDOK(=1) BM_CLICK 确认，全程零焦点依赖；句柄摸不到再回退键盘导航；
        # 仍不行由 allowMiss 弃步记 miss 续链（100s 守卫不变）
        $sw17 = [System.Diagnostics.Stopwatch]::StartNew()
        Push-Evidence "S17a start"
        $btn = Find-ElWait @{ automationId = 'work-export' } 6 $mainRoot
        if ($null -eq $btn) { $btn = Find-ElWait @{ name = '导出 ▾' } 4 $mainRoot }
        Push-Evidence "S17a btn-found=$($null -ne $btn)"
        # 云444修红（seg4b S78 实锤）：D⑤ 改造把「导出 CSV」收进「导出 ▾」菜单，work-csv 不再进工具栏
        # （UIA 树找不到）→ export-csv 动作 miss。改：点 work-export（_exportMoreBtn 新增 automationId，
        # name=导出 ▾ 兜底）开菜单 → 找 ExportCsv 菜单项（mainRoot 兜底桌面根）invoke → 后续保存对话框处理不变
        if ($null -eq $btn) { throw "work-export not found (导出 ▾)" }
        if ($sw17.Elapsed.TotalSeconds -gt 100) { throw "S17 guard exceeded before invoke" }
        Invoke-El $btn
        Push-Evidence "S17b export-menu-open"
        Start-Sleep -Seconds 1
        $miCsv = Find-ElWait @{ automationId = 'ExportCsv' } 6 $mainRoot
        if ($null -eq $miCsv) { $miCsv = Find-ElWait @{ automationId = 'ExportCsv' } 4 $desktop }
        Push-Evidence "S17b menuitem-found=$($null -ne $miCsv)"
        if ($null -eq $miCsv) { throw "ExportCsv menu item not found" }
        if ($sw17.Elapsed.TotalSeconds -gt 100) { throw "S17 guard exceeded before menu invoke" }
        Invoke-El $miCsv
        Push-Evidence "S17b invoked"
        Start-Sleep -Seconds 2
        if ($sw17.Elapsed.TotalSeconds -gt 100) { throw "S17 guard exceeded before dialog scan" }
        $picked = $false
        $script:s17logged = @()
        try {
          Push-Evidence "S17c dialog-scan-start"
          # run 202 定谳：UIA 桌面 FindAll 扫描是多轮走查暴毙统一死亡点（COM 崩溃无红账）；
          # 改纯 user32 EnumWindows 枚举顶层可见窗口，热点路径零 UIA
          # run 204: EnumWindows scriptblock delegate threw inside callback (S17c scan-err);
          # iterate top-level dialogs via FindWindowExW class walk instead - zero callback, zero UIA
          $dlgHwnds = New-Object System.Collections.Generic.List[IntPtr]
          $hScan = [IntPtr]::Zero
          do {
            $hScan = [WinNative]::FindWindowExW([IntPtr]::Zero, $hScan, '#32770', $null)
            if ($hScan -ne [IntPtr]::Zero -and [WinNative]::IsWindowVisible($hScan)) { $dlgHwnds.Add($hScan) | Out-Null }
          } while ($hScan -ne [IntPtr]::Zero)
          Push-Evidence "S17c dlg-count=$($dlgHwnds.Count)"
          foreach ($h in $dlgHwnds) {
            if ($sw17.Elapsed.TotalSeconds -gt 100) { Push-Evidence "S17c guard-break"; break }
            if ($h -eq $handle -or $h -eq [IntPtr]::Zero) { continue }
            try {
              $cn = New-Object System.Text.StringBuilder 256
              [WinNative]::GetClassNameW($h, $cn, 256) | Out-Null
              $cls = $cn.ToString()
              if ($script:s17logged -notcontains $cls) { $script:s17logged += $cls; Push-Evidence "S17c class=$cls" }
              if ($cls -notmatch '32770|Picker') { continue }
              # 句柄直取：经典 #32770 文件名编辑框直挂 Edit；Explorer 风格走 ComboBox 内 Edit
              $edit = [WinNative]::FindWindowExW($h, [IntPtr]::Zero, 'Edit', $null)
              if ($edit -eq [IntPtr]::Zero) {
                $cb = [WinNative]::FindWindowExW($h, [IntPtr]::Zero, 'ComboBox', $null)
                if ($cb -ne [IntPtr]::Zero) { $edit = [WinNative]::FindWindowExW($cb, [IntPtr]::Zero, 'Edit', $null) }
              }
              Push-Evidence "S17d edit-found=$($edit -ne [IntPtr]::Zero)"
              if ($edit -ne [IntPtr]::Zero) {
                $csvPath = Join-Path $PWD "ui-export-orders.csv"
                if (-not [WinNative]::SetWindowTextW($edit, $csvPath)) { Push-Evidence "S17d settext-fail" }
                else {
                  $ok = [WinNative]::GetDlgItem($h, 1)
                  Push-Evidence "S17d idok-found=$($ok -ne [IntPtr]::Zero)"
                  if ($ok -ne [IntPtr]::Zero) {
                    [WinNative]::SendMessageW($ok, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
                    Push-Evidence "S17d bmclick-sent"
                    $picked = $true
                    break
                  }
                }
              }
              # 键盘导航兜底（原路保留）：前置窗口后路径键入；仍失败则落 allowMiss
              try {
                Push-Evidence "S17d kbd-nav-attempt"
                Force-AppForeground 'S17d' | Out-Null
                Start-Sleep -Milliseconds 400
                [System.Windows.Forms.SendKeys]::SendWait("^a")
                Push-Evidence "S17d ctrl-a-sent"
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait((Escape-SendKeys (Join-Path $PWD "ui-export-orders.csv")))
                Push-Evidence "S17d path-sent"
                Start-Sleep -Milliseconds 300
                [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
                Push-Evidence "S17d enter-sent"
                $picked = $true
                break
              } catch { Push-Evidence "S17d kbd-nav-err" }
            } catch { Push-Evidence "S17d iter-err" }
          }
        } catch { Push-Evidence ("S17c scan-err " + $_.Exception.GetType().Name + ": " + (($_.Exception.Message -replace '\s+','_')) + "@" + $_.InvocationInfo.ScriptLineNumber) }
        Push-Evidence "S17d-resolved picked=$picked"
        Assert-AppAlive "S17c-after-scan"
        if (-not $picked) { throw "save picker not handled" }
        $csvPath = Join-Path $PWD "ui-export-orders.csv"
        $fileOk = $false
        for ($i = 0; $i -lt 6; $i++) {
          if (Test-Path $csvPath) { $fileOk = $true; break }
          Start-Sleep -Seconds 1
        }
        Push-Evidence "S17e file=$fileOk"
        if (-not $fileOk) { Log "S17 export file missing after 6s: $csvPath" }
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'open-query-tab' {
        # 修红四轮（run 48016939626 定谳）：work-import 只在查询页签工具栏——导入步前置开一个查询页签，
        # 否则 S96an 在设计辅助面板收场后找不到 work-import 直接红
        # （修红十四轮注：该定谳已被批次四格1 取代——导入入口现只在表数据页签工具栏、锚点 ImportXlsx，
        #   S96an-pre 已改 tree-context 查看数据；本 action 保留作通用查询页签前置能力）
        $fresh = Open-FreshQueryTab $mainRoot
        if ($null -eq $fresh) { throw "open-query-tab: fresh tab not opened" }
        Start-Sleep -Seconds 1
      }
      'import-csv' {
        # 覆盖补充批（2026-12-07 穷极覆盖令，断言清单第5项）：导入智慧匹配实效——
        # 点导入钮开文件对话框 → Win32 句柄直取填 S17 导出的 ui-export-orders.csv → IDOK，
        # 复用 export-csv 定谳的零焦点通道（UIA SetFocus 对该对话框必现 1.2s 循环失败，11-19 定谳）；
        # 句柄摸不到回退键盘导航；仍不行 allowMiss 弃步记 miss 续链
        # 修红十四轮（二十轮 run 49300135587 终账定谳）：导入入口现行锚点＝ImportXlsx（批次四格1 改锚，
        # WorkTab.cs 675 行覆盖 362 行旧值 work-import），且按钮只在表数据页签工具栏（WorkMode.TableData
        # 分支 449 行）——S96an-pre 已改开 __TBL1__ 表数据页签；查找顺序 ImportXlsx → 名「导入」→ work-import（旧锚兼容）
        $impBtn = Find-ElWait @{ automationId = 'ImportXlsx' } 6 $mainRoot
        if ($null -eq $impBtn) { $impBtn = Find-ElWait @{ name = '导入' } 4 $mainRoot }
        if ($null -eq $impBtn) { $impBtn = Find-ElWait @{ automationId = 'work-import' } 4 $mainRoot }
        if ($null -eq $impBtn) { throw "import button not found (ImportXlsx/导入/work-import)" }
        Invoke-El $impBtn
        Push-Evidence "import-btn-invoked"
        Start-Sleep -Seconds 2
        $picked = $false
        $csvPath = Join-Path $PWD "ui-export-orders.csv"
        try {
          $dlgHwnds = New-Object System.Collections.Generic.List[IntPtr]
          $hScan = [IntPtr]::Zero
          do {
            $hScan = [WinNative]::FindWindowExW([IntPtr]::Zero, $hScan, '#32770', $null)
            if ($hScan -ne [IntPtr]::Zero -and [WinNative]::IsWindowVisible($hScan)) { $dlgHwnds.Add($hScan) | Out-Null }
          } while ($hScan -ne [IntPtr]::Zero)
          Push-Evidence "import dlg-count=$($dlgHwnds.Count)"
          foreach ($h in $dlgHwnds) {
            if ($h -eq $handle -or $h -eq [IntPtr]::Zero) { continue }
            try {
              $cn = New-Object System.Text.StringBuilder 256
              [WinNative]::GetClassNameW($h, $cn, 256) | Out-Null
              if ($cn.ToString() -notmatch '32770|Picker') { continue }
              $edit = [WinNative]::FindWindowExW($h, [IntPtr]::Zero, 'Edit', $null)
              if ($edit -eq [IntPtr]::Zero) {
                $cb = [WinNative]::FindWindowExW($h, [IntPtr]::Zero, 'ComboBox', $null)
                if ($cb -ne [IntPtr]::Zero) { $edit = [WinNative]::FindWindowExW($cb, [IntPtr]::Zero, 'Edit', $null) }
              }
              Push-Evidence "import edit-found=$($edit -ne [IntPtr]::Zero)"
              if ($edit -ne [IntPtr]::Zero) {
                if ([WinNative]::SetWindowTextW($edit, $csvPath)) {
                  $ok = [WinNative]::GetDlgItem($h, 1)
                  if ($ok -ne [IntPtr]::Zero) {
                    [WinNative]::SendMessageW($ok, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
                    Push-Evidence "import bmclick-sent"
                    $picked = $true
                    break
                  }
                }
              }
            } catch { Push-Evidence "import iter-err" }
          }
        } catch { Push-Evidence ("import scan-err " + $_.Exception.GetType().Name) }
        if (-not $picked) {
          try {
            Push-Evidence "import kbd-nav-attempt"
            Force-AppForeground 'import' | Out-Null
            Start-Sleep -Milliseconds 400
            [System.Windows.Forms.SendKeys]::SendWait("^a")
            Start-Sleep -Milliseconds 150
            [System.Windows.Forms.SendKeys]::SendWait((Escape-SendKeys $csvPath))
            Start-Sleep -Milliseconds 300
            [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
            Push-Evidence "import enter-sent"
            $picked = $true
          } catch { Push-Evidence "import kbd-nav-err" }
        }
        Push-Evidence "import-resolved picked=$picked"
        Assert-AppAlive "import-after-scan"
        if (-not $picked) { throw "import file picker not handled" }
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
      }
      'soft-page' {
        if ($s.page -eq 'noop') {
          # ux-sweep: screenshot-only step (main window current state)
          Start-Sleep -Seconds 1
        } elseif ($s.page -eq 'theme') {
          # 2026-11-22 老板令: 切主题触发全屏重绘, 免费云机虚拟显示扛不住即被回收(#247/#249 三段同点定谳);
          # 摘除切换动作, 仅验主题入口可达+截图, 外观由逐屏对稿线兜底
          $btn = Find-ElWait @{ automationId = 'BtnTheme' } 6 $mainRoot
          if ($null -eq $btn) { throw "theme button not reachable" }
          Start-Sleep -Seconds 1
        } elseif ($s.page -eq 'about') {
          $btn = Find-ElWait @{ automationId = 'BtnAbout' } 6 $mainRoot
          if ($null -eq $btn) { throw "about button not reachable" }
          Invoke-El $btn
          Start-Sleep -Seconds 2
        }
        if ($s.shot) { Save-Shot (Tpl $s.shot) }
        Push-Evidence "$id pre-close"
        Close-ExtraWindows $handle
        Push-Evidence "SP closed"
      }
      'set-text' {
        # 评分补步通用置文：按 find 选择器（automationId/name）定位对话框输入框，SetValue＋回读校验（editor-set 同口径，3 轮重试）
        $target = $null
        foreach ($attempt in 1..3) {
          if ($s.find.automationId) { $target = Find-ElWait @{ automationId = (Tpl $s.find.automationId) } 6 $mainRoot }
          elseif ($s.find.name) { $target = Find-ElWait @{ controlType = 'Edit'; name = (Tpl $s.find.name) } 6 $mainRoot }
          if ($null -ne $target) { break }
          Start-Sleep -Seconds 1
        }
        if ($null -eq $target) { throw "set-text target not found: $($s.find.automationId)$($s.find.name)" }
        $want = Tpl ([string]$s.value)
        $done = $false
        foreach ($attempt in 1..3) {
          if (Set-TextValue $target $want) {
            try {
              $vp = $target.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
              if ($vp.Current.Value -eq $want) { $done = $true; break }
            } catch { }
          }
          Start-Sleep -Milliseconds 500
        }
        if (-not $done) { throw "set-text readback mismatch: $($s.find.automationId)" }
        Push-Evidence "$id set-text ok"
      }
      'editor-set' {
        # 编辑器整段置文＋回读校验——云481修红（run46490010150/46491128504 全量红定谳）：
        # ValuePattern.SetValue 在云机恒抛（聚焦恢复后仍抛，回读恒占位符）——云机 UIA 写通道不可用，
        # 落字只能走键盘级粘贴（run472 叠加签名即粘贴落字实锤）。改双通道：ValuePattern 先行（本地可用），
        # 抛或不中即剪贴板整段粘贴；每轮未中先开新查询页签拿干净编辑器再重试，叠加无从发生；
        # 异常消息落日志可查；读不回交账本裁决
        $want = (Tpl $s.sql)
        $done = $false
        # 云496根修（run46579556999 十段插桩定谳）：^a 全选在云机被吞——S74 四轮回读恒「SE+新句」＝^a 未选中、
        # 粘贴落光标处（SE 为上步补全测试键入残底）；S63e 回读「新句+旧句」同因。重试路径 fresh-tab 又静默失败。
        # 改：置文前编辑器非空先开新查询页签拿干净编辑器（query 动作同口径），粘贴不再依赖 ^a；
        # 重试路径 fresh-tab 失败重试三次并落日志，全败才退回 ^a+DEL 原地清空
        # 云497修红：sameTab 步骤（S63e 横幅收起族）不开新页签——横幅收起按页签实例落账（WorkTab.cs:266），
        # 预开页签把成功执行挪到新页签＝收起永不落账（run46598843630 十一段全红定谳）；
        # 改原地 caret-end＋连发退格清空（不依赖 ^a）。非 sameTab 维持预开干净页签，但改用返回的编辑器
        # （旧码弃返回值后 FindFirst 重找恒落最旧页签＝a 段 S74 变体实锤）
        $sameTab = ($s.sameTab -eq $true)
        $edHeld = $null
        if (-not $sameTab) {
          try {
            $ed0 = Find-EditorActive $mainRoot
            if ($null -ne $ed0) {
              $cur0 = Read-ElTextOwn $ed0
              if (-not (Test-EditorBlank $cur0)) {
                Push-Evidence "$id editor-dirty, fresh tab pre-emptive"
                $edHeld = Open-FreshQueryTab $mainRoot
              }
            }
          } catch { }
        }
        foreach ($attempt in 1..4) {
          if ($null -ne $edHeld) { $ed = $edHeld; $edHeld = $null } else { $ed = Find-EditorActive $mainRoot }
          if ($null -eq $ed) {
            # 云483修红（run46499599756 S74 全族实锤）：S73 收场后查询页签已关、编辑器不在场——
            # 先开新查询页签自愈再置文（S74b 恢复路径同法已证可过），不再直接红
            Push-Evidence "$id editor-missing, fresh tab recover"
            $fresh = Open-FreshQueryTab $mainRoot
            if ($null -ne $fresh) { $ed = $fresh } else { $ed = Find-ElWait @{ automationId = 'work-editor' } 10 $mainRoot }
            if ($null -eq $ed) { throw "work-editor not found" }
          }
          try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }   # 收补全浮层（若开）
          Start-Sleep -Milliseconds 300
          Force-AppForeground "$id editor-set" | Out-Null
          try { $ed.SetFocus() } catch { }
          Start-Sleep -Milliseconds 400
          # 焦点护栏（press-keys 同口径）：焦点不在编辑器时鼠标点入再复核
          try {
            $fe = [System.Windows.Automation.AutomationElement]::FocusedElement
            if ($null -eq $fe -or $fe.AutomationId -ne 'work-editor') {
              try { Click-ElMouse $ed 'left' } catch { try { $ed.SetFocus() } catch { } }
              Start-Sleep -Milliseconds 400
            }
          } catch { }
          try {
            ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue($want)
          } catch { Log "$id editor-set attempt $attempt SetValue threw: $($_.Exception.Message)" }
          Start-Sleep -Milliseconds 800
          $got = Read-ElTextOwn $ed
          if ($null -ne $got -and $got.Trim() -eq $want.Trim()) { $done = $true; break }
          # 通道二：剪贴板整段粘贴（键盘级输入，不受 UIA 写限制；干净编辑器上无叠加源）
          # 云492修红（run46543628598 十段 S63g＋a 段 S74 定谳）：粘贴前不选中，落点=光标处——
          # S63e 实锤插进旧句中间（__no_such_SELECT 1 AS p1ok;table_p1__），重试自愈开新页签后横幅状态随旧页签丢，
          # S63g 收起账十段全空；S74 的 SE 叠在 R 段残留长句上（SESELECT…）。改 ^a 全选后 ^v 整段替换，
          # 同页签即可落准，不再依赖开新页签，横幅/脏标记状态全程同页签
          try {
            Set-Clipboard -Value $want
            # 云494插桩（b74 轮 S74 定谳待深）：真库段粘贴四轮全不落（回读恒默认句），先验剪贴板与焦点两条前件
            try {
              $cbv = Get-Clipboard -Raw
              if ($cbv -ne $want) { Log "$id clipboard verify failed (got-len=$([int]($cbv | Out-String).Length))" }
            } catch { Log "$id clipboard readback threw: $($_.Exception.Message)" }
            try { $ed.SetFocus() } catch { }
            Start-Sleep -Milliseconds 300
            try { $fe2 = [System.Windows.Automation.AutomationElement]::FocusedElement; Log "$id paste focus=$($fe2.AutomationId)" } catch { }
            # 云512修红：清空一律走原地通道（caret-end＋退格连发，不依赖 ^a）——云机 ^a 被吞＋新页签自带
            # 脚手架句，^a 通道粘贴落光标处叠句（a 段 S74「SE+默认句」实锤）；sameTab 与非 sameTab 同口径
            $null = Clear-EditorInPlace $ed $id
            [System.Windows.Forms.SendKeys]::SendWait('^v')
          } catch { Log "$id editor-set paste attempt $attempt threw: $($_.Exception.Message)" }
          Start-Sleep -Milliseconds 800
          $got = Read-ElTextOwn $ed
          if ($null -ne $got -and $got.Trim() -eq $want.Trim()) { $done = $true; break }
          Log "$id editor-set retry $attempt (readback mismatch got=$got)"
          try {
            $al = Get-AppLogTail 120
            if ($al.Count -gt 0) { Push-Evidence ("$id editor-set applog " + (($al | Select-Object -Last 40) -join ' || ')) }
          } catch { }
          if ($sameTab) {
            # 云497修红：sameTab 不开新页签——横幅收起按页签实例落账，原地清空重试
            $null = Clear-EditorInPlace $ed $id
          } else {
            # 未中即开新页签拿干净编辑器，杜绝脏底叠加；云496根修：开不出重试三次（云机静默失败实锤），全败退回原地清空
            $freshOk = $false
            foreach ($fr in 1..3) {
              $fresh = Open-FreshQueryTab $mainRoot
              if ($null -ne $fresh) { $edHeld = $fresh; $freshOk = $true; break }
              Start-Sleep -Seconds 1
            }
            if (-not $freshOk) {
              Log "$id fresh-tab failed x3, fallback in-place clear"
              try { ($ed.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue('') } catch { }
              Start-Sleep -Milliseconds 400
              try {
                $ed.SetFocus() | Out-Null
                Start-Sleep -Milliseconds 300
                [System.Windows.Forms.SendKeys]::SendWait("^a")
                Start-Sleep -Milliseconds 150
                [System.Windows.Forms.SendKeys]::SendWait("{DEL}")
              } catch { }
            }
          }
          Start-Sleep -Seconds 1
        }
        if (-not $done) {
          $ed = Find-EditorActive $mainRoot
          $got = Read-ElTextOwn $ed
          if ($null -eq $got) { $got = Read-EditorTextSafe $ed $mainRoot }
          # 读不回＝脚本不可验证，交账本裁决不硬红；读到错内容才是硬红
          if ($null -ne $got -and $got.Trim() -ne $want.Trim()) { throw "editor set verify failed after retries (readback mismatch got=$got)" }
          if ($null -eq $got) { Log "$id editor-set final unreadable, deferring to ledger check" }
        }
        Start-Sleep -Milliseconds 400
        Push-Evidence "$id editor-set done"
      }
      'press-keys' {
        # 编辑器按键＋焦点护栏（#312：F6 发出后 45s 才执行＝焦点不在编辑器，按键落空）；不在编辑器则真鼠标点入再发
        if ($null -eq (Find-ElWait @{ automationId = 'work-editor' } 8 $mainRoot)) {
          # #321 定谳：查询页签丢失（欢迎页实锤）——先补开新页签恢复，再继续按键
          Log "$id work-editor missing, open fresh query tab to recover"
          Push-Evidence "$id editor-recover-fresh-tab"
          $fresh = Open-FreshQueryTab $mainRoot
          if ($null -eq $fresh) { throw "work-editor not found and fresh tab failed" }
        }
        # 云497修红：按键落活动页签编辑器（FindFirst 恒中最旧页签＝F6 落错页签）
        $el = Find-EditorActive $mainRoot
        if ($null -eq $el) { throw "work-editor not found" }
        # #320 定谳加固：长走查中云机前台漂移，SendKeys 落空（红步屏面正常而 applog 零打点）——发键前强制回前台
        Force-AppForeground $id | Out-Null; Start-Sleep -Milliseconds 250
        try { $el.SetFocus() } catch { }
        Start-Sleep -Milliseconds 300
        $focusedOk = $false
        try { $fe = [System.Windows.Automation.AutomationElement]::FocusedElement; if ($null -ne $fe -and $fe.AutomationId -eq 'work-editor') { $focusedOk = $true } } catch { }
        if (-not $focusedOk) {
          Log "$id keys focus-guard: focus not on editor, mouse-click into editor"
          try { Click-ElMouse $el 'left' } catch { try { $el.SetFocus() } catch { } }
          Start-Sleep -Milliseconds 400
          # #313：点击后复核焦点，仍不在编辑器则 SetFocus 兜底并留证（a 段 S57 护栏点击后 F6 落空无执行账实锤）
          try {
            $fe2 = [System.Windows.Automation.AutomationElement]::FocusedElement
            if ($null -eq $fe2 -or $fe2.AutomationId -ne 'work-editor') {
              $el.SetFocus()
              Push-Evidence "$id focus-guard fallback SetFocus"
            }
          } catch { Push-Evidence "$id focus-guard fallback failed" }
        }
        # 云438修红（主班降级自查）：拆单序列逐发；可选 caretEnd 先发定位键再发主键——
        # S63f 实锤 editor-set 走 ValuePattern 后光标在位 0，F6 走 RunSelectionOrCurrent 光标前无语句不执行
        # （WorkTab.EditorOps.cs:86 l<=0 不落账），caretEnd="^{END}" 先把光标移到文末再 F6
        $sendTokens = @()
        if ($s.caretEnd) { $sendTokens += Split-SendKeysTokens (Tpl ([string]$s.caretEnd)) }
        $sendTokens += Split-SendKeysTokens (Tpl ([string]$s.keys))
        # 云440修红（seg4a S63f 实锤）：到达锚点改计数比对——tail 里残留上一步的同名锚点（S63b 的 run-selection）
        # 会假到达吞掉 fallback；发键前先记锚点基数，轮询只在计数增长时算到达
        $needle = $null
        $needleBase = 0
        if ($s.arrivalLog) {
          $needle = Tpl ([string]$s.arrivalLog)
          $needleBase = ([regex]::Matches(((Get-AppLogTail 400) -join "`n"), [regex]::Escape($needle))).Count
        }
        # 云518修红（mssql-c2b S63f 定谳）：置文/清空触发的补全浮层若仍开着，F6 先被浮层吞掉
        # （run-selection 有账而零执行＝空编辑器跑空）。发键前先 ESC 收浮层，主键直达编辑器
        try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
        Start-Sleep -Milliseconds 250
        foreach ($tk in $sendTokens) { [System.Windows.Forms.SendKeys]::SendWait($tk) }
        Start-Sleep -Seconds 1
        # #320 到达复核：计划声明 arrivalLog 时轮询 applog，未到达则回前台＋回焦点补发一发（只补一次，杜绝静默落空）
        if ($s.arrivalLog) {
          $arrived = $false
          for ($ai = 0; $ai -lt 6; $ai++) {
            if (([regex]::Matches(((Get-AppLogTail 400) -join "`n"), [regex]::Escape($needle))).Count -gt $needleBase) { $arrived = $true; break }
            Start-Sleep -Seconds 1
          }
          if (-not $arrived) {
            Log "$id keys arrival missing, retry once with foreground+focus"
            Push-Evidence "$id keys-arrival-retry"
            Force-AppForeground $id | Out-Null
            Start-Sleep -Milliseconds 300
            try { $el.SetFocus() } catch { }
            Start-Sleep -Milliseconds 300
            foreach ($tk in $sendTokens) { [System.Windows.Forms.SendKeys]::SendWait($tk) }
            Start-Sleep -Seconds 1
          }
          # #321 仍零到达：改走确定性通道——UIA 直点执行按钮（计划声明 fallbackInvokeId），键入降级如实留痕
          if ((-not $arrived) -and $s.fallbackInvokeId) {
            $fb = Find-ElWait @{ automationId = (Tpl ([string]$s.fallbackInvokeId)) } 6 $mainRoot
            if ($null -ne $fb) {
              Log "$id keys still not arrived, fallback invoke $($s.fallbackInvokeId)"
              Push-Evidence "$id keys-fallback-invoke"
              Invoke-El $fb
              Start-Sleep -Seconds 1
            }
          }
        }
        Push-Evidence "$id keys-sent $($s.keys)"
      }
      'set-window-size' {
        # 主窗分辨率三档走查：Win32 MoveWindow 直调（计划内非关键步，失败软 miss）
        $w = [int]$s.width; $h = [int]$s.height
        $hw = [IntPtr]::Zero
        try { $script:proc.Refresh(); $hw = $script:proc.MainWindowHandle } catch { }
        if ($hw -eq [IntPtr]::Zero) { $hw = $handle }
        if ($hw -eq [IntPtr]::Zero) { throw "main window handle not found" }
        if (-not [WinNative]::MoveWindow($hw, 0, 0, $w, $h, $true)) { throw "MoveWindow failed ${w}x$h" }
        Start-Sleep -Seconds 2
        Push-Evidence "$id winsize ${w}x$h"
      }
      'applog-contains' {
        # 通用实效断言：轮询应用日志尾部等锚点行（零 UIA 读结果，与 query 对账制同路数）
        $needles = @($s.value | ForEach-Object { Tpl ([string]$_) })
        $nots = @()
        if ($s.notContains) { $nots = @($s.notContains | ForEach-Object { Tpl ([string]$_) }) }
        $timeoutSec = 15
        if ($s.timeout) { $timeoutSec = [int]$s.timeout }
        $deadline = (Get-Date).AddSeconds($timeoutSec)
        $allFound = $false
        do {
          $tail = (Get-AppLogTail 200) -join "`n"
          $allFound = $true
          foreach ($v in $needles) { if (-not $tail.Contains($v)) { $allFound = $false; break } }
          if ($allFound) {
            foreach ($v in $nots) { if ($tail.Contains($v)) { throw "applog negative anchor hit: $v" } }
            break
          }
          Start-Sleep -Seconds 1
        } while ((Get-Date) -lt $deadline)
        if (-not $allFound) {
          $got = ($tail -replace "\r?\n", ' | ')
          if ($got.Length -gt 300) { $got = $got.Substring($got.Length - 300) }
          throw "applog anchor missing: $(($needles -join ' && ')) got-tail=[$got]"
        }
        Push-Evidence "$id applog-hit $(($needles -join ' && '))"
      }
      'window-contains' {
        # 主窗可见文本断言（弹层标题/步骤条头），支持 notContains 反断言
        # 云465修红（seg4a S66g 定谳）：正锚命中即 break 使负锚零等待——不保存→页签移除是异步收场，
        # 点击后 1–3s 内扫到「● 查询」残留即误红；负锚命中改为继续轮询给足消散窗，超时仍残留才诚实红
        $needle = Tpl $s.value
        $nots = @()
        if ($s.notContains) { $nots = @($s.notContains | ForEach-Object { Tpl ([string]$_) }) }
        $txt = ''
        for ($i = 0; $i -lt 10; $i++) {
          $txt = Get-ScopeText $mainRoot
          if ($txt.Contains($needle)) {
            $negHit = $null
            foreach ($v in $nots) { if ($txt.Contains($v)) { $negHit = $v; break } }
            if ($null -eq $negHit) { break }
          }
          Start-Sleep -Seconds 1
        }
        if (-not $txt.Contains($needle)) {
          $got = ($txt -replace "\s+", ' ')
          if ($got.Length -gt 200) { $got = $got.Substring($got.Length - 200) }
          throw "window text missing: $needle got-tail=[$got]"
        }
        foreach ($v in $nots) { if ($txt.Contains($v)) { throw "window negative anchor hit: $v" } }
        Push-Evidence "$id window-hit $needle"
      }
      'drain-dirty-tabs' {
        # 云467修红（run 6087129 十段定谳）：S66 前置步已留两只脏页签（S12 旧页签＋S63a fresh tab），
        # S66f 不保存只关活动页签，另一只「● 查询」合法残留——负锚「无●查询」永假，红场截图实锤双脏页签，非产品缺陷。
        # 改排空式收场：循环 ^w→等未保存确认框→点「不保存」，直到无脏页签（上限 maxRounds 轮），再断言正锚（如「开始」）。
        $neg = '● 查询'
        if ($s.value) { $neg = Tpl ([string]$s.value) }
        $confirm = '未保存的更改'
        if ($s.confirmDialog) { $confirm = Tpl ([string]$s.confirmDialog) }
        $maxRounds = 10
        if ($s.maxRounds) { $maxRounds = [int]$s.maxRounds }
        $round = 0
        while ($round -lt $maxRounds) {
          $txt = Get-ScopeText $mainRoot
          if (-not $txt.Contains($neg)) { break }
          $round++
          # 云469修红（真库六段排空 6 轮不空实锤）：逐轮留证带页签计数，不再静默跑完；
          # 且每轮 ^w 前先 {ESC} 收补全浮层（浮层吞键会吃掉 ^w，点停族同源病根）
          $dirtyCnt = ([regex]::Matches($txt, [regex]::Escape($neg))).Count
          Push-Evidence "$id drain r=$round dirty=$dirtyCnt"
          Force-AppForeground "$id drain" | Out-Null; Start-Sleep -Milliseconds 250
          try { [System.Windows.Forms.SendKeys]::SendWait('{ESC}') } catch { }
          Start-Sleep -Milliseconds 300
          [System.Windows.Forms.SendKeys]::SendWait('^w')
          $dlg = $false
          $dlDlg = (Get-Date).AddSeconds(10)
          do {
            $t2 = Get-ScopeText $mainRoot
            if ($t2.Contains($confirm)) { $dlg = $true; break }
            Start-Sleep -Milliseconds 500
          } while ((Get-Date) -lt $dlDlg)
          if ($dlg) {
            $btn = Find-ElWait @{ controlType = 'Button'; name = '不保存' } 6 (New-DlgScope)
            if ($null -eq $btn) { Push-Evidence "$id drain r=$round no-discard-btn" } else {
              if (-not (Invoke-El $btn)) { Push-Evidence "$id drain r=$round invoke-fail" }
            }
            # 云469修红：点完校验确认框真消失，没消失补点一次（防 UI 线程忙时 Invoke 静默不落）
            Start-Sleep -Milliseconds 800
            $t3 = Get-ScopeText $mainRoot
            if ($t3.Contains($confirm)) {
              $btn2 = Find-ElWait @{ controlType = 'Button'; name = '不保存' } 4 (New-DlgScope)
              if ($null -ne $btn2) { [void](Invoke-El $btn2); Push-Evidence "$id drain r=$round re-invoke" }
              Start-Sleep -Milliseconds 800
            }
          } else {
            Push-Evidence "$id drain r=$round no-confirm-dialog"
          }
          Start-Sleep -Seconds 2
        }
        $txt = Get-ScopeText $mainRoot
        if ($txt.Contains($neg)) { throw "dirty tabs remain after $maxRounds drain rounds" }
        if ($s.expect) {
          $want = Tpl ([string]$s.expect)
          if (-not $txt.Contains($want)) { throw "drain-clean but expect missing: $want" }
        }
        Push-Evidence "$id drain-clean rounds=$round"
      }
      'menu-item' {
        # 已开弹层中点菜单项（右键菜单/下拉菜单通用），UIA Invoke 可达
        # 修红 2026-12-01（run46634642754 四段定谳）：右键菜单开→项找到→Invoke 空转——S61c 四段红
        # （mysql-c1/mssql-a/mssql-c2a/mssql-c2b），面板未开且空堆栈消息也未现＝处理器根本没跑；
        # 菜单弹出后 UIA 元素可能随弹层收口失效，Invoke 静默空转。补：可选 expectWindow 到达断言
        # （面板标题进主窗 UIA 树才算点到）＋ retries 重试（reopenClick 重点一次重开菜单）
        $maxAttempts = 1
        if ($s.PSObject.Properties['retries']) { $maxAttempts = 1 + [int]$s.retries }
        $expect = $null
        if ($s.PSObject.Properties['expectWindow']) { $expect = Tpl ([string]$s.expectWindow) }
        $done = $false
        for ($att = 1; $att -le $maxAttempts; $att++) {
          if ($att -gt 1 -and $s.PSObject.Properties['reopenClick']) {
            try {
              $tgt = Find-ElWait $s.reopenClick.find 6 $mainRoot
              if ($null -ne $tgt) {
                $rcMode = 'left'
                if ($s.reopenClick.button) { $rcMode = [string]$s.reopenClick.button }
                Click-ElMouse $tgt $rcMode
                Start-Sleep -Milliseconds 1200
                Push-Evidence "$id reopen-menu t=$att"
              }
            } catch { }
          }
          $item = Find-ElWait @{ name = (Tpl $s.itemName) } 6 $mainRoot
          if ($null -eq $item) { $item = Find-ElWait @{ name = (Tpl $s.itemName) } 4 $null }
          if ($null -eq $item) {
            if ($att -ge $maxAttempts) { throw "menu item not found: $($s.itemName)" }
            continue
          }
          # 页签化对账批修红（seg3 S29 实锤）：MenuFlyoutSubItem 只支持 ExpandCollapse 不支持 Invoke，
          # 旧逻辑 Invoke-El 落到 SetFocus 等于没点，子菜单从未展开、子项永远找不到——先展开再点，与 context-tour 同口径
          try {
            $ecItem = $item.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($ecItem.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) { $ecItem.Expand() }
            Start-Sleep -Milliseconds 900
          } catch { }
          # 云523修红（run46713015153 十二段同签名定谳）：单通道押注必翻车——真鼠标主通道下 S56b 首次
          # 菜单交互有效、S58b/S59b 第二次以后三轮重点全静默（applog 止于 S57 执行账）；而 run518 同步骤
          # Invoke 通道 11/12 段全绿（仅堆栈族三段红）。定谳＝两通道各治一段场，谁主谁辅因宿主而异。
          # 改双通道逐发验证：声明 arrivalLog 时奇数轮 Invoke 先行、偶数轮真鼠标先行，发完即查锚账，
          # 未中换另一通道再发再查（首通道命中即收，绝无二连发）；两通道都未中才 ESC 进下一轮重开菜单。
          # 无 arrivalLog 声明的步骤（expectWindow/无断言）只发当轮主通道，断言交下游，杜绝无闸二连发
          $arrNeed = $null
          if ($s.PSObject.Properties['arrivalLog']) { $arrNeed = Tpl ([string]$s.arrivalLog) }
          $tryOrder = @('invoke', 'mouse')
          if (($att % 2) -eq 0) { $tryOrder = @('mouse', 'invoke') }
          $arrOk = $true
          if ($null -ne $arrNeed) { $arrOk = $false }
          foreach ($ch in $tryOrder) {
            if ($ch -eq 'mouse') {
              try {
                $miRect = $item.Current.BoundingRectangle
                if (-not $miRect.IsEmpty -and $miRect.Width -gt 1 -and $miRect.Height -gt 1) {
                  Click-ElMouse $item 'left'
                  Push-Evidence "$id menu-item-mouse-click ch=$ch att=$att"
                } else { Push-Evidence "$id menu-item-mouse-skip-empty-rect att=$att"; continue }
              } catch { Push-Evidence "$id menu-item-mouse-fail att=$att"; continue }
            } else {
              Invoke-El $item
              Push-Evidence "$id menu-item-invoked ch=$ch att=$att"
            }
            Start-Sleep -Seconds 2
            if ($null -eq $arrNeed) { break }   # 无到达断言：单发即收，断言交下游
            for ($wi = 0; $wi -lt 8; $wi++) {
              if (((Get-AppLogTail 200) -join "`n").Contains($arrNeed)) { $arrOk = $true; break }
              Start-Sleep -Seconds 1
            }
            if ($arrOk) { Push-Evidence "$id arrival-log-hit ch=$ch att=$att"; break }
            Push-Evidence "$id arrival-log-miss ch=$ch att=$att"
            if ($ch -eq 'mouse') { continue }   # 鼠标通道后无需收场，直接试 Invoke 通道
          }
          if ($s.shot) { Save-Shot (Tpl $s.shot) }   # ㉗ 菜单项点击留证（与 click 动作同口径）
          if (-not $arrOk) {
            try { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } catch { }
            Start-Sleep -Milliseconds 700
            if ($att -ge $maxAttempts) { throw "menu-item arrivalLog not reached after $maxAttempts attempts: $($s.arrivalLog)" }
            continue
          }
          if ($null -eq $expect) { $done = $true; break }
          $seen = $false
          for ($wi = 0; $wi -lt 8; $wi++) {
            $wtxt = Get-ScopeText $mainRoot
            if ($wtxt.Contains($expect)) { $seen = $true; break }
            Start-Sleep -Seconds 1
          }
          if ($seen) { Push-Evidence "$id expect-window-ok $expect"; $done = $true; break }
          Push-Evidence "$id expect-window-miss att=$att"
          try { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } catch { }
          Start-Sleep -Milliseconds 700
          if ($att -ge $maxAttempts) { throw "menu-item expectWindow not reached after $maxAttempts attempts: $expect" }
        }
        # 修红 2026-12-01（老板令「这种问题你发现不了」）：就地编辑类菜单项加到达断言——
        # 点完必须在结果网格内出现原地编辑框（TextBox），网格里没有编辑框＝打开的是弹窗＝红。
        # 文案与行为对不上从此走查自动抓，不再靠人眼看截图
        if ($s.expectCellEditor) {
          $grid = Find-ElWait @{ automationId = 'work-results' } 4 $mainRoot
          if ($null -eq $grid) { throw "expectCellEditor: work-results not found" }
          $editBox = $null
          for ($ai = 0; $ai -lt 6; $ai++) {
            try {
              $tbAll = $grid.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
              foreach ($e in $tbAll) {
                try { if ($e.Current.ControlType -eq [System.Windows.Automation.ControlType]::Edit) { $editBox = $e; break } } catch { }
              }
            } catch { }
            if ($null -ne $editBox) { break }
            Start-Sleep -Milliseconds 500
          }
          if ($null -eq $editBox) { throw "expectCellEditor: no in-place TextBox in work-results (menu item likely opened a dialog)" }
          Push-Evidence "expectCellEditor-ok"
        }
      }
      'context-tour' {
        # 全页面逐页留证（2026-11-24 老板令）：右键树节点 → 展开二级分组 → 逐项打开弹窗截图 → ESC/关闭按钮收场。
        # 单项失败只记账不中断（红绿全留痕），每项独立 try/catch；截图名 tour-{tourPrefix}-{序号}.png
        $treeItem = $null
        $needleItem = Tpl ([string]$s.prefix)
        $allTree = $mainRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($e in $allTree) {
          try { if ($e.Current.ControlType -eq [System.Windows.Automation.ControlType]::TreeItem -and $e.Current.Name -like "*$needleItem*") { $treeItem = $e; break } } catch { }
        }
        if ($null -eq $treeItem) { throw "tour tree item not found: $needleItem" }
        $group = [string]$s.group
        $idx = 0
        $results = @()
        foreach ($name in @($s.items | ForEach-Object { Tpl ([string]$_) })) {
          $idx++
          $shotName = "{0}-{1:d2}.png" -f $s.tourPrefix, $idx
          try {
            $sub = Open-TreeContextFlyout $treeItem $group "$($s.tourPrefix)-$idx"
            if ($null -ne $sub) {
              $expanded = $false
              try {
                $ec = $sub.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                $ec.Expand(); $expanded = $true
              } catch { }
              if (-not $expanded) { Invoke-El $sub | Out-Null }
              Start-Sleep -Milliseconds 900
            }
            # 分组缺失兜底：菜单项可能平铺在一级（无「库工具」分组），直接找项
            $mi = Find-ElWait @{ name = $name } 6 $mainRoot
            if ($null -eq $mi) { $mi = Find-ElWait @{ name = $name } 4 $null }
            if ($null -eq $mi) { throw "tour item not found: $name (group=$group opened=$($null -ne $sub))" }
            Invoke-El $mi
            Start-Sleep -Seconds 3
            Save-Shot $shotName
            [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
            Start-Sleep -Milliseconds 700
            # ESC 不达兜底：点常见关闭/取消按钮（45 个弹窗无键盘收场口径的现场对策）
            $closeBtn = Find-ElWait @{ controlType = 'Button'; name = '关闭' } 2 $mainRoot
            if ($null -eq $closeBtn) { $closeBtn = Find-ElWait @{ controlType = 'Button'; name = '取消' } 2 $mainRoot }
            if ($null -ne $closeBtn) { try { Invoke-El $closeBtn } catch { } }
            Start-Sleep -Milliseconds 500
            Close-ExtraWindows $handle
            Assert-AppAlive "tour $name"
            $results += "OK $name"
            Push-Evidence "tour-ok $name $shotName"
          } catch {
            # fix 2026-12-03: drop stale shot from previous round (evidence pollution)
            try { Remove-Item (Join-Path $PWD $shotName) -ErrorAction SilentlyContinue } catch { }
            try { Save-Shot ("{0}-{1:d2}-fail.png" -f $s.tourPrefix, $idx) } catch { }
            try { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } catch { }
            Start-Sleep -Milliseconds 500
            Close-ExtraWindows $handle
            $results += "RED $name : $($_.Exception.Message)"
            Push-Evidence "tour-red $name $($_.Exception.Message)"
          }
        }
        Log ("tour done: " + ($results -join ' ;; '))
        Push-Evidence ("tour-summary " + ($results -join ' ;; '))
      }
      'tree-context' {
        # 树节点右键 → 弹出菜单点项（连接右键菜单：任务中心/智能工具/看板管理/部署向导…）
        # 2026-11-24 二轮定谳：首轮 35 个 tree-context 全 miss——二级子菜单项未展开不在 UIA 树；
        # 且 U078 一级项也 miss＝右键弹层本身可能没开。本版补：弹层探测＋选中后重试＋Shift+F10 兜底＋现场窗口取证。
        $ctxFindT = 10
        if ($s.PSObject.Properties['findTimeout']) { $ctxFindT = [int]$s.findTimeout }
        # 修红五轮：可选 connScope——库/表级锚点先定位连接节点，再在其子树内找目标（两连接同名 main 消歧；
        # 连接节点找不到即 fail loud，不回退全局误中第二连接）
        $connScopeEl = $null
        if ($s.PSObject.Properties['connScope'] -and $s.connScope) {
          $connScopeEl = Find-TreeItemBest (Tpl ([string]$s.connScope)) $ctxFindT $mainRoot $null
          if ($null -eq $connScopeEl) { throw "conn scope item not found: $(Tpl $s.connScope)" }
        }
        $item = Find-TreeItemBest (Tpl $s.prefix) $ctxFindT $mainRoot $connScopeEl
        # run 47998267630 定谳（S96u/S96ad/S96ai 三连红）：库节点展开触发表清单装载，UIA 树短时不可读、
        # 节点未实现化（seg1/3/4a/4b tree item not found: main；seg2 节点在而 BoundingRectangle 空）——
        # 可选 ensureExpanded 祖先链自愈：未命中时逐个重展祖先再重找，共两轮；findTimeout 拉长单轮等待窗
        if ($null -eq $item -and $s.PSObject.Properties['ensureExpanded']) {
          $healConnName = ''
          if ($null -ne $connScopeEl) { $healConnName = Tpl ([string]$s.connScope) }
          for ($heal = 1; $heal -le 2 -and $null -eq $item; $heal++) {
            Log ("ctx heal {0}: re-expand ancestors attempt {1}" -f (Tpl $s.prefix), $heal)
            foreach ($px in @($s.ensureExpanded)) {
              try {
                # 修红五轮：祖先链除 connScope 本体外一律限缩连接子树展开（main 不再全树误展 conn2 空库）
                $pxScope = $null
                if ($null -ne $connScopeEl -and (Tpl ([string]$px)) -ne (Tpl ([string]$s.connScope))) { $pxScope = $connScopeEl }
                # 修红六轮：展开前记日志长度，展开后等装载完成信号（Expand-TreeItem 自带展开态核实＋键盘兜底）
                # 修红九轮：heal 重展时节点 info.Loaded 已为 true，产品侧不再落装载完成行，30 秒死等必超时空转——改 8 秒有界等
                $hePreLen = Get-TreeLogLen
                $he = Expand-TreeItem (Tpl ([string]$px)) 15 $pxScope
                Wait-TreeLoaded $he 8 (Tpl ([string]$px)) $healConnName $hePreLen
              } catch { }
            }
            Start-Sleep -Seconds 2
            $item = Find-TreeItemBest (Tpl $s.prefix) $ctxFindT $mainRoot $connScopeEl
          }
        }
        if ($null -eq $item) { throw "tree item not found: $(Tpl $s.prefix)" }
        $needle = Tpl ([string]$s.itemName)
        # 复拍轮3 修红（run 46019515974 定谳）：二级分组项（库工具/工具与向导 SubItem）不展开不在 UIA 树，
        # tree-context 直找 needle 全 miss（U079a/U088a/e/k 假阳性留证的根因）。补：可选 group 字段，
        # 先展开分组再找项；分组路径失败再退回原直找路径。
        $mi = $null
        if ($s.PSObject.Properties['group'] -and [string]$s.group) {
          $grp = Open-TreeContextFlyout $item (Tpl ([string]$s.group)) "$($s.prefix)-group"
          if ($null -ne $grp) {
            $expanded = $false
            try {
              $ec = $grp.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
              $ec.Expand(); $expanded = $true
            } catch { }
            if (-not $expanded) { Invoke-El $grp | Out-Null }
            Start-Sleep -Milliseconds 900
            $mi = Find-ElWait @{ name = $needle } 6 $mainRoot
            if ($null -eq $mi) { $mi = Find-ElWait @{ name = $needle } 4 $null }
          }
        }
        if ($null -eq $mi) { $mi = Open-TreeContextFlyout $item $needle $s.prefix }
        if ($null -eq $mi) { throw "context item not found: $($s.itemName)" }
        Invoke-El $mi
        Start-Sleep -Seconds 3
        # 修红 2026-12-01（run46634642754 mssql-a S69 定谳）：设计器页签偶发未开（右键菜单 Invoke 空转同源）——
        # 可选 expectWindow 到达断言＋retries 重试（整段重开右键菜单再点，与 menu-item 同口径）
        if ($s.PSObject.Properties['expectWindow']) {
          $expectT = Tpl ([string]$s.expectWindow)
          $tMax = 1
          if ($s.PSObject.Properties['retries']) { $tMax = 1 + [int]$s.retries }
          $tSeen = $false
          for ($t = 1; $t -le $tMax; $t++) {
            for ($wi = 0; $wi -lt 8; $wi++) {
              $wtxt = Get-ScopeText $mainRoot
              if ($wtxt.Contains($expectT)) { $tSeen = $true; break }
              Start-Sleep -Seconds 1
            }
            if ($tSeen) { break }
            if ($t -ge $tMax) { break }
            Push-Evidence "$id tree-context retry t=$t"
            try { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } catch { }
            Start-Sleep -Milliseconds 700
            $mi2 = $null
            if ($s.PSObject.Properties['group'] -and [string]$s.group) {
              $grp2 = Open-TreeContextFlyout $item (Tpl ([string]$s.group)) "$($s.prefix)-group"
              if ($null -ne $grp2) {
                try {
                  $ec2 = $grp2.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
                  if ($ec2.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed) { $ec2.Expand() }
                } catch { }
                Start-Sleep -Milliseconds 900
                $mi2 = Find-ElWait @{ name = $needle } 6 $mainRoot
                if ($null -eq $mi2) { $mi2 = Find-ElWait @{ name = $needle } 4 $null }
              }
            }
            if ($null -eq $mi2) { $mi2 = Open-TreeContextFlyout $item $needle $s.prefix }
            if ($null -eq $mi2) { continue }
            Invoke-El $mi2
            Start-Sleep -Seconds 3
          }
          if (-not $tSeen) { throw "tree-context expectWindow not reached: $expectT" }
          Push-Evidence "$id expect-window-ok $expectT"
        }
      }
      'press-esc' {
        # 弹层收场：ESC 关 ContentDialog/MenuFlyout，恢复主窗可操作
        # 云444修红（seg4a S66b/c/f/g 定谳）：另存框全程开着而 Win32/UIA 扫描三轮全盲——expectDialog
        # 弹层等待改 applog 地面真值（expectOpenLog/expectCloseLog，见下方实现）；未声明账时退回标题等待
        $appPid = $script:proc.Id
        $dlgTitle = $null
        if ($s.PSObject.Properties['expectDialog'] -and $s.expectDialog) {
          $ev = [string]$s.expectDialog
          if ($ev -ne 'True' -and $ev -ne 'true') { $dlgTitle = (Tpl $ev) }
          # 云444修红（seg4a S66b/c/f/g 定谳）：另存框全程开着（S66b/S66g 红场截图实锤），而 Win32 类名+pid
          # 与 UIA 窗名双通道 90s 全盲（437/441/444 三轮同签名）——视觉扫描通道对该框不可靠，弃。
          # 改 applog 地面真值：计划声明 expectOpenLog/expectCloseLog 时，先等打开账（60s），见账发 ESC，
          # 再等关闭账（240s 内每 5s 补发 ESC）；打开账超时＝诚实红（另存框没开，上游 ^s 落空）；
          # 关闭账超时＝诚实红（ESC 关不掉），不再 sweep-anyway 毒化下游确认链。
          $openLog = $null; $closeLog = $null
          if ($s.PSObject.Properties['expectOpenLog']) { $openLog = (Tpl ([string]$s.expectOpenLog)) }
          if ($s.PSObject.Properties['expectCloseLog']) { $closeLog = (Tpl ([string]$s.expectCloseLog)) }
          if ($openLog) {
            $dlOpen = (Get-Date).AddSeconds(60); $opened = $false
            while ((Get-Date) -lt $dlOpen) {
              if (((Get-AppLogTail 200) -join "`n").Contains($openLog)) { $opened = $true; break }
              Start-Sleep -Milliseconds 800
            }
            if (-not $opened) { Push-Evidence "$id expect-open-timeout"; throw "expectDialog: open log not seen: $openLog" }
            Push-Evidence "$id expect-open-seen"
          }
          if ($closeLog) {
            $dlClose = (Get-Date).AddSeconds(240); $closedDlg = $false; $escN = 0; $dlgLogged = $false; $cancelLogged = $false
            while ((Get-Date) -lt $dlClose) {
              if (((Get-AppLogTail 200) -join "`n").Contains($closeLog)) { $closedDlg = $true; break }
              $escN++
              # 云463修红（run463 mysql-c1/mssql-a 定谳）：记账生效且无异常账——打开账落、关闭账 240s 才落
              # （result=取消），中途 48×ESC＋WM_CLOSE 双通道全落空；walklog 零 dlg-found＝app-pid 过滤枚举
              # 全盲（对 out-of-proc 文件对话框零命中），而红场截图实锤框前台可见（标题「另存 SQL」）。
              # 修法：去 pid 过滤全量枚举可见顶层窗（跳过主窗与 walk 自身进程），命中 #32770/Picker 类名或
              # 标题含 另存/保存/Save 落证据；关闭三通道零键盘焦点依赖：①GetDlgItem IDCANCEL(2)+BM_CLICK
              # 直点取消 ②WM_CLOSE（SaveFileDialog 视同取消，ShowDialog 返回即落关闭账）③夺前台+ESC 兜底。
              try {
                $hDlg = [IntPtr]::Zero
                do {
                  $hDlg = [WinNative]::FindWindowExW([IntPtr]::Zero, $hDlg, $null, $null)
                  if ($hDlg -ne [IntPtr]::Zero -and $hDlg -ne $handle -and [WinNative]::IsWindowVisible($hDlg)) {
                    $wpidD = [uint32]0
                    [void][WinNative]::GetWindowThreadProcessId($hDlg, [ref]$wpidD)
                    if ($wpidD -eq $PID) { continue }   # walk 自身窗（宿主控制台等）不碰
                    $clsD = New-Object System.Text.StringBuilder 256
                    [void][WinNative]::GetClassNameW($hDlg, $clsD, 256)
                    $clsDs = $clsD.ToString()
                    $txtD = New-Object System.Text.StringBuilder 256
                    [void][WinNative]::GetWindowTextW($hDlg, $txtD, 256)
                    $txtDs = $txtD.ToString()
                    $isDlgCls = ($clsDs -eq '#32770' -or $clsDs -match 'Picker')
                    $isDlgTitle = ($txtDs -match '另存|保存|Save')
                    if (-not $isDlgCls -and -not $isDlgTitle) { continue }
                    if (-not $dlgLogged) {
                      Push-Evidence "$id dlg-found cls=$clsDs title=$txtDs"
                      $dlgLogged = $true
                    }
                    $hCancel = [WinNative]::GetDlgItem($hDlg, 2)
                    if ($hCancel -ne [IntPtr]::Zero) {
                      [void][WinNative]::SendMessageW($hCancel, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
                      if (-not $cancelLogged) { Push-Evidence "$id dlg-cancel-clicked"; $cancelLogged = $true }
                    }
                    $resD = [IntPtr]::Zero
                    [void][WinNative]::SendMessageTimeoutW($hDlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero, 0x0002, 1000, [ref]$resD)
                    [void][WinNative]::SetForegroundWindow($hDlg)
                  }
                } while ($hDlg -ne [IntPtr]::Zero)
              } catch { }
              [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
              Start-Sleep -Seconds 5
            }
            if (-not $closedDlg) { Push-Evidence "$id expect-close-timeout esc=$escN"; throw "expectDialog: close log not seen after ESC retries: $closeLog" }
            Push-Evidence "$id expect-close-seen esc=$escN"
          }
          if (-not $openLog -and -not $closeLog) {
            # 无 applog 账声明时退回标题等待（保留旧通道兜底，等待窗 90s）
            $waitDeadline = (Get-Date).AddSeconds(90)
            $seenDlg = $false
            while ((Get-Date) -lt $waitDeadline) {
              if (-not $seenDlg) {
                $hWait = [IntPtr]::Zero
                try {
                  do {
                    $hWait = [WinNative]::FindWindowExW([IntPtr]::Zero, $hWait, $null, $null)
                    if ($hWait -ne [IntPtr]::Zero -and [WinNative]::IsWindowVisible($hWait)) {
                      $clsW = New-Object System.Text.StringBuilder 256
                      [void][WinNative]::GetClassNameW($hWait, $clsW, 256)
                      $wpidW = [uint32]0
                      [void][WinNative]::GetWindowThreadProcessId($hWait, [ref]$wpidW)
                      $clsWs = $clsW.ToString()
                      if (($clsWs -eq '#32770' -or $clsWs -match 'Picker') -and $wpidW -eq $appPid) { $seenDlg = $true; break }
                    }
                  } while ($hWait -ne [IntPtr]::Zero)
                } catch { }
              }
              if (-not $seenDlg -and $dlgTitle) {
                try {
                  $deskW = [System.Windows.Automation.AutomationElement]::RootElement
                  $winsW = $deskW.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
                  foreach ($wW in $winsW) {
                    try {
                      if ($wW.Current.Name -like "*$dlgTitle*") { $seenDlg = $true; break }
                    } catch { }
                  }
                } catch { }
              }
              if ($seenDlg) { break }
              Start-Sleep -Milliseconds 800
            }
            if ($seenDlg) { Log "$id press-esc: expectDialog seen, proceed to sweep"; Push-Evidence "$id esc-expect-dialog-seen" }
            else { Log "$id press-esc: expectDialog timeout 90s, sweep anyway"; Push-Evidence "$id esc-expect-dialog-timeout" }
          }
        }
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
        Start-Sleep -Seconds 1
        Close-ExtraWindows $handle
        # 云345 追修（mysql c2b 实锤：另存 SQL 文件对话框 Esc 后仍开着，模态挡住后续确认框）——
        # 扫应用进程的 Win32 对话框窗（#32770/Picker），见即 WM_CLOSE
        # 云346 追修（346 十段同因，红场截图实锤另存框仍开）：另存对话框冷机首启慢，固定 3 轮扫完即退＝
        # 对话框还没出现就收工，弹出后无人再关。改为持续清扫窗：15 秒内每 0.8 秒扫一次，
        # 见框即关；连续 5 扫无框且已关过至少一个才收工，超时仍开则留红账注记
        $scanDeadline = (Get-Date).AddSeconds(20)   # 云437 修红（测试岗）：冷机首启慢，15s→20s 扫满窗
        $closedCount = 0
        $quietScans = 0
        while ((Get-Date) -lt $scanDeadline) {
          $dlgHwnd = [IntPtr]::Zero
          try {
            $hScan = [IntPtr]::Zero
            do {
              $hScan = [WinNative]::FindWindowExW([IntPtr]::Zero, $hScan, $null, $null)
              if ($hScan -ne [IntPtr]::Zero -and $hScan -ne $handle -and [WinNative]::IsWindowVisible($hScan)) {
                $cls2 = New-Object System.Text.StringBuilder 256
                [void][WinNative]::GetClassNameW($hScan, $cls2, 256)
                $wpid2 = [uint32]0
                [void][WinNative]::GetWindowThreadProcessId($hScan, [ref]$wpid2)
                $cls2s = $cls2.ToString()
                # 云463修红：同 S65d 关闭循环去 pid 过滤（out-of-proc 文件对话框 app-pid 枚举全盲），只跳 walk 自身进程
                if (($cls2s -eq '#32770' -or $cls2s -match 'Picker') -and $wpid2 -ne $PID) { $dlgHwnd = $hScan; break }
              }
            } while ($hScan -ne [IntPtr]::Zero)
          } catch { }
          # 云441修红：类名扫不中时按标题补扫（expectDialog 声明的框标题），见框取句柄走同一 WM_CLOSE 通道
          if ($dlgHwnd -eq [IntPtr]::Zero -and $dlgTitle) {
            try {
              $deskT = [System.Windows.Automation.AutomationElement]::RootElement
              $winsT = $deskT.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
              foreach ($wT in $winsT) {
                try {
                  if ($wT.Current.Name -notlike "*$dlgTitle*") { continue }
                  $hT = [IntPtr]$wT.Current.NativeWindowHandle
                  if ($hT -eq [IntPtr]::Zero) { continue }
                  $wpidT = [uint32]0
                  [void][WinNative]::GetWindowThreadProcessId($hT, [ref]$wpidT)
                  if ($wpidT -ne $appPid) { continue }
                  $dlgHwnd = $hT
                  break
                } catch { }
              }
            } catch { }
          }
          if ($dlgHwnd -eq [IntPtr]::Zero) {
            $quietScans++
            if ($closedCount -gt 0 -and $quietScans -ge 8) { break }
            # 云437 修红（测试岗，seg4a S65d/S66 实锤）：另存对话框冷机首启慢——原逻辑无框 8 扫（约 6.4s）即收工，
            # 对话框后到无人关，模态挡住 S66 确认框链路（红场截图实锤另存框开着）。未关过任何框时不提前收工，扫满 deadline
            Start-Sleep -Milliseconds 800
            continue
          }
          $closedCount++
          $quietScans = 0
          Log "$id press-esc: app dialog still open (close $closedCount), send WM_CLOSE"
          Push-Evidence "$id esc-dialog-still-open"
          try { $res2 = [IntPtr]::Zero; [void][WinNative]::SendMessageTimeoutW($dlgHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero, 0x0002, 1000, [ref]$res2) } catch { }
          Start-Sleep -Milliseconds 900
        }
        # 云346 追修②：Win32 类名扫不中时的 UIA 兜底——桌面根找应用进程对话框窗，点其 Cancel/取消（真实用户动作）
        try {
          $desk = [System.Windows.Automation.AutomationElement]::RootElement
          $wins3 = $desk.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition)
          foreach ($w3 in $wins3) {
            try {
              $h3 = [IntPtr]$w3.Current.NativeWindowHandle
              if ($h3 -eq [IntPtr]::Zero) { continue }
              $wpid3 = [uint32]0
              [void][WinNative]::GetWindowThreadProcessId($h3, [ref]$wpid3)
              # 云463修红：同 S65d 去 app-pid 过滤（out-of-proc 对话框枚举全盲），只跳 walk 自身进程
              if ($wpid3 -eq $PID) { continue }
              $cls3 = New-Object System.Text.StringBuilder 256
              [void][WinNative]::GetClassNameW($h3, $cls3, 256)
              # 云441修红：类名不匹配时按标题放行（expectDialog 声明的框标题），兜底点取消覆盖标题通道
              $cls3ok = $cls3.ToString() -match '32770|Picker'
              if (-not $cls3ok -and $dlgTitle) { $cls3ok = $w3.Current.Name -like "*$dlgTitle*" }
              if (-not $cls3ok) { continue }
              $cancel3 = $null
              foreach ($nm in @('Cancel','取消')) {
                $cancel3 = $w3.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $nm)))
                if ($null -ne $cancel3) { break }
              }
              if ($null -ne $cancel3) {
                ($cancel3.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
                $closedCount++
                Log "$id press-esc: UIA fallback clicked Cancel on app dialog"
                Push-Evidence "$id esc-dialog-uia-cancel"
                Start-Sleep -Milliseconds 900
              }
            } catch { }
          }
        } catch { }
        if ($closedCount -gt 0) { Log "$id press-esc: closed $closedCount app dialog(s) in persistence window" }
      }
      default { throw "unknown action: $action" }
    }
    if ($ShotAll) { Start-Sleep -Seconds 1; Save-Shot "sweep-$id.png" }
  } catch {
    $outcome = 'fail'
    if ($allowMiss) { $outcome = 'miss' }
    Log "step $id $feature => $outcome : $($_.Exception.Message)"
    if ($outcome -eq 'miss') { try { Remove-Item (Join-Path $PWD "sweep-$id.png") -ErrorAction SilentlyContinue } catch { } }   # fix 2026-12-03: stale sweep shot out on miss
    if ($outcome -eq 'fail' -and $critical) {
      $hardFail = $true
      Write-Host "::error::step $id $feature failed: $($_.Exception.Message)"
      # 修红十一轮·纯诊断升格（12-13 定，十轮治根代码零改动）：S96 族七轮未收，十轮 virt=off 是否生效
      # 注解不可见（作业日志接口 403 需登录态）。树相关步骤红场当场把连接树 UIA 全量实况＋virt= 状态
      # 落进注解可见日志（只读不干预，行数长度有界，注解预算内）；排 Get-WalkDiagnostics 之前保预算
      if ($_.Exception.Message -match 'tree item not found|tree text missing|tree load failed|conn scope item not found') {
        foreach ($l in (Get-TreeUiaDump)) { Log ("TREEUIA " + $l); Write-Host ("::error::" + $l) }
        Push-Evidence "treeuia $id"
      }
      # 红场当场取证为注解：登录侧与 runner 回收都动不了它（#77 教训）
      foreach ($d in (Get-WalkDiagnostics)) { Write-Host ("::error::" + $d) }
    }
    Close-ExtraWindows $handle
    # 红账当场落证据分支：不等下一步 step-start 捎带（机器死在步间会丢红）
    if ($outcome -eq 'fail') {
      # 失败屏面截图随红账上分支：对照屏面与 UIA 读账，定谳"应用没显示"还是"显示没读到"
      try { Save-Shot "ev-shot-fail-$id.png" } catch { }
      Push-Evidence "red $id"
    }
  }
  Cov $id $feature $outcome
  $proc.Refresh()
  if ($proc.HasExited) {
    Write-Host "::error::app exited during walk at step $id exitcode=$($proc.ExitCode)"
    Log "APP EXITED at step $id exitcode=$($proc.ExitCode)"
    Save-Shot "shot-99-death-$id.png"
    try {
      $evts = Get-WinEvent -LogName Application -MaxEvents 80 -ErrorAction Stop | Where-Object {
        $_.ProviderName -in @('.NET Runtime','Application Error','Windows Error Reporting') -or $_.Message -match 'TaoDBM'
      } | Select-Object -First 8
      foreach ($e in $evts) {
        $m = $e.Message
        if ($m.Length -gt 2500) { $m = $m.Substring(0, 2500) }
        Log "EVT $($e.TimeCreated) [$($e.ProviderName)] $($m -replace "\r?\n", ' | ')"
      }
    } catch { Log "eventlog read failed: $($_.Exception.Message)" }
    # 应用崩溃日志（crash.log 双根兜底）：未处理异常文本直接取证
    foreach ($clog in @('D:\TaoDBMData\TaoDBM\crash.log', (Join-Path $env:LOCALAPPDATA 'TaoDBM\crash.log'))) {
      try {
        if (Test-Path $clog) {
          Log "crashlog $clog (tail 40):"
          Get-Content $clog -Tail 40 | ForEach-Object { Log "CRASHLOG $_" }
        }
      } catch { Log "crashlog read failed: $($_.Exception.Message)" }
    }
    # 死亡现场落公开分支：crash.log/事件日志已入 walklog，随最后一次推送固化（否则登录侧与 redaction 后什么都拿不到）
    Push-Evidence "app-exited $id"
    $hardFail = $true; break
  }
}

# ---------- 6. 收档 ----------
"feature-level coverage account:" | Add-Content ui-coverage.txt -Encoding utf8
$funcCov | Add-Content ui-coverage.txt -Encoding utf8
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
$walkLog | Set-Content ui-walk-log.txt -Encoding utf8
$summary = "walk finished; shots=" + ($shots -join ',') + "; hardFail=$hardFail; coverage: " + ($funcCov -join ' ;; ')
$summary | Set-Content ui-walk-report.txt -Encoding utf8
Get-Content ui-walk-report.txt | ForEach-Object { Write-Host "[REPORT] $_" }
if ($env:GITHUB_STEP_SUMMARY) {
  try {
    "## ui-walk walk log (public evidence)" | Add-Content $env:GITHUB_STEP_SUMMARY
    '```' | Add-Content $env:GITHUB_STEP_SUMMARY
    $walkLog | ForEach-Object { $_ -replace '<', '&lt;' | Add-Content $env:GITHUB_STEP_SUMMARY }
    '```' | Add-Content $env:GITHUB_STEP_SUMMARY
    "## ui-walk feature coverage" | Add-Content $env:GITHUB_STEP_SUMMARY
    '```' | Add-Content $env:GITHUB_STEP_SUMMARY
    $funcCov | ForEach-Object { $_ -replace '<', '&lt;' | Add-Content $env:GITHUB_STEP_SUMMARY }
    '```' | Add-Content $env:GITHUB_STEP_SUMMARY
  } catch { }
}
if ($hardFail) { exit 1 }
exit 0

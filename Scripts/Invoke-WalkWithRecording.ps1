# Invoke-WalkWithRecording.ps1 — 走查全程录屏包装（老板令 2026-12-02：完整测试过程录屏随包交付）
# 用法：pwsh -NoProfile -File Scripts/Invoke-WalkWithRecording.ps1 -ExePath <exe> ...（参数原样透传 ui-walk.ps1）
# 行为：走查前起 ffmpeg gdigrab 全屏录制（2fps、分片 mp4——进程被杀也能播），走查结束（含失败）停录，
#       产物 walk-recording.mp4 落工作目录，随 Upload UI smoke files 一起上传归档。
# 红段重跑协议（12-02 定谳：逐轮漂移的环境红与真红混账，打地鼠式修红不可持续）：
#   首跑失败 → 留证（首跑录屏改名 walk-recording-first.mp4 + first-run-red.txt 落账）→ 自动重跑一次；
#   重跑绿 ＝ 环境波动（云机/回收窗类），账目按「首跑红·重跑绿（环境波动）」如实双录，不算产品红；
#   重跑仍红 ＝ 真红，退出码非零，必须修。首跑证据随产物归档，透明不打折。
$ErrorActionPreference = 'Continue'

function Start-Rec {
  $ff = Get-Command ffmpeg -ErrorAction SilentlyContinue
  if (-not $ff) { Write-Host "[REC] ffmpeg not found on runner, recording skipped"; return $null }
  # 分片 mp4：empty_moov+frag_keyframe 让强杀后文件头完整可播；2fps 静态桌面体积小
  $ffArgs = @('-y','-f','gdigrab','-framerate','2','-i','desktop','-c:v','libx264','-preset','ultrafast','-pix_fmt','yuv420p','-movflags','empty_moov+frag_keyframe','walk-recording.mp4')
  try {
    $p = Start-Process -FilePath $ff.Source -ArgumentList $ffArgs -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    if ($p.HasExited) { Write-Host "[REC] ffmpeg exited immediately code=$($p.ExitCode), recording skipped"; return $null }
    Write-Host "[REC] recording started pid=$($p.Id)"
    return $p
  } catch { Write-Host "[REC] start failed: $($_.Exception.Message)"; return $null }
}

function Stop-Rec($rec) {
  if ($rec -and -not $rec.HasExited) {
    try { Stop-Process -Id $rec.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1 } catch { }
  }
  if (Test-Path walk-recording.mp4) {
    $sz = [int]((Get-Item walk-recording.mp4).Length / 1MB)
    Write-Host "[REC] saved walk-recording.mp4 ($sz MB)"
  } else { Write-Host "[REC] no recording file produced" }
}

$code = 1
# 修红十四轮（二十轮 run 49300135587 终账定谳）：红段重跑协议补库还原——批量清理（S96u）等步骤
# 真实改库（seg2 实账 [清理] 批=1/5 rows=1000），首跑红后重跑落在被改动库上，S12/S13/S16 级联红
# （实测 4000 vs 期望 5000）被误记产品红，「重跑绿=环境波动」分账口径失效。首跑前备份 -DbFile 库文件，
# 重跑前还原（含 wal/shm 侧车清理）；无 DbFile 的真库段（mysql/mssql 走服务器库）自然跳过。
$rerunDbFile = $null
for ($i = 0; $i -lt $args.Count; $i++) {
  if ($args[$i] -match '^(?:-|—)?DbFile$' -and $i + 1 -lt $args.Count) { $rerunDbFile = $args[$i + 1]; break }
}
if ($rerunDbFile -and (Test-Path $rerunDbFile)) {
  $rerunBak = "$rerunDbFile.first-run.bak"
  try {
    Copy-Item $rerunDbFile $rerunBak -Force
    Write-Host "[RERUN-GUARD] db backup saved: $rerunBak"
  } catch { Write-Host "[RERUN-GUARD] db backup failed: $($_.Exception.Message) (rerun will run on mutated db)" }
} else {
  $rerunBak = $null
  Write-Host "[RERUN-GUARD] no -DbFile file to back up (server-db walk), restore skipped"
}
try {
  $rec = Start-Rec
  try {
    & pwsh -NoProfile -File Scripts/ui-walk.ps1 @args
    $code = $LASTEXITCODE
  } finally { Stop-Rec $rec }
} catch { $code = 1 }

if ($code -ne 0) {
  # ── 首跑红：留证后重跑一次，环境波动与真红分账 ──
  Write-Host "[RERUN] first run exited $code, keeping evidence and rerunning once"
  if ($rerunBak -and (Test-Path $rerunBak)) {
    try {
      Copy-Item $rerunBak $rerunDbFile -Force
      if ((Test-Path "$rerunDbFile-wal")) { Remove-Item "$rerunDbFile-wal" -Force }
      if ((Test-Path "$rerunDbFile-shm")) { Remove-Item "$rerunDbFile-shm" -Force }
      Write-Host "[RERUN-GUARD] db restored from backup before rerun"
    } catch { Write-Host "[RERUN-GUARD] db restore failed: $($_.Exception.Message)" }
  }
  if (Test-Path walk-recording.mp4) { Move-Item walk-recording.mp4 walk-recording-first.mp4 -Force }
  "first-run time=$(Get-Date -Format o) exit=$code (rerun follows; rerun-green=environment flake, rerun-red=real product red)" |
    Set-Content first-run-red.txt -Encoding utf8
  try {
    $rec2 = Start-Rec
    try {
      & pwsh -NoProfile -File Scripts/ui-walk.ps1 @args
      $code = $LASTEXITCODE
    } finally { Stop-Rec $rec2 }
  } catch { $code = 1 }
  if ($code -eq 0) {
    Add-Content first-run-red.txt "rerun time=$(Get-Date -Format o) exit=0 => environment flake (first-run red cleared by rerun)" -Encoding utf8
    Write-Host "[RERUN] rerun GREEN => environment flake, accounted as first-run-red/rerun-green"
  } else {
    Add-Content first-run-red.txt "rerun time=$(Get-Date -Format o) exit=$code => real product red, must fix" -Encoding utf8
    Write-Host "[RERUN] rerun RED => real product red"
  }
}
exit $code

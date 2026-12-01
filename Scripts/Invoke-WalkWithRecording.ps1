# Invoke-WalkWithRecording.ps1 — 走查全程录屏包装（老板令 2026-12-02：完整测试过程录屏随包交付）
# 用法：pwsh -NoProfile -File Scripts/Invoke-WalkWithRecording.ps1 -ExePath <exe> ...（参数原样透传 ui-walk.ps1）
# 行为：走查前起 ffmpeg gdigrab 全屏录制（2fps、分片 mp4——进程被杀也能播），走查结束（含失败）停录，
#       产物 walk-recording.mp4 落工作目录，随 Upload UI smoke files 一起上传归档。
$ErrorActionPreference = 'Continue'
$rec = $null
$ff = Get-Command ffmpeg -ErrorAction SilentlyContinue
if ($ff) {
  # 分片 mp4：empty_moov+frag_keyframe 让强杀后文件头完整可播；2fps 静态桌面体积小
  $ffArgs = @('-y','-f','gdigrab','-framerate','2','-i','desktop','-c:v','libx264','-preset','ultrafast','-pix_fmt','yuv420p','-movflags','empty_moov+frag_keyframe','walk-recording.mp4')
  try {
    $rec = Start-Process -FilePath $ff.Source -ArgumentList $ffArgs -PassThru -WindowStyle Hidden
    Start-Sleep -Seconds 2
    if ($rec.HasExited) { Write-Host "[REC] ffmpeg exited immediately code=$($rec.ExitCode), recording skipped"; $rec = $null }
    else { Write-Host "[REC] recording started pid=$($rec.Id)" }
  } catch { Write-Host "[REC] start failed: $($_.Exception.Message)"; $rec = $null }
} else { Write-Host "[REC] ffmpeg not found on runner, recording skipped" }
$code = 1
try {
  & pwsh -NoProfile -File Scripts/ui-walk.ps1 @args
  $code = $LASTEXITCODE
} finally {
  if ($rec -and -not $rec.HasExited) {
    try { Stop-Process -Id $rec.Id -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1 } catch { }
  }
  if (Test-Path walk-recording.mp4) {
    $sz = [int]((Get-Item walk-recording.mp4).Length / 1MB)
    Write-Host "[REC] saved walk-recording.mp4 ($sz MB)"
  } else { Write-Host "[REC] no recording file produced" }
}
exit $code

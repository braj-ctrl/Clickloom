# Installs Clickloom silently, checks what the installer did, starts the app and tries the packed search. Then uninstalls.
$ErrorActionPreference = "Stop"
$dir = "$env:LOCALAPPDATA\Programs\Clickloom"
function Check($what, $ok) { if ($ok) { "ok   $what" } else { "FAIL $what"; $script:failed = $true } }

Start-Process out\Clickloom-Setup.exe /S -Wait
foreach ($b in @(@("Google\Chrome", "chrome"), @("Mozilla", "firefox"))) {
  $manifest = (Get-ItemProperty "HKCU:\Software\$($b[0])\NativeMessagingHosts\org.clickloom.bridge" -ErrorAction SilentlyContinue).'(default)'
  Check "$($b[1]) can find the bridge" ($manifest -and (Test-Path $manifest) -and (Test-Path (Join-Path (Split-Path $manifest) (Get-Content $manifest | ConvertFrom-Json).path)))
}
$check = Start-Process "$dir\Clickloom.exe" "--check-windows `"$PWD\out`"" -PassThru -Wait
Check "every window of the app opens" ($check.ExitCode -eq 0)
"     exit code $($check.ExitCode), pictures: $((Get-ChildItem out\window-*.png).Name -join ', ')"
Get-WinEvent -FilterHashtable @{ LogName = "Application"; ProviderName = ".NET Runtime" } -MaxEvents 2 -ErrorAction SilentlyContinue | ForEach-Object { $_.Message }
if (Test-Path out\window-error.txt) { Get-Content out\window-error.txt }
$app = Start-Process "$dir\Clickloom.exe" -PassThru
Start-Sleep 15
$app.Refresh()
Check "the app starts and shows its window (title: $($app.MainWindowTitle))" (-not $app.HasExited -and $app.MainWindowTitle -eq "Clickloom")
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
$typed = ""
try {
  $id = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty), "Input"
  $box = [System.Windows.Automation.AutomationElement]::FromHandle($app.MainWindowHandle).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $id)
  $box.SetFocus()
  Start-Sleep 1
  [System.Windows.Forms.SendKeys]::SendWait("find a lamp")
  Start-Sleep 1
  $typed = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
} catch { "     $_" }
Check "a person can type in the chat box (typed: $typed)" ($typed -eq "find a lamp")
$area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$image = New-Object System.Drawing.Bitmap $area.Width, $area.Height
[System.Drawing.Graphics]::FromImage($image).CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
$image.Save("$PWD\out\screen.png")
if (-not $app.HasExited) { Stop-Process $app }

$out = "$PWD\out\serve.txt"
$cli = Start-Process dotnet "src\Clickloom.Cli\bin\Debug\net10.0\clickloom-cli.dll --serve --searx `"$dir\search`"" -PassThru -NoNewWindow -RedirectStandardOutput $out -RedirectStandardError "$PWD\out\serve-errors.txt"
for ($i = 0; $i -lt 70 -and -not $cli.HasExited -and -not (Select-String READY $out -Quiet); $i++) { Start-Sleep 1 }
$url = (Select-String "SEARCH (.*)" $out).Matches.Groups[1].Value
Check "the packed search starts" ([bool]$url)
if ($url) {
  $words = "weather lisbon", "python tutorial", "history of tea", "open source licence", "chrome extension", "capital of peru", "firefox download", "best hiking boots", "train timetable berlin", "how tall is everest"
  $good = 0
  foreach ($w in $words) {
    try { $n = (Invoke-RestMethod "$url/search?format=json&q=$([uri]::EscapeDataString($w))" -TimeoutSec 30).results.Count } catch { $n = 0 }
    "     $w`: $n results"; if ($n) { $good++ }
    Start-Sleep 2
  }
  "     $good of $($words.Count) searches gave results (search engines often refuse data centres, so this is not a pass or fail)"
} else { Get-Content "$PWD\out\serve-errors.txt" }
taskkill /pid $cli.Id /t /f | Out-Null
Start-Sleep 2
Start-Process "$dir\Uninstall.exe" "/S _?=$dir" -Wait
Check "uninstalling removes the program and the browser links" (-not (Test-Path "$dir\Clickloom.exe") -and -not (Test-Path "HKCU:\Software\Google\Chrome\NativeMessagingHosts\org.clickloom.bridge"))
if ($failed) { exit 1 }

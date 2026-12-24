# 构建机上跑：编译、测试，再打开走一遍最常用的几步，每步留一张图。结果放在 out/，要留给人下载的放在 out/keep/。
$ErrorActionPreference = 'Stop'
Set-Location "$PSScriptRoot/.."
$out = (New-Item -ItemType Directory -Force out/keep).Parent.FullName
$app = Join-Path $env:RUNNER_TEMP 'Markio'
$bad = 0

dotnet test windows/Tests/Markio.Tests.csproj --logger "trx;LogFileName=$out/测试.trx" 2>&1 | Tee-Object "$out/测试.txt"
if ($LASTEXITCODE) { $bad = 1 }
dotnet publish windows/App/Markio.App.csproj -c Release -r win-x64 -p:Platform=x64 -o $app 2>&1 | Tee-Object "$out/编译.txt"
if ($LASTEXITCODE) { exit 1 }
Compress-Archive "$app/*" "$out/keep/Markio-win-x64.zip" -Force

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Mouse {
    [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
    public static void Click(int x, int y) { SetCursorPos(x, y); mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); }
    public static void Wheel(int by) { mouse_event(0x800, 0, 0, by, UIntPtr.Zero); }
}
'@
[void][Mouse]::SetProcessDpiAwarenessContext([IntPtr](-4))

function Shot($name, $wait = 2) {
    Start-Sleep $wait
    $area = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $image = [System.Drawing.Bitmap]::new($area.Width, $area.Height)
    $pen = [System.Drawing.Graphics]::FromImage($image)
    $pen.CopyFromScreen($area.Location, [System.Drawing.Point]::Empty, $area.Size)
    $image.Save("$out/$name.png"); $pen.Dispose(); $image.Dispose()
    if ($script:run.HasExited) { throw "应用在 $name 之前没了" }
}
# 名字是这几个字的都在哪里；名字里有快捷键的，写开头就行。
function Find($name) {
    $all = [System.Windows.Automation.AutomationElement]::RootElement.FindAll('Children', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $run.Id))
    foreach ($top in $all) {
        foreach ($one in $top.FindAll('Descendants', [System.Windows.Automation.Condition]::TrueCondition)) {
            $box = $one.Current.BoundingRectangle
            if ($one.Current.Name.StartsWith($name) -and $box.Width -gt 0) { $box }
        }
    }
}
# 点它。对话框底下也有同名的，就写上点完该出来什么，从最上面的点起，没出来换下一个。
function Tap($name, $then) {
    $all = @(Find $name)
    if (-not $all) { throw "屏幕上没有 $name" }
    if ($then) { [array]::Reverse($all) } else { $all = @($all[0]) }
    foreach ($box in $all) {
        [Mouse]::Click($box.X + $box.Width / 2, $box.Y + $box.Height / 2)
        if (-not $then) { return }
        Start-Sleep 1
        if (@(Find $then)) { return }
    }
    throw "点了 $name ，没出来 $then"
}
# 从设置里开的对话框关掉以后，设置要自己回来。
function Back { if (-not @(Find 跟随系统)) { throw '设置没回来' } }
function Keys($text) { [System.Windows.Forms.SendKeys]::SendWait($text); Start-Sleep -Milliseconds 300 }
function Open { $script:run = Start-Process "$app/Markio.exe" -PassThru; Start-Sleep 6 }

$start = Get-Date
try {
    Open; Shot 01-打开
    Tap 从这里开始; Shot 02-欢迎
    Tap 新建文档; Start-Sleep 2
    Keys '{#} Tea{ENTER}'; Keys 'Warm the **pot** first.{ENTER}'; Keys '- leaves{ENTER}'; Keys 'water{ENTER}{ENTER}'
    Keys '| a | b |+{ENTER}| --- | ---: |+{ENTER}| 1 | 22 |{ENTER}'; Shot 03-写了几行
    Tap 源码; Shot 04-源码; Tap 对照; Keys '^{HOME}more '; Shot 04-对照; Tap 排版; Start-Sleep 1
    Tap 大纲和链接; Shot 05-大纲; Tap 大纲和链接; Start-Sleep 1
    Tap 手写; Shot 06-手写; Keys '{ESC}'
    Tap 更多 打印; Tap 打印; Shot 07-打印 8; Keys '{ESC}'; Start-Sleep 2
    Keys '^k'; Keys 'tea'; Shot 07-快速打开; Keys '{ESC}'
    Keys '^+f'; Keys 'pot'; Shot 07-全库查找; Keys '^+e'; Shot 07-文件树
    Tap 设置; Shot 08-设置; Tap 稿纸; Shot 09-换主题; Keys '{ESC}'; Shot 10-稿纸
    Tap 设置; Start-Sleep 2; Tap 随手记 改来源的名字; Tap 改来源的名字; Start-Sleep 2; Keys 'Desk'; Shot 11-设置里改名; Tap 好; Shot 12-改完名; Back
    Tap 添加来源 WebDAV; Tap WebDAV; Shot 13-设置里连WebDAV; Tap 取消; Shot 14-没连; Back; Keys '{ESC}'
    $again = Start-Process "$app/Markio.exe" -PassThru; if (-not $again.WaitForExit(15000)) { $again.Kill(); throw '又开出来一个' }
    Shot 15-还是那一个
    # 和在资源管理器里双击一样：带空格、汉字的路径，交给开着的那一个，开成一个标签。
    $file = Join-Path (New-Item -ItemType Directory -Force "$env:RUNNER_TEMP/带 空格").FullName '笔 记（一）.txt'
    [IO.File]::WriteAllText($file, "第一行`r`n第二行`r`n")
    $again = Start-Process "$app/Markio.exe" -ArgumentList "`"$file`"" -PassThru; if (-not $again.WaitForExit(15000)) { $again.Kill(); throw '又开出来一个' }
    Start-Sleep 2; if (-not @(Find '笔 记（一）.txt')) { throw '交过来的文件没打开' }
    Shot 15-打开一个文件
    # 两行都放上光标再打一个字，存进去还是 CRLF。
    Keys '^{HOME}%+{DOWN}'; Keys 'x'; Start-Sleep 3; Shot 15-几个光标
    if ([IO.File]::ReadAllText($file) -cne "x第一行`r`nx第二行`r`n") { throw '几个光标写的字没存对' }
    # 选着字去快速打开，按下去的那一下回车不能接着落进正文，把选着的字换成空行。
    $page = Join-Path "$env:RUNNER_TEMP/带 空格" 'enter.md'
    [IO.File]::WriteAllText($page, "one line`n")
    $again = Start-Process "$app/Markio.exe" -ArgumentList "`"$page`"" -PassThru; if (-not $again.WaitForExit(15000)) { $again.Kill(); throw '又开出来一个' }
    Start-Sleep 2; Keys '^a'; Keys '^k'; Keys 'tea'; Start-Sleep 1; Keys '{ENTER}'; Start-Sleep 3; Shot 15-快速打开回车
    if ([IO.File]::ReadAllText($page) -cne "one line`n") { throw '快速打开的回车落进了正文' }
    # 没选模型的时候：面板说先选一个，点了就到设置里那一节。
    Keys '^j'; Shot 15-还没选模型; Tap 先选一个模型 用哪一家; Shot 15-设置里的模型; Keys '{ESC}'; Start-Sleep 1; Keys '^j'
    [void]$run.CloseMainWindow(); if (-not $run.WaitForExit(15000)) { throw '关不掉' }
    Open; Tap Tea; Shot 16-写的还在 3
    [void]$run.CloseMainWindow()
}
catch { Write-Output "::error::$_"; $_ | Out-File "$out/出错.txt"; $bad = 1; $run = $null; try { $run = Get-Process -Id $PID; Shot 99-出错 0 } catch {} }
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $start; Level = 2 } -ErrorAction SilentlyContinue | Format-List TimeCreated, ProviderName, Message | Out-File "$out/日志.txt"
# 界面上出了没料到的错，窗口也还在，只记了一笔。
$faults = "$env:LOCALAPPDATA/Markio/faults.log"
if (Test-Path $faults) { Copy-Item $faults "$out/没料到的错.txt"; Write-Output '::error::出了没料到的错，都在 没料到的错.txt 里'; $bad = 1 }
Get-ChildItem "$env:LOCALAPPDATA/Markio" -Recurse -ErrorAction SilentlyContinue | Select-Object FullName, Length | Out-File "$out/文件.txt"
exit $bad

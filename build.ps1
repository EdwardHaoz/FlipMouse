# 在装有 .NET Framework 4.8 的 Windows 上，运行 .\build.ps1 即可生成单文件 EXE。
# -Test 验证映射、故障恢复和标记位置，并在隔离桌面启动成品。-Preview 离屏渲染两种界面。
# -Probe 短暂显示光标标记，向当前桌面发送一条带标记的微小移动并恢复位置，模拟键盘代点，不发送实际点击。
# -Package 打包程序和离线说明。测试产物只写到 build 子目录。
# -NativeTest 在空闲时临时互换 Windows 左右键，验证异常退出恢复，再向专用窗口发送受保护的点击。
# -Timing 只测带标记输入从 Windows 排队到调用指针定位完成的时间，输出保持在原位置。
param([switch]$Test, [switch]$Probe, [switch]$Preview, [switch]$Package, [switch]$NativeTest, [switch]$Timing)
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path -LiteralPath $framework)) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$compiler = Join-Path $framework 'csc.exe'
$common = @('/nologo','/optimize+','/codepage:65001','/platform:anycpu','/warnaserror+','/win32manifest:src\app.manifest')
$ui = @('/r:System.Xaml.dll','/r:System.Windows.Forms.dll','/r:System.Drawing.dll',
    "/r:$framework\WPF\WindowsBase.dll","/r:$framework\WPF\PresentationCore.dll",
    "/r:$framework\WPF\PresentationFramework.dll",'/resource:src\Main.xaml,Main.xaml',
    '/resource:art\active.ico,active.ico','/resource:art\paused.ico,paused.ico',
    '/win32icon:art\active.ico')
function Invoke-FlipCompiler([string[]]$Parameters) {
    $switches = @($Parameters | Where-Object { $_.StartsWith("/") })
    $sources = @($Parameters | Where-Object { -not $_.StartsWith("/") })
    & $compiler @common @switches @sources
    if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
}
Push-Location -LiteralPath $PSScriptRoot
try {
    $product = "倒握鼠标.exe"
    $core = @('src\Native.cs','src\Mapper.cs','src\MouseEngine.cs','src\ButtonSwap.cs')
    $all = $ui + $core + @("src\App.cs","src\CursorBadge.cs")
    if ($Test -or $Probe -or $Preview -or $NativeTest -or $Timing) {
        $null = New-Item -ItemType Directory -Path '.\build' -Force
    }
    if ($Test) {
        Invoke-FlipCompiler ($core + @('/target:exe','/out:build\checks.exe','tests\MappingTests.cs'))
        & .\build\checks.exe
        if ($LASTEXITCODE -ne 0) { throw 'Mapping tests failed' }
        Invoke-FlipCompiler ($core + @("/target:exe","/out:build\buttons.exe","tests\ButtonSwapTests.cs"))
        & .\build\buttons.exe
        if ($LASTEXITCODE -ne 0) { throw "Button tests failed" }
        Invoke-FlipCompiler ($core + @("/target:exe","/out:build\recover.exe","/define:INTEGRATION_TEST","tests\RecoveryTests.cs"))
        & .\build\recover.exe
        if ($LASTEXITCODE -ne 0) { throw "Recovery tests failed" }
    }
    if ($Test -or $Preview -or $Probe) {
        Invoke-FlipCompiler @("/target:exe","/out:build\badge.exe","src\CursorBadge.cs","tests\BadgeTests.cs")
        $badgeArgs = @("build\cursor.png")
        if ($Probe) { $badgeArgs += "--live" }
        & .\build\badge.exe @badgeArgs
        if ($LASTEXITCODE -ne 0) { throw "Badge tests failed" }
    }
    if ($Preview) {
        Invoke-FlipCompiler ($all + @('/target:exe','/out:build\preview.exe','/main:FlipMouse.Preview','tests\Preview.cs'))
        & .\build\preview.exe (Join-Path $PSScriptRoot 'build')
        if ($LASTEXITCODE -ne 0) { throw 'Preview failed' }
    }
    if ($Probe) {
        Invoke-FlipCompiler ($core + @('/target:exe','/out:build\probe.exe','/define:INTEGRATION_TEST','tests\InputSmoke.cs'))
        & .\build\probe.exe
        if ($LASTEXITCODE -ne 0) { throw 'Windows input test failed' }
    }
    if ($NativeTest) {
        Invoke-FlipCompiler ($core + @("/target:exe","/out:build\prove-buttons.exe","tests\NativeSwapProbe.cs"))
        & .\build\prove-buttons.exe
        if ($LASTEXITCODE -ne 0) { throw "Native button restoration test did not pass" }
        Invoke-FlipCompiler ($core + @("/target:exe","/out:build\click-test.exe","/define:INTEGRATION_TEST","tests\ClickProbe.cs"))
        & .\build\click-test.exe --test-window
        if ($LASTEXITCODE -ne 0) { throw "Click test did not pass" }
    }
    if ($Timing) {
        Invoke-FlipCompiler ($core + @("/target:exe","/out:build\timing.exe","/define:INTEGRATION_TEST","tests\TimingProbe.cs"))
        & .\build\timing.exe
        if ($LASTEXITCODE -ne 0) { throw "Timing probe did not complete" }
    }
    Invoke-FlipCompiler ($all + @('/target:winexe',"/out:$product"))
    if ($Test) {
        Invoke-FlipCompiler @("/target:exe","/out:build\desktop.exe","tests\DesktopSmoke.cs")
        & .\build\desktop.exe $product
        if ($LASTEXITCODE -ne 0) { throw "Isolated desktop test failed" }
    }
    if ($Package) {
        Compress-Archive -LiteralPath $product, "使用说明.html" -DestinationPath "倒握鼠标-便携版.zip" -Force
    }
    Get-Item -LiteralPath $product | Select-Object Name, Length, LastWriteTime
}
finally {
    Pop-Location
}

# Runs in Windows PowerShell after explicit confirmation. No script file is written to disk.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName Microsoft.VisualBasic
Add-Type -AssemblyName System.Windows.Forms

function Show-RemovalMessage([string]$message) {
    [void][System.Windows.Forms.MessageBox]::Show($message, 'Miya Island')
}

function Assert-OrdinaryPath([string]$path) {
    if (([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw '路径包含链接，已停止卸载。'
    }
}

function Test-Contents([string]$path, [string]$expected) {
    $sha = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try {
        $actual = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '')
        return $actual -eq $expected
    } finally {
        $stream.Dispose()
        $sha.Dispose()
    }
}

function Move-PocketFiles([string]$root, [string]$stage, [string[]]$entries) {
    Assert-OrdinaryPath $root
    if ([IO.Directory]::Exists($stage)) { throw '暂存目录已存在。' }
    [void][IO.Directory]::CreateDirectory($stage)
    $moved = [Collections.Generic.Stack[string]]::new()
    try {
        foreach ($entry in $entries) {
            $name = $entry.Substring(66)
            $file = [IO.Path]::Combine($root, $name)
            $dest = [IO.Path]::Combine($stage, $name)
            Assert-OrdinaryPath ([IO.Path]::GetDirectoryName($file))
            Assert-OrdinaryPath $file
            if (!(Test-Contents $file $entry.Substring(0,64))) { throw '文件内容有变化，请重试。' }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
            [IO.File]::Move($file, $dest)
            $moved.Push($name)
        }
    } catch {
        foreach ($name in $moved) {
            try { [IO.File]::Move([IO.Path]::Combine($stage,$name), [IO.Path]::Combine($root,$name)) } catch {}
        }
        throw
    }
}

function Remove-OwnStartup([string]$exe) {
    $key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run', $true)
    if ($null -eq $key) { return }
    try {
        $quoted = [string][char]34 + $exe + [char]34 + ' --autostart'
        if ($key.GetValue('MiyaIsland') -eq $quoted) { $key.DeleteValue('MiyaIsland',$false) }
    } finally { $key.Dispose() }
}

function Remove-EmptyFolder([string]$path) {
    try {
        Assert-OrdinaryPath $path
        [IO.Directory]::Delete($path, $false)
    } catch { } # Keep any directory containing other files.
}

# The installation path comes from the live parent, never from a string inside the script.
$parent = [Diagnostics.Process]::GetProcessById([int]$env:MIYA_REMOVE_PARENT)
$exe = $parent.MainModule.FileName
if ([IO.Path]::GetFileName($exe) -ne 'MiyaIsland.exe') { exit 1 }
$root = [IO.Path]::GetDirectoryName($exe)
$id = [Guid]::ParseExact($env:MIYA_REMOVE_ID, 'N').ToString('N')
$stage = [IO.Path]::Combine($root, 'MiyaIsland-' + $id)
$entries = $env:MIYA_REMOVE_LIST.Split([char]10)
$ready = [Threading.EventWaitHandle]::OpenExisting('Local\MiyaIsland.Remove.Ready.' + $id)
$go = [Threading.EventWaitHandle]::OpenExisting('Local\MiyaIsland.Remove.Go.' + $id)
[void]$ready.Set()
if (!$go.WaitOne(20000)) { exit 1 }
if (!$parent.WaitForExit(30000)) { Show-RemovalMessage '小岛尚未退出，未移除任何文件。'; exit 1 }
try {
    Move-PocketFiles $root $stage $entries
} catch {
    Show-RemovalMessage ('卸载未完成，文件可能正在使用。已尝试恢复，如有剩余文件请查看：' + $stage)
    exit 1
}
try {
    [Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory($stage,
        [Microsoft.VisualBasic.FileIO.UIOption]::OnlyErrorDialogs,
        [Microsoft.VisualBasic.FileIO.RecycleOption]::SendToRecycleBin,
        [Microsoft.VisualBasic.FileIO.UICancelOption]::ThrowException)
} catch {
    Show-RemovalMessage ('程序已移出原位置，未能送入回收站。文件保留在：' + $stage)
}
if (![IO.File]::Exists($exe)) {
    try { Remove-OwnStartup $exe } catch { Show-RemovalMessage '未能移除开机启动项，请在 Windows 设置中检查。' }
}
Remove-EmptyFolder ([IO.Path]::Combine($root,'lib'))
Remove-EmptyFolder ([IO.Path]::Combine($root,'Notices'))
if ([IO.Path]::GetFileName($root) -eq 'MiyaIsland') { Remove-EmptyFolder $root }

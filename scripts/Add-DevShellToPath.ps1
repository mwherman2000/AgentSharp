<#
.SYNOPSIS
    Adds the Visual Studio C++ tools (cl.exe, link.exe) and vswhere.exe to the user PATH, for every shell and terminal.

.DESCRIPTION
    Finds the newest MSVC toolset of the latest Visual Studio install and appends its bin\Hostx64\x64 folder, plus the
    Visual Studio Installer folder (vswhere.exe), to the user PATH in the registry. Folders already there are skipped.
    Existing %VARS% in the PATH are kept unexpanded. Running apps are told the environment changed; terminals and programs
    that were already open keep the old PATH, so restart them (Claude Code included).

    Re-run after a Visual Studio update that changes the MSVC version number (the old entry is left in place).
    This does not set INCLUDE/LIB, so cl.exe still cannot compile on its own; use the Developer Shell for that. Rust finds its own.
#>
$installer = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
# -requires: only installs that have the C++ tools (plain -latest can pick SQL Server Management Studio, which has none).
$vs = & "$installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "vswhere found no Visual Studio installation with the C++ tools (Desktop development with C++)." }
$msvc = Get-ChildItem "$vs\VC\Tools\MSVC" | Sort-Object { [version]$_.Name } | Select-Object -Last 1
if (-not $msvc) { throw "No MSVC toolset under $vs\VC\Tools\MSVC." }

$add = @("$($msvc.FullName)\bin\Hostx64\x64", $installer)
$raw = (Get-Item HKCU:\Environment).GetValue('Path', '', 'DoNotExpandEnvironmentNames')
$parts = @($raw -split ';' | Where-Object { $_ })
foreach ($p in $add) {
    if ($parts -notcontains $p) { $parts += $p; "Added:   $p" } else { "Present: $p" }
}
Set-ItemProperty HKCU:\Environment -Name Path -Value ($parts -join ';') -Type ExpandString

# Tell running Windows apps (Explorer, new terminals) that the environment changed.
Add-Type -Namespace Win32 -Name Env -MemberDefinition '[DllImport("user32.dll", SetLastError=true, CharSet=CharSet.Auto)] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, UIntPtr w, string l, uint f, uint t, out UIntPtr r);'
$result = [UIntPtr]::Zero
[Win32.Env]::SendMessageTimeout([IntPtr]0xffff, 0x1A, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref]$result) | Out-Null
"Done. Open a new terminal to pick up the change."

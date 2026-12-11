param([Parameter(Mandatory)][string]$Executable)
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

public static class EditorWorkflow
{
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint threadId);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder value, int size, out int needed);

    public static void RequireIsolatedDesktop()
    {
        var name = new StringBuilder(256);
        int needed;
        if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, name.Capacity * 2, out needed))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!name.ToString().StartsWith("ScreenzapTests_", StringComparison.Ordinal))
            throw new InvalidOperationException("Run through test-regressions.ps1 -WinUI.");
    }
}
'@

[EditorWorkflow]::RequireIsolatedDesktop()
$stdout = [System.IO.Path]::GetTempFileName()
$stderr = [System.IO.Path]::GetTempFileName()
try {
    $smoke = Start-Process -FilePath $Executable -ArgumentList '--winui-smoke','--qa-workflow' -WindowStyle Hidden -PassThru -RedirectStandardOutput $stdout -RedirectStandardError $stderr
    try {
        # Keep the process handle so PowerShell can still read the exit code after it ends.
        $null = $smoke.Handle
        if (-not $smoke.WaitForExit(20000)) { throw 'The WinUI workflow timed out.' }
        $result = Get-Content -LiteralPath $stdout
        $result
        Get-Content -LiteralPath $stderr
        if ($smoke.ExitCode -ne 0 -or $result -notcontains 'PASS: WinUI canvas editing, history switching, undo and redo.' -or
            $result -notcontains 'PASS: WinUI clipboard viewer automatically recovers and plays a GIF.') {
            throw "The WinUI workflow failed with exit code $($smoke.ExitCode)."
        }
    } finally {
        if (-not $smoke.HasExited) { Stop-Process -Id $smoke.Id }
        $smoke.Dispose()
    }
} finally {
    Remove-Item -LiteralPath $stdout,$stderr
}

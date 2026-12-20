# Captures a window to a PNG with PrintWindow (works even if the window is covered).
# Default: Saddlebag's main window. -Title picks another top-level window of the process.
param([string]$ProcessName = "Saddlebag", [string]$Title = "", [string]$Out = "$env:TEMP\saddlebag-shot.png")
Add-Type -AssemblyName System.Drawing
Add-Type @"
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class W32 {
  public delegate bool CB(IntPtr h, IntPtr l);
  [DllImport("user32.dll")] public static extern bool EnumWindows(CB cb, IntPtr l);
  [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr hdc, uint flags);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  public struct RECT { public int L, T, R, B; }
  public static List<KeyValuePair<IntPtr,string>> Windows(uint pid) {
    var r = new List<KeyValuePair<IntPtr,string>>();
    EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p);
      if (p == pid && IsWindowVisible(h)) { var sb = new StringBuilder(256); GetWindowText(h, sb, 256); r.Add(new KeyValuePair<IntPtr,string>(h, sb.ToString())); }
      return true; }, IntPtr.Zero);
    return r;
  }
}
"@
[W32]::SetProcessDPIAware() | Out-Null
$p = Get-Process $ProcessName -ErrorAction Stop | Select-Object -First 1
$wins = [W32]::Windows([uint32]$p.Id)
if ($Title) { $hwnd = ($wins | Where-Object { $_.Value -like $Title } | Select-Object -First 1).Key }
else { $hwnd = $p.MainWindowHandle }
if (-not $hwnd) { "No window matching '$Title'. Open windows:"; $wins | ForEach-Object { "  $($_.Value)" }; exit 1 }
$r = New-Object W32+RECT
[W32]::GetWindowRect($hwnd, [ref]$r) | Out-Null
$w = $r.R - $r.L; $h = $r.B - $r.T
$bmp = New-Object System.Drawing.Bitmap $w, $h
$g = [System.Drawing.Graphics]::FromImage($bmp)
$hdc = $g.GetHdc()
[W32]::PrintWindow($hwnd, $hdc, 2) | Out-Null
$g.ReleaseHdc($hdc); $g.Dispose()
$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
"Saved $Out ($w x $h)"

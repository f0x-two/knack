# Lists visible top-level windows that are "always on top" (helps spot windows left pinned by a test).
Add-Type @'
using System; using System.Text; using System.Runtime.InteropServices; using System.Collections.Generic;
public static class TM {
  public delegate bool EP(IntPtr h, IntPtr d);
  [DllImport("user32.dll")] public static extern bool EnumWindows(EP p, IntPtr d);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  public static List<string> List() {
    var l = new List<string>();
    EnumWindows((h, d) => {
      if (!IsWindowVisible(h)) return true;
      long ex = GetWindowLongPtr(h, -20).ToInt64();
      if ((ex & 8) == 0) return true;
      var sb = new StringBuilder(256); GetWindowText(h, sb, 256);
      if (sb.Length == 0) return true;
      uint pid; GetWindowThreadProcessId(h, out pid);
      string name = ""; try { name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch {}
      l.Add(h.ToInt64() + "  " + name + "  " + sb);
      return true; }, IntPtr.Zero);
    return l;
  }
}
'@
[TM]::List()

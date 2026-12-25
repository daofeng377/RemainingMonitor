using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

// Trimming only evicts pages; it never touches private commit. The policy keeps a
// settle time after collapse and a cooldown so hovering does not thrash page-ins.
internal static class WorkingSetTrim
{
    [DllImport("psapi.dll")] private static extern bool EmptyWorkingSet(IntPtr process);
    internal const int CompactDelaySeconds=180;
    internal const int HiddenDelaySeconds=300;
    internal const int CooldownSeconds=600;
    internal static bool ShouldTrim(bool expanded,bool visible,DateTime idleSince,DateTime lastTrim,DateTime now)
    {
        if(expanded || idleSince==DateTime.MinValue)return false;
        int delay=visible?CompactDelaySeconds:HiddenDelaySeconds;
        if((now-idleSince).TotalSeconds<delay)return false;
        if(lastTrim!=DateTime.MinValue && (now-lastTrim).TotalSeconds<CooldownSeconds)return false;
        return true;
    }
    internal static bool Trim()
    {
        try
        {
            using(Process process=Process.GetCurrentProcess())return EmptyWorkingSet(process.Handle);
        }
        catch(InvalidOperationException) { return false; }
        catch(System.ComponentModel.Win32Exception) { return false; }
    }
}
